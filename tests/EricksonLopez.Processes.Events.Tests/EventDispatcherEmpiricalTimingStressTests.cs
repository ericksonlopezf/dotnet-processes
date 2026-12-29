// Copyright © Erickson Lopez. MIT License.
using System;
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

namespace EricksonLopez.Processes.Events.Tests;

[Trait("Category", "Unit")]
public sealed class EventDispatcherEmpiricalTimingStressTests
{
    private sealed record TestAdversarialEvent(int Sequence, string Payload) : IIntegrationEvent
    {
        public EventId Id { get; init; } = EventId.New();
        public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;
    }

    [Fact]
    public async Task ARCH04_RealTimeProvider_WallClockTiming_DispatchesImmediateEffectsUnder10Milliseconds()
    {
        // ARRANGE: Use real TimeProvider.System with a massive 24-hour timeout delay
        var publisher = Substitute.For<IEventPublisher>();
        var dispatcher = new EventProcessDispatcher(publisher, TimeProvider.System);
        var processId = ProcessId.NewId();

        var timeoutEvent = new TestAdversarialEvent(999, "24HourTimeout");
        var immediateEvent = new TestAdversarialEvent(1, "ImmediateEvent");

        var effects = new ProcessEffect[]
        {
            new ProcessEffect.ScheduleTimeout(TimeSpan.FromHours(24), timeoutEvent),
            new ProcessEffect.Event(immediateEvent, "ImmediateEvent")
        };

        // Warm up JIT, dynamic proxy, and timer queue before wall-clock measurement
        using var warmupCts = new CancellationTokenSource();
        await dispatcher.DispatchEffectsAsync(
            [
                new ProcessEffect.Event(new TestAdversarialEvent(0, "warmup"), "warmup"),
                new ProcessEffect.ScheduleTimeout(TimeSpan.FromHours(1), new TestAdversarialEvent(-1, "warmup-timeout"))
            ],
            processId,
            warmupCts.Token);
        await warmupCts.CancelAsync();
        publisher.ClearReceivedCalls();

        // ACT: Measure exact wall-clock latency with high-precision Stopwatch
        var sw = Stopwatch.StartNew();
        await dispatcher.DispatchEffectsAsync(effects, processId);
        sw.Stop();

        // ASSERT: Immediate effect dispatched in < 10ms despite 24h scheduled timeout!
        sw.ElapsedMilliseconds.Should().BeLessThan(10, "ARCH-04/RES-01/PERF-06: Immediate effects must dispatch in <10ms without blocking on scheduled timeouts");

        await publisher.Received(1).PublishAsync(
            Arg.Is<TestAdversarialEvent>(e => e.Payload == "ImmediateEvent"),
            Arg.Any<CancellationToken>());

        // Timeout event must NOT have been dispatched
        await publisher.DidNotReceive().PublishAsync(
            Arg.Is<TestAdversarialEvent>(e => e.Payload == "24HourTimeout"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARCH04_HighVolume_MixedEffects_DispatchesAllImmediateEventsWithoutBlocking()
    {
        // ARRANGE: 100 immediate events mixed with 20 scheduled timeouts of 12 hours
        var publisher = Substitute.For<IEventPublisher>();
        var dispatcher = new EventProcessDispatcher(publisher, TimeProvider.System);
        var processId = ProcessId.NewId();

        var effects = Enumerable.Range(1, 100)
            .Select(i => (ProcessEffect)new ProcessEffect.Event(new TestAdversarialEvent(i, $"Immediate-{i}"), "Immediate"))
            .Concat(Enumerable.Range(101, 20).Select(i => (ProcessEffect)new ProcessEffect.ScheduleTimeout(TimeSpan.FromHours(12), new TestAdversarialEvent(i, $"Timeout-{i}"))))
            .ToList();

        // Warm up JIT, dynamic proxy, and timer queue before wall-clock measurement
        var warmupPublisher = Substitute.For<IEventPublisher>();
        var warmupDispatcher = new EventProcessDispatcher(warmupPublisher, TimeProvider.System);
        using var warmupCts = new CancellationTokenSource();
        await warmupDispatcher.DispatchEffectsAsync(
            new ProcessEffect[]
            {
                new ProcessEffect.Event(new TestAdversarialEvent(0, "Warmup"), "Warmup"),
                new ProcessEffect.ScheduleTimeout(TimeSpan.FromHours(1), new TestAdversarialEvent(-1, "WarmupTimeout"))
            },
            processId,
            warmupCts.Token);
        await warmupCts.CancelAsync();

        // ACT
        var sw = Stopwatch.StartNew();
        await dispatcher.DispatchEffectsAsync(effects, processId);
        sw.Stop();

        // ASSERT: All 100 immediate events published promptly without awaiting the 12-hour delays
        sw.ElapsedMilliseconds.Should().BeLessThan(50, "Dispatching 100 immediate events and decoupling 20 timeouts must execute in under 50ms");

        await publisher.Received(100).PublishAsync(
            Arg.Is<TestAdversarialEvent>(e => e.Payload.StartsWith("Immediate-", StringComparison.Ordinal)),
            Arg.Any<CancellationToken>());

        await publisher.DidNotReceive().PublishAsync(
            Arg.Is<TestAdversarialEvent>(e => e.Payload.StartsWith("Timeout-", StringComparison.Ordinal)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARCH04_ConcurrentCallers_ThreadSafetyAndGracefulDecoupling()
    {
        // ARRANGE: 20 concurrent threads calling DispatchEffectsAsync simultaneously
        var publisher = Substitute.For<IEventPublisher>();
        var dispatcher = new EventProcessDispatcher(publisher, TimeProvider.System);
        const int concurrentCallers = 20;

        // Warm up JIT, dynamic proxy, and timer queue before concurrent measurement
        using var warmupCts = new CancellationTokenSource();
        await dispatcher.DispatchEffectsAsync(
            [
                new ProcessEffect.Event(new TestAdversarialEvent(-1, "Warmup"), "Warmup"),
                new ProcessEffect.ScheduleTimeout(TimeSpan.FromHours(1), new TestAdversarialEvent(-2, "WarmupDelayed"))
            ],
            ProcessId.NewId(),
            warmupCts.Token);
        await warmupCts.CancelAsync();
        publisher.ClearReceivedCalls();

        // ACT
        var sw = Stopwatch.StartNew();
        var tasks = Enumerable.Range(0, concurrentCallers).Select(callerId =>
        {
            var pid = ProcessId.NewId();
            var effects = new ProcessEffect[]
            {
                new ProcessEffect.ScheduleTimeout(TimeSpan.FromDays(1), new TestAdversarialEvent(callerId * 10, "Delayed")),
                new ProcessEffect.Event(new TestAdversarialEvent(callerId, "ConcurrentImmediate"), "ConcurrentImmediate")
            };
            return dispatcher.DispatchEffectsAsync(effects, pid).AsTask();
        }).ToArray();

        await Task.WhenAll(tasks);
        sw.Stop();

        // ASSERT: All concurrent callers complete rapidly without deadlock or thread pool starvation
        sw.ElapsedMilliseconds.Should().BeLessThan(200);

        await publisher.Received(concurrentCallers).PublishAsync(
            Arg.Is<TestAdversarialEvent>(e => e.Payload == "ConcurrentImmediate"),
            Arg.Any<CancellationToken>());

        await publisher.DidNotReceive().PublishAsync(
            Arg.Is<TestAdversarialEvent>(e => e.Payload == "Delayed"),
            Arg.Any<CancellationToken>());
    }
}
