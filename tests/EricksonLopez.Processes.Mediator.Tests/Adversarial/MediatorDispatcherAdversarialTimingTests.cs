// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Mediator;
using EricksonLopez.Processes.Abstractions;
using NSubstitute;
using Xunit;

namespace EricksonLopez.Processes.Mediator.Tests.Adversarial;

[Trait("Category", "Unit")]
public sealed class MediatorDispatcherAdversarialTimingTests
{
    private sealed record MockNotification(string Name, int Index) : INotification;

    [Fact]
    public async Task ARCH04_DispatchEffectsAsync_WithTwoHourScheduledTimeout_DispatchesImmediateNotificationsInUnderTenMilliseconds()
    {
        // Arrange: Real System TimeProvider to measure authentic wall-clock elapsed time
        var mediator = Substitute.For<IMediator>();
        var dispatcher = new MediatorProcessDispatcher(mediator, TimeProvider.System);
        var processId = ProcessId.NewId();

        var timeoutNotif = new MockNotification("TwoHourTimeout", -1);
        var immediateNotifs = Enumerable.Range(1, 10)
            .Select(i => new MockNotification($"ImmediateNotif_{i}", i))
            .ToList();

        var effects = new List<ProcessEffect>
        {
            // Decoupled timeout with 2-hour delay
            new ProcessEffect.ScheduleTimeout(TimeSpan.FromHours(2), timeoutNotif)
        };

        foreach (var n in immediateNotifs)
        {
            effects.Add(new ProcessEffect.Event(n, n.Name));
        }

        // Warm up JIT, Castle DynamicProxy interceptor, and timer queue prior to wall-clock measurement under Coverlet instrumentation
        using var warmupCts = new CancellationTokenSource();
        await dispatcher.DispatchEffectsAsync(
            [
                new ProcessEffect.Event(new MockNotification("Warmup", 0)),
                new ProcessEffect.ScheduleTimeout(TimeSpan.FromHours(1), new MockNotification("WarmupTimeout", -2))
            ],
            ProcessId.NewId(),
            warmupCts.Token);
        await warmupCts.CancelAsync();
        mediator.ClearReceivedCalls();

        // Act: Measure real wall-clock latency with Stopwatch
        var sw = Stopwatch.StartNew();
        await dispatcher.DispatchEffectsAsync(effects, processId);
        sw.Stop();

        // Assert: Immediate effects MUST be dispatched in < 10ms (empirical gate)
        sw.ElapsedMilliseconds.Should().BeLessThan(10,
            $"ARCH-04 / PERF-06 requirement violated: DispatchEffectsAsync took {sw.ElapsedMilliseconds}ms, must be < 10ms even with 2-hour timeout");

        // Verify all 10 immediate notifications were published synchronously
        foreach (var n in immediateNotifs)
        {
            await mediator.Received(1).Publish(
                Arg.Is<MockNotification>(msg => ReferenceEquals(msg, n)),
                Arg.Any<CancellationToken>());
        }

        // Verify the 2-hour timeout notification was NOT published immediately
        await mediator.DidNotReceive().Publish(
            Arg.Is<MockNotification>(msg => ReferenceEquals(msg, timeoutNotif)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARCH04_DispatchEffectsAsync_WithZeroOrNegativeTimeoutDelay_DispatchesSynchronouslyImmediately()
    {
        // Arrange
        var mediator = Substitute.For<IMediator>();
        var dispatcher = new MediatorProcessDispatcher(mediator, TimeProvider.System);
        var processId = ProcessId.NewId();

        var zeroDelayNotif = new MockNotification("ZeroDelay", 0);
        var negativeDelayNotif = new MockNotification("NegativeDelay", -1);

        var effects = new ProcessEffect[]
        {
            new ProcessEffect.ScheduleTimeout(TimeSpan.Zero, zeroDelayNotif),
            new ProcessEffect.ScheduleTimeout(TimeSpan.FromSeconds(-10), negativeDelayNotif)
        };

        // Act
        await dispatcher.DispatchEffectsAsync(effects, processId);

        // Assert: Zero or negative delays must dispatch synchronously
        await mediator.Received(1).Publish(
            Arg.Is<MockNotification>(msg => ReferenceEquals(msg, zeroDelayNotif)),
            Arg.Any<CancellationToken>());

        await mediator.Received(1).Publish(
            Arg.Is<MockNotification>(msg => ReferenceEquals(msg, negativeDelayNotif)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARCH04_DispatchEffectsAsync_HighConcurrency_HundredConcurrentDispatches_CompletesPromptlyWithoutThreadStarvation()
    {
        // Arrange: 100 concurrent callers
        var mediator = Substitute.For<IMediator>();
        var dispatcher = new MediatorProcessDispatcher(mediator, TimeProvider.System);

        const int callerCount = 100;

        using var warmupCts = new CancellationTokenSource();
        await dispatcher.DispatchEffectsAsync(
            [
                new ProcessEffect.Event(new MockNotification("Warmup", -1)),
                new ProcessEffect.ScheduleTimeout(TimeSpan.FromHours(1), new MockNotification("WarmupTimeout", -2))
            ],
            ProcessId.NewId(),
            warmupCts.Token);
        await warmupCts.CancelAsync();
        mediator.ClearReceivedCalls();

        // Act
        var sw = Stopwatch.StartNew();
        var tasks = Enumerable.Range(0, callerCount).Select(async i =>
        {
            var timeoutNotif = new MockNotification($"Timeout_{i}", i);
            var immediateNotif = new MockNotification($"Immediate_{i}", i);
            var effects = new ProcessEffect[]
            {
                new ProcessEffect.ScheduleTimeout(TimeSpan.FromHours(1), timeoutNotif),
                new ProcessEffect.Event(immediateNotif, immediateNotif.Name)
            };

            await dispatcher.DispatchEffectsAsync(effects, ProcessId.NewId());
        });

        await Task.WhenAll(tasks);
        sw.Stop();

        // Assert
        sw.ElapsedMilliseconds.Should().BeLessThan(250,
            $"High-concurrency dispatches must not cause thread starvation or unbounded blocking (took {sw.ElapsedMilliseconds}ms)");

        await mediator.Received(callerCount).Publish(
            Arg.Any<INotification>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARCH04_DispatchEffectsAsync_WhenCancelled_GracefullyAbortsBackgroundTaskWithoutThrowing()
    {
        // Arrange
        var mediator = Substitute.For<IMediator>();
        var dispatcher = new MediatorProcessDispatcher(mediator, TimeProvider.System);
        using var cts = new CancellationTokenSource();

        var timeoutNotif = new MockNotification("ToCancel", 1);
        var effects = new ProcessEffect[]
        {
            new ProcessEffect.ScheduleTimeout(TimeSpan.FromHours(5), timeoutNotif)
        };

        // Act
        await dispatcher.DispatchEffectsAsync(effects, ProcessId.NewId(), cts.Token);
        await cts.CancelAsync();

        await Task.Delay(25);

        // Assert
        await mediator.DidNotReceive().Publish(
            Arg.Is<MockNotification>(msg => ReferenceEquals(msg, timeoutNotif)),
            Arg.Any<CancellationToken>());
    }
}
