// Copyright © Erickson Lopez. MIT License.
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Mediator;
using EricksonLopez.Processes.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Xunit;

namespace EricksonLopez.Processes.Mediator.Tests;

[Trait("Category", "Unit")]
public sealed class MediatorDispatcherNonBlockingTimeoutTests
{
    private sealed record TestNotification(string Message) : INotification;

    [Fact]
    public async Task DispatchEffectsAsync_MixedEffects_DispatchesImmediateNotificationWithoutBlockingOnTimeout()
    {
        // Arrange
        var mediator = Substitute.For<IMediator>();
        var fakeTime = new FakeTimeProvider();
        var dispatcher = new MediatorProcessDispatcher(mediator, fakeTime);
        var processId = ProcessId.NewId();

        var timeoutNotif = new TestNotification("DelayedNotification");
        var immediateNotif = new TestNotification("ImmediateNotification");

        var effects = new ProcessEffect[]
        {
            new ProcessEffect.ScheduleTimeout(TimeSpan.FromSeconds(30), timeoutNotif),
            new ProcessEffect.Event(immediateNotif, "ImmediateEvent")
        };

        // Act
        var sw = Stopwatch.StartNew();
        await dispatcher.DispatchEffectsAsync(effects, processId);
        sw.Stop();

        // Assert: Immediate notification is dispatched without waiting for the 30-second delay
        sw.ElapsedMilliseconds.Should().BeLessThan(1000, "DispatchEffectsAsync must not block on scheduled timeout delay");
        await mediator.Received(1).Publish(
            Arg.Is<TestNotification>(n => ReferenceEquals(n, immediateNotif)),
            Arg.Any<CancellationToken>());

        // Timeout notification should not yet be published before advancing time
        await mediator.DidNotReceive().Publish(
            Arg.Is<TestNotification>(n => ReferenceEquals(n, timeoutNotif)),
            Arg.Any<CancellationToken>());

        // Advance time: Now the background task fires and publishes the timeout notification
        fakeTime.Advance(TimeSpan.FromSeconds(30));
        await Task.Delay(50); // Yield to background task

        await mediator.Received(1).Publish(
            Arg.Is<TestNotification>(n => ReferenceEquals(n, timeoutNotif)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DispatchEffectsAsync_WhenCancellationTokenCancelled_AbortsDelayedTaskCleanly()
    {
        // Arrange
        var mediator = Substitute.For<IMediator>();
        var fakeTime = new FakeTimeProvider();
        var dispatcher = new MediatorProcessDispatcher(mediator, fakeTime);
        var processId = ProcessId.NewId();
        using var cts = new CancellationTokenSource();

        var timeoutNotif = new TestNotification("TimeoutCanceled");
        var effects = new ProcessEffect[]
        {
            new ProcessEffect.ScheduleTimeout(TimeSpan.FromMinutes(10), timeoutNotif)
        };

        // Act
        await dispatcher.DispatchEffectsAsync(effects, processId, cts.Token);

        // Cancel token before advancing time
        await cts.CancelAsync();
        fakeTime.Advance(TimeSpan.FromMinutes(10));
        await Task.Delay(50);

        // Assert: Notification was not published because token was canceled
        await mediator.DidNotReceive().Publish(
            Arg.Is<TestNotification>(n => ReferenceEquals(n, timeoutNotif)),
            Arg.Any<CancellationToken>());
    }
}
