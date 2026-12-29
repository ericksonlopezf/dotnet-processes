// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Events.Contracts;
using EricksonLopez.Events.Identifiers;
using EricksonLopez.Processes.Abstractions;
using NSubstitute;
using Xunit;

namespace EricksonLopez.Processes.Events.Tests.Adversarial;

[Trait("Category", "Unit")]
public sealed class EventDispatcherAdversarialTimingTests
{
    private sealed record MockIntegrationEvent(string Name, int Sequence) : IIntegrationEvent
    {
        public EventId Id { get; init; } = EventId.New();
        public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;
    }

    [Fact]
    public async Task ARCH04_DispatchEffectsAsync_WithTwoHourScheduledTimeout_DispatchesImmediateEventsInUnderTenMilliseconds()
    {
        // Arrange: Real System TimeProvider to measure authentic wall-clock elapsed time
        var publisher = Substitute.For<IEventPublisher>();
        var dispatcher = new EventProcessDispatcher(publisher, TimeProvider.System);
        var processId = ProcessId.NewId();

        var timeoutEvent = new MockIntegrationEvent("TwoHourTimeout", -1);
        var immediateEvents = Enumerable.Range(1, 10)
            .Select(i => new MockIntegrationEvent($"ImmediateEvent_{i}", i))
            .ToList();

        var effects = new List<ProcessEffect>
        {
            // Decoupled timeout with 2-hour delay
            new ProcessEffect.ScheduleTimeout(TimeSpan.FromHours(2), timeoutEvent)
        };

        foreach (var evt in immediateEvents)
        {
            effects.Add(new ProcessEffect.Event(evt, evt.Name));
        }

        // Warm up JIT, Castle DynamicProxy interceptor, and timer queue prior to wall-clock measurement under Coverlet instrumentation
        using var warmupCts = new CancellationTokenSource();
        await dispatcher.DispatchEffectsAsync(
            [
                new ProcessEffect.Event(new MockIntegrationEvent("Warmup", 0)),
                new ProcessEffect.ScheduleTimeout(TimeSpan.FromHours(1), new MockIntegrationEvent("WarmupTimeout", -2))
            ],
            ProcessId.NewId(),
            warmupCts.Token);
        await warmupCts.CancelAsync();
        publisher.ClearReceivedCalls();

        // Act: Measure real wall-clock latency with Stopwatch
        var sw = Stopwatch.StartNew();
        await dispatcher.DispatchEffectsAsync(effects, processId);
        sw.Stop();

        // Assert: Immediate effects MUST be dispatched in < 10ms (empirical gate)
        sw.ElapsedMilliseconds.Should().BeLessThan(10,
            $"ARCH-04 / PERF-06 requirement violated: DispatchEffectsAsync took {sw.ElapsedMilliseconds}ms, must be < 10ms even with 2-hour timeout");

        // Verify all 10 immediate events were published synchronously
        foreach (var evt in immediateEvents)
        {
            await publisher.Received(1).PublishAsync(
                Arg.Is<MockIntegrationEvent>(e => ReferenceEquals(e, evt)),
                Arg.Any<CancellationToken>());
        }

        // Verify the 2-hour timeout event was NOT published immediately
        await publisher.DidNotReceive().PublishAsync(
            Arg.Is<MockIntegrationEvent>(e => ReferenceEquals(e, timeoutEvent)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARCH04_DispatchEffectsAsync_WithZeroOrNegativeTimeoutDelay_DispatchesSynchronouslyImmediately()
    {
        // Arrange
        var publisher = Substitute.For<IEventPublisher>();
        var dispatcher = new EventProcessDispatcher(publisher, TimeProvider.System);
        var processId = ProcessId.NewId();

        var zeroDelayEvent = new MockIntegrationEvent("ZeroDelay", 0);
        var negativeDelayEvent = new MockIntegrationEvent("NegativeDelay", -1);

        var effects = new ProcessEffect[]
        {
            new ProcessEffect.ScheduleTimeout(TimeSpan.Zero, zeroDelayEvent),
            new ProcessEffect.ScheduleTimeout(TimeSpan.FromSeconds(-5), negativeDelayEvent)
        };

        // Act
        await dispatcher.DispatchEffectsAsync(effects, processId);

        // Assert: Zero or negative delays must dispatch immediately and synchronously without background task
        await publisher.Received(1).PublishAsync(
            Arg.Is<MockIntegrationEvent>(e => ReferenceEquals(e, zeroDelayEvent)),
            Arg.Any<CancellationToken>());

        await publisher.Received(1).PublishAsync(
            Arg.Is<MockIntegrationEvent>(e => ReferenceEquals(e, negativeDelayEvent)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARCH04_DispatchEffectsAsync_HighConcurrency_HundredConcurrentDispatches_CompletesPromptlyWithoutThreadStarvation()
    {
        // Arrange: 100 concurrent callers dispatching effects with long timeouts
        var publisher = Substitute.For<IEventPublisher>();
        var dispatcher = new EventProcessDispatcher(publisher, TimeProvider.System);

        const int callerCount = 100;

        using var warmupCts = new CancellationTokenSource();
        await dispatcher.DispatchEffectsAsync(
            [
                new ProcessEffect.Event(new MockIntegrationEvent("Warmup", -1)),
                new ProcessEffect.ScheduleTimeout(TimeSpan.FromHours(1), new MockIntegrationEvent("WarmupTimeout", -2))
            ],
            ProcessId.NewId(),
            warmupCts.Token);
        await warmupCts.CancelAsync();
        publisher.ClearReceivedCalls();

        // Act: Measure total time across all 100 concurrent executions
        var sw = Stopwatch.StartNew();
        var tasks = Enumerable.Range(0, callerCount).Select(async i =>
        {
            var timeoutEvt = new MockIntegrationEvent($"Timeout_{i}", i);
            var immediateEvt = new MockIntegrationEvent($"Immediate_{i}", i);
            var effects = new ProcessEffect[]
            {
                new ProcessEffect.ScheduleTimeout(TimeSpan.FromHours(1), timeoutEvt),
                new ProcessEffect.Event(immediateEvt, immediateEvt.Name)
            };

            await dispatcher.DispatchEffectsAsync(effects, ProcessId.NewId());
        });

        await Task.WhenAll(tasks);
        sw.Stop();

        // Assert: All 100 dispatches completed without thread pool starvation (< 250ms total for 100 calls)
        sw.ElapsedMilliseconds.Should().BeLessThan(250,
            $"High-concurrency dispatches must not cause thread starvation or unbounded blocking (took {sw.ElapsedMilliseconds}ms)");

        await publisher.Received(callerCount).PublishAsync(
            Arg.Any<IEvent>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARCH04_DispatchEffectsAsync_WhenCancelled_GracefullyAbortsBackgroundTaskWithoutThrowing()
    {
        // Arrange
        var publisher = Substitute.For<IEventPublisher>();
        var dispatcher = new EventProcessDispatcher(publisher, TimeProvider.System);
        using var cts = new CancellationTokenSource();

        var timeoutEvent = new MockIntegrationEvent("ToCancel", 1);
        var effects = new ProcessEffect[]
        {
            new ProcessEffect.ScheduleTimeout(TimeSpan.FromHours(5), timeoutEvent)
        };

        // Act: Dispatch with CTS, then cancel immediately
        await dispatcher.DispatchEffectsAsync(effects, ProcessId.NewId(), cts.Token);
        await cts.CancelAsync();

        // Short yield to allow cancellation to be processed by background delay
        await Task.Delay(25);

        // Assert: Event publisher was never invoked, no unhandled exceptions thrown
        await publisher.DidNotReceive().PublishAsync(
            Arg.Is<MockIntegrationEvent>(e => ReferenceEquals(e, timeoutEvent)),
            Arg.Any<CancellationToken>());
    }
}
