// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Mediator;
using EricksonLopez.Processes.Abstractions;
using NSubstitute;
using Xunit;

namespace EricksonLopez.Processes.Mediator.Tests;

[Collection("ActivityListenerIsolation")]
public sealed class MediatorDispatcherForensicTests
{
    public sealed record UnitForensicCommand(string Id) : ICommand<Unit>;
    public sealed record CustomDtoPayload(string OrderId);
    public sealed record CustomMediatorCommand(string OrderId) : ICommand<decimal>;
    public sealed record TimeoutNotification(string Code) : INotification;

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2012:Use ValueTasks correctly", Justification = "NSubstitute callback setup")]
    public async Task DispatchEffectsAsync_CoversUnitCommandsCustomOptionsTracingAndBackgroundErrorHandling()
    {
        var targetProcessId = ProcessId.NewId();
        var recordedSpans = new ConcurrentBag<Activity>();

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

        var mediator = Substitute.For<IMediator>();

        var customEventHandled = false;
        var options = new MediatorProcessDispatcherOptions()
            .MapCommand<CustomDtoPayload, decimal>(dto => new CustomMediatorCommand(dto.OrderId))
            .RegisterHandler<string>((_, val, _) =>
            {
                customEventHandled = val == "custom-evt";
                return ValueTask.CompletedTask;
            });

        var dispatcher = new MediatorProcessDispatcher(mediator, TimeProvider.System, options);

        // 1. ICommand<Unit>, MapCommand<T, TRes>, and RegisterHandler<T> on Event
        await dispatcher.DispatchEffectAsync(new ProcessEffect.Command(new UnitForensicCommand("U-1")), targetProcessId);
        await dispatcher.DispatchEffectAsync(new ProcessEffect.Command(new CustomDtoPayload("ORD-1")), targetProcessId);
        await dispatcher.DispatchEffectAsync(new ProcessEffect.Event("custom-evt"), targetProcessId);

        await mediator.Received(1).Send(Arg.Is<UnitForensicCommand>(c => c.Id == "U-1"), Arg.Any<CancellationToken>());
        await mediator.Received(1).Send(Arg.Is<CustomMediatorCommand>(c => c.OrderId == "ORD-1"), Arg.Any<CancellationToken>());
        customEventHandled.Should().BeTrue();

        // 2. Unrecognized background timeout trigger invokes OnUnrecognizedPayload
        var unrecognizedTcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.OnUnrecognizedPayload = (_, _, raw) => unrecognizedTcs.TrySetResult(raw);

        await dispatcher.DispatchEffectsAsync(
            [new ProcessEffect.ScheduleTimeout(TimeSpan.FromMilliseconds(10), 12345)],
            targetProcessId);
        (await unrecognizedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5))).Should().Be(12345);

        // 3. Background timeout post-delay exception (2 timeouts in 1 batch + synchronous TimeSpan.Zero check)
        mediator.When(m => m.Publish(Arg.Any<TimeoutNotification>(), Arg.Any<CancellationToken>()))
            .Do(_ => throw new InvalidOperationException("Mediator bus fault; Password='SecretValue'"));

        Func<Task> zeroDelayAct = async () => await dispatcher.DispatchEffectsAsync(
            [new ProcessEffect.ScheduleTimeout(TimeSpan.Zero, new TimeoutNotification("T-ZERO"))],
            targetProcessId);
        await zeroDelayAct.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Mediator bus fault*");

        var errCount = 0;
        var errorTcs = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.OnBackgroundDispatchError = (pid, _, ex) =>
        {
            pid.Should().Be(targetProcessId);
            if (Interlocked.Increment(ref errCount) == 2)
            {
                errorTcs.TrySetResult(ex);
            }

            throw new InvalidOperationException("Swallowed callback exception");
        };

        await dispatcher.DispatchEffectsAsync(
            [
                new ProcessEffect.ScheduleTimeout(TimeSpan.FromMilliseconds(10), new TimeoutNotification("T-ERR-1")),
                new ProcessEffect.ScheduleTimeout(TimeSpan.FromMilliseconds(12), new TimeoutNotification("T-ERR-2"))
            ],
            targetProcessId);

        var fault = await errorTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fault.Message.Should().Contain("Mediator bus fault");
        Volatile.Read(ref errCount).Should().Be(2);

        recordedSpans.Should().Contain(a =>
            a.OperationName == "messaging.dispatch" &&
            Equals(a.GetTagItem("messaging.system"), "mediator") &&
            Equals(a.GetTagItem("messaging.operation"), "publish") &&
            Equals(a.GetTagItem("process.id"), targetProcessId.Value.ToString()) &&
            Equals(a.GetTagItem("process.effect.type"), nameof(ProcessEffect.Command)));

        recordedSpans.Should().Contain(a =>
            a.OperationName == "messaging.dispatch.timeout_error" &&
            Equals(a.GetTagItem("messaging.system"), "mediator") &&
            Equals(a.GetTagItem("process.id"), targetProcessId.Value.ToString()) &&
            Equals(a.GetTagItem("error.type"), nameof(InvalidOperationException)) &&
            a.Status == ActivityStatusCode.Error &&
            a.StatusDescription != null &&
            a.StatusDescription.Contains("[REDACTED]", StringComparison.Ordinal));
    }
}
