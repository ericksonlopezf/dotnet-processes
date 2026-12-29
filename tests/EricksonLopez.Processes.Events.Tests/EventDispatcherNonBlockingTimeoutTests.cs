// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Events.Contracts;
using EricksonLopez.Events.Identifiers;
using EricksonLopez.Processes.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Xunit;

namespace EricksonLopez.Processes.Events.Tests;

[Trait("Category", "Unit")]
public sealed class EventDispatcherNonBlockingTimeoutTests
{
    private sealed record TestIntegrationEvent(string Value) : IIntegrationEvent
    {
        public EventId Id { get; init; } = EventId.New();
        public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;
    }

    [Fact]
    public async Task DispatchEffectsAsync_MixedEffects_DispatchesImmediateEventWithoutBlockingOnTimeout()
    {
        // Arrange
        var publisher = Substitute.For<IEventPublisher>();
        var fakeTime = new FakeTimeProvider();
        var dispatcher = new EventProcessDispatcher(publisher, fakeTime);
        var processId = ProcessId.NewId();

        var timeoutEvent = new TestIntegrationEvent("TimeoutEvent");
        var immediateEvent = new TestIntegrationEvent("ImmediateEvent");

        var effects = new ProcessEffect[]
        {
            new ProcessEffect.ScheduleTimeout(TimeSpan.FromSeconds(30), timeoutEvent),
            new ProcessEffect.Event(immediateEvent, "ImmediateEvent")
        };

        // Act: Measure elapsed wall-clock time
        var sw = Stopwatch.StartNew();
        await dispatcher.DispatchEffectsAsync(effects, processId);
        sw.Stop();

        // Assert: Immediate event was published promptly without awaiting the 30-second delay
        sw.ElapsedMilliseconds.Should().BeLessThan(1000, "DispatchEffectsAsync must not block on scheduled timeout delay");
        await publisher.Received(1).PublishAsync(
            Arg.Is<TestIntegrationEvent>(e => ReferenceEquals(e, immediateEvent)),
            Arg.Any<CancellationToken>());

        // Timeout event should not yet be published before advancing time
        await publisher.DidNotReceive().PublishAsync(
            Arg.Is<TestIntegrationEvent>(e => ReferenceEquals(e, timeoutEvent)),
            Arg.Any<CancellationToken>());

        // Advance time: Now the background task fires and publishes the timeout event
        fakeTime.Advance(TimeSpan.FromSeconds(30));
        await Task.Delay(50); // Yield to background task

        await publisher.Received(1).PublishAsync(
            Arg.Is<TestIntegrationEvent>(e => ReferenceEquals(e, timeoutEvent)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DispatchEffectsAsync_WhenCancellationTokenCancelled_AbortsDelayedTaskCleanly()
    {
        // Arrange
        var publisher = Substitute.For<IEventPublisher>();
        var fakeTime = new FakeTimeProvider();
        var dispatcher = new EventProcessDispatcher(publisher, fakeTime);
        var processId = ProcessId.NewId();
        using var cts = new CancellationTokenSource();

        var timeoutEvent = new TestIntegrationEvent("TimeoutCanceled");
        var effects = new ProcessEffect[]
        {
            new ProcessEffect.ScheduleTimeout(TimeSpan.FromMinutes(10), timeoutEvent)
        };

        // Act
        await dispatcher.DispatchEffectsAsync(effects, processId, cts.Token);

        // Cancel token before advancing time
        await cts.CancelAsync();
        fakeTime.Advance(TimeSpan.FromMinutes(10));
        await Task.Delay(50);

        // Assert: Event was not published because token was canceled
        await publisher.DidNotReceive().PublishAsync(
            Arg.Is<TestIntegrationEvent>(e => ReferenceEquals(e, timeoutEvent)),
            Arg.Any<CancellationToken>());
    }
}
