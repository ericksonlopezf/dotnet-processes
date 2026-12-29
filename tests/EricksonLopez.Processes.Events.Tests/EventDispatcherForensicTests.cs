// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Events.Contracts;
using EricksonLopez.Events.Identifiers;
using EricksonLopez.Processes.Abstractions;
using Xunit;

namespace EricksonLopez.Processes.Events.Tests;

[Collection("ActivityListenerIsolation")]
public sealed class EventDispatcherForensicTests
{
    private sealed record ForensicIntegrationEvent(string Code) : IIntegrationEvent
    {
        public EventId Id { get; init; } = EventId.New();
        public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;
    }

    private sealed class FaultingEventPublisher : IEventPublisher
    {
        public Exception? ExceptionToThrow { get; set; }
        public ConcurrentQueue<IEvent> Published { get; } = new();
        public TaskCompletionSource<bool> PublishSignal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask PublishAsync<TEvent>(TEvent @event, CancellationToken cancellationToken = default)
            where TEvent : IEvent
        {
            if (ExceptionToThrow is not null)
            {
                var ex = ExceptionToThrow;
                PublishSignal.TrySetResult(true);
                throw ex;
            }

            Published.Enqueue(@event);
            PublishSignal.TrySetResult(true);
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task DispatchEffectsAsync_WithActiveActivityListenerAndFaultingBackgroundTimeout_EmitsErrorSpanAndInvokesCallbackSafely()
    {
        var recordedSpans = new ConcurrentBag<Activity>();
        var targetProcessId = ProcessId.NewId();

        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "EricksonLopez.Processes",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (Equals(activity.GetTagItem("process.id"), targetProcessId.Value.ToString()))
                {
                    recordedSpans.Add(activity);
                }
            }
        };
        ActivitySource.AddActivityListener(listener);

        var publisher = new FaultingEventPublisher();
        var dispatcher = new EventProcessDispatcher(publisher, TimeProvider.System);

        // 1. Traced normal dispatch + full SetTag verification
        await dispatcher.DispatchEffectAsync(
            new ProcessEffect.Event(new ForensicIntegrationEvent("OK-1")),
            targetProcessId);
        publisher.Published.Should().ContainSingle();

        // 1b. Zero-delay ScheduleTimeout executes synchronously on caller flow (kills Delay > TimeSpan.Zero -> >= mutant)
        publisher.ExceptionToThrow = new InvalidOperationException("Sync zero-delay failure");
        Func<Task> zeroDelayAct = async () => await dispatcher.DispatchEffectsAsync(
            [new ProcessEffect.ScheduleTimeout(TimeSpan.Zero, new ForensicIntegrationEvent("ZERO-1"))],
            targetProcessId);
        await zeroDelayAct.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Sync zero-delay*");

        // 2. Two delayed timeouts in one batch (kills delayedTimeouts ??= -> = mutant) + post-delay error span tags
        var errorCount = 0;
        var bothErrorsTcs = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        publisher.ExceptionToThrow = new InvalidOperationException("Broker down; Password=\"TopSecret!\"");

        dispatcher.OnBackgroundDispatchError = (pid, _, ex) =>
        {
            pid.Should().Be(targetProcessId);
            if (Interlocked.Increment(ref errorCount) == 2)
            {
                bothErrorsTcs.TrySetResult(ex);
            }

            throw new InvalidOperationException("Callback internal failure must be swallowed");
        };

        var timeoutEffect1 = new ProcessEffect.ScheduleTimeout(
            TimeSpan.FromMilliseconds(10),
            new ForensicIntegrationEvent("TIMEOUT-1"));
        var timeoutEffect2 = new ProcessEffect.ScheduleTimeout(
            TimeSpan.FromMilliseconds(12),
            new ForensicIntegrationEvent("TIMEOUT-2"));

        await dispatcher.DispatchEffectsAsync([timeoutEffect1, timeoutEffect2], targetProcessId);

        var observed = await bothErrorsTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        observed.Message.Should().Contain("Broker down");
        Volatile.Read(ref errorCount).Should().Be(2);

        recordedSpans.Should().Contain(a =>
            a.OperationName == "messaging.dispatch" &&
            Equals(a.GetTagItem("messaging.system"), "events") &&
            Equals(a.GetTagItem("messaging.operation"), "publish") &&
            Equals(a.GetTagItem("process.id"), targetProcessId.Value.ToString()) &&
            Equals(a.GetTagItem("process.effect.type"), nameof(ProcessEffect.Event)));

        recordedSpans.Should().Contain(a =>
            a.OperationName == "messaging.dispatch.timeout_error" &&
            Equals(a.GetTagItem("messaging.system"), "events") &&
            Equals(a.GetTagItem("process.id"), targetProcessId.Value.ToString()) &&
            Equals(a.GetTagItem("error.type"), nameof(InvalidOperationException)) &&
            a.Status == ActivityStatusCode.Error &&
            a.StatusDescription != null &&
            a.StatusDescription.Contains("[REDACTED]", StringComparison.Ordinal));
    }
}
