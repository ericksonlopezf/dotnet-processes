// Copyright © Erickson Lopez. MIT License.
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Mediator;
using EricksonLopez.Processes.Abstractions;
using NSubstitute;
using Xunit;

namespace EricksonLopez.Processes.Mediator.Tests;

[Trait("Category", "Unit")]
public sealed class MediatorDispatcherEmpiricalTimingStressTests
{
    private sealed record TestAdversarialNotification(int Id, string Payload) : INotification;

    [Fact]
    public async Task ARCH04_RealTimeProvider_WallClockTiming_DispatchesImmediateNotificationUnder10Milliseconds()
    {
        // ARRANGE: Use real TimeProvider.System with a massive 24-hour timeout delay
        var mediator = Substitute.For<IMediator>();
        var dispatcher = new MediatorProcessDispatcher(mediator, TimeProvider.System);
        var processId = ProcessId.NewId();

        var timeoutNotif = new TestAdversarialNotification(999, "24HourTimeout");
        var immediateNotif = new TestAdversarialNotification(1, "ImmediateNotification");

        var effects = new ProcessEffect[]
        {
            new ProcessEffect.ScheduleTimeout(TimeSpan.FromHours(24), timeoutNotif),
            new ProcessEffect.Event(immediateNotif, "ImmediateEvent")
        };

        // Warm up JIT, dynamic proxy, and timer queue before wall-clock measurement
        using var warmupCts = new CancellationTokenSource();
        await dispatcher.DispatchEffectsAsync(
            [
                new ProcessEffect.Event(new TestAdversarialNotification(0, "warmup"), "warmup"),
                new ProcessEffect.ScheduleTimeout(TimeSpan.FromHours(1), new TestAdversarialNotification(-1, "warmup-timeout"))
            ],
            processId,
            warmupCts.Token);
        await warmupCts.CancelAsync();
        mediator.ClearReceivedCalls();

        // ACT: Measure exact wall-clock latency with high-precision Stopwatch
        var sw = Stopwatch.StartNew();
        await dispatcher.DispatchEffectsAsync(effects, processId);
        sw.Stop();

        // ASSERT: Immediate notification dispatched in < 10ms despite 24h scheduled timeout!
        sw.ElapsedMilliseconds.Should().BeLessThan(10, "ARCH-04/RES-01/PERF-06: Immediate effects must dispatch in <10ms without blocking on scheduled timeouts");

        await mediator.Received(1).Publish(
            Arg.Is<TestAdversarialNotification>(n => n.Payload == "ImmediateNotification"),
            Arg.Any<CancellationToken>());

        // Timeout notification must NOT have been dispatched
        await mediator.DidNotReceive().Publish(
            Arg.Is<TestAdversarialNotification>(n => n.Payload == "24HourTimeout"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARCH04_HighVolume_MixedEffects_DispatchesAllImmediateNotificationsWithoutBlocking()
    {
        // ARRANGE: 100 immediate notifications mixed with 20 scheduled timeouts of 12 hours
        var mediator = Substitute.For<IMediator>();
        var dispatcher = new MediatorProcessDispatcher(mediator, TimeProvider.System);
        var processId = ProcessId.NewId();

        var effects = Enumerable.Range(1, 100)
            .Select(i => (ProcessEffect)new ProcessEffect.Event(new TestAdversarialNotification(i, $"Immediate-{i}"), "Immediate"))
            .Concat(Enumerable.Range(101, 20).Select(i => (ProcessEffect)new ProcessEffect.ScheduleTimeout(TimeSpan.FromHours(12), new TestAdversarialNotification(i, $"Timeout-{i}"))))
            .ToList();

        // Warm up JIT, dynamic proxy, and timer queue before wall-clock measurement
        using var warmupCts = new CancellationTokenSource();
        await dispatcher.DispatchEffectsAsync(
            [
                new ProcessEffect.Event(new TestAdversarialNotification(0, "Warmup"), "Warmup"),
                new ProcessEffect.ScheduleTimeout(TimeSpan.FromHours(1), new TestAdversarialNotification(-1, "WarmupTimeout"))
            ],
            processId,
            warmupCts.Token);
        await warmupCts.CancelAsync();
        mediator.ClearReceivedCalls();

        // ACT
        var sw = Stopwatch.StartNew();
        await dispatcher.DispatchEffectsAsync(effects, processId);
        sw.Stop();

        // ASSERT: All 100 immediate notifications published promptly without awaiting the 12-hour delays
        sw.ElapsedMilliseconds.Should().BeLessThan(50, "Dispatching 100 immediate notifications and decoupling 20 timeouts must execute in under 50ms");

        await mediator.Received(100).Publish(
            Arg.Is<TestAdversarialNotification>(n => n.Payload.StartsWith("Immediate-", StringComparison.Ordinal)),
            Arg.Any<CancellationToken>());

        await mediator.DidNotReceive().Publish(
            Arg.Is<TestAdversarialNotification>(n => n.Payload.StartsWith("Timeout-", StringComparison.Ordinal)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARCH04_ConcurrentCallers_ThreadSafetyAndGracefulDecoupling()
    {
        // ARRANGE: 20 concurrent threads calling DispatchEffectsAsync simultaneously
        var mediator = Substitute.For<IMediator>();
        var dispatcher = new MediatorProcessDispatcher(mediator, TimeProvider.System);
        const int concurrentCallers = 20;

        // Warm up JIT, dynamic proxy, and timer queue before concurrent measurement
        using var warmupCts = new CancellationTokenSource();
        await dispatcher.DispatchEffectsAsync(
            [
                new ProcessEffect.Event(new TestAdversarialNotification(-1, "Warmup"), "Warmup"),
                new ProcessEffect.ScheduleTimeout(TimeSpan.FromHours(1), new TestAdversarialNotification(-2, "WarmupDelayed"))
            ],
            ProcessId.NewId(),
            warmupCts.Token);
        await warmupCts.CancelAsync();
        mediator.ClearReceivedCalls();

        // ACT
        var sw = Stopwatch.StartNew();
        var tasks = Enumerable.Range(0, concurrentCallers).Select(callerId =>
        {
            var pid = ProcessId.NewId();
            var effects = new ProcessEffect[]
            {
                new ProcessEffect.ScheduleTimeout(TimeSpan.FromDays(1), new TestAdversarialNotification(callerId * 10, "Delayed")),
                new ProcessEffect.Event(new TestAdversarialNotification(callerId, "ConcurrentImmediate"), "ConcurrentImmediate")
            };
            return dispatcher.DispatchEffectsAsync(effects, pid).AsTask();
        }).ToArray();

        await Task.WhenAll(tasks);
        sw.Stop();

        // ASSERT
        sw.ElapsedMilliseconds.Should().BeLessThan(200);

        await mediator.Received(concurrentCallers).Publish(
            Arg.Is<TestAdversarialNotification>(n => n.Payload == "ConcurrentImmediate"),
            Arg.Any<CancellationToken>());

        await mediator.DidNotReceive().Publish(
            Arg.Is<TestAdversarialNotification>(n => n.Payload == "Delayed"),
            Arg.Any<CancellationToken>());
    }
}
