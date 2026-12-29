// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Outbox;
using EricksonLopez.Outbox.Persistence;
using EricksonLopez.Processes.Abstractions;
using NSubstitute;
using Xunit;

namespace EricksonLopez.Processes.Outbox.Tests;

[Trait("Category", "Unit")]
public sealed class OutboxBatchInsertTests
{
    private readonly IOutbox _outbox = Substitute.For<IOutbox>();
    private readonly IOutboxTransactionContext _transaction = Substitute.For<IOutboxTransactionContext>();

    public sealed record SampleBatchEvent(int Id, string Payload);
    public sealed record SampleBatchCommand(int Id, string Action);

    [Fact]
    public async Task DispatchBatchAsync_FiftySimultaneousEvents_StoresWithinSharedTransactionPreservingMetadata()
    {
        // Arrange: 50 events emitted simultaneously in a single transition (ARCH-05 / WIN-11)
        var dispatcher = new OutboxProcessDispatcher(_outbox);
        var processId = ProcessId.NewId();
        using var cts = new CancellationTokenSource();

        var effects = Enumerable.Range(1, 50)
            .Select(i => (ProcessEffect)new ProcessEffect.Event(new SampleBatchEvent(i, $"Data-{i}"), "BatchOrderPlaced"))
            .ToList();

        // Act
        await dispatcher.DispatchBatchAsync(effects, processId, _transaction, cts.Token);

        // Assert: All 50 items stored within the single shared transaction preserving full OutboxMessageMetadata
        await _outbox.Received(50).StoreAsync(
            Arg.Any<object>(),
            Arg.Is<IOutboxTransactionContext>(t => ReferenceEquals(t, _transaction)),
            Arg.Is<OutboxMessageMetadata>(m =>
                m.MessageType == "BatchOrderPlaced" &&
                m.CorrelationId == processId.Value.ToString() &&
                m.CausationId == processId.Value.ToString()),
            Arg.Is<DateTimeOffset?>(d => d == null),
            Arg.Is<CancellationToken>(c => c == cts.Token));

        // Metadata-stripping StoreAsync<object>(ReadOnlyMemory<object>) must NEVER be called
        await _outbox.DidNotReceive().StoreAsync<object>(
            Arg.Any<ReadOnlyMemory<object>>(),
            Arg.Any<IOutboxTransactionContext>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DispatchBatchAsync_EmptyCollection_DoesNothing()
    {
        // Arrange
        var dispatcher = new OutboxProcessDispatcher(_outbox);
        var processId = ProcessId.NewId();

        // Act
        await dispatcher.DispatchBatchAsync([], processId, _transaction);

        // Assert
        await _outbox.DidNotReceiveWithAnyArgs().StoreAsync<object>(
            default!,
            default!,
            default,
            default,
            default);
    }

    [Fact]
    public async Task DispatchBatchAsync_NullTransaction_ThrowsInvalidOperationException()
    {
        // Arrange
        var dispatcher = new OutboxProcessDispatcher(_outbox);
        var processId = ProcessId.NewId();
        var effects = new ProcessEffect[]
        {
            new ProcessEffect.Event(new SampleBatchEvent(1, "Test"), "TestEvent")
        };

        // Act
        Func<Task> act = async () => await dispatcher.DispatchBatchAsync(effects, processId, transaction: null!);

        // Assert: Enforce transaction required (SEC-02 / ARCH-05)
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*IOutboxTransactionContext is required*");
    }

    [Fact]
    public async Task DispatchBatchAsync_MixedEffectsWithTimeout_FallsBackToIndividualPreservingMetadata()
    {
        // Arrange
        var baseTime = new DateTimeOffset(2026, 11, 6, 12, 0, 0, TimeSpan.Zero);
        var timeProvider = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(baseTime);
        var dispatcher = new OutboxProcessDispatcher(_outbox, timeProvider);
        var processId = ProcessId.NewId();
        var delay = TimeSpan.FromMinutes(5);

        var evt = new SampleBatchEvent(1, "Immediate");
        var timeoutEvt = new SampleBatchEvent(2, "Scheduled");

        var effects = new ProcessEffect[]
        {
            new ProcessEffect.Event(evt, "ImmediateEvent"),
            new ProcessEffect.ScheduleTimeout(delay, timeoutEvt, "ScheduledTimeout")
        };

        // Act
        await dispatcher.DispatchBatchAsync(effects, processId, _transaction);

        // Assert: Preserves deliverAt timestamp on timeout effect
        await _outbox.Received(1).StoreAsync(
            Arg.Is<SampleBatchEvent>(e => ReferenceEquals(e, timeoutEvt)),
            Arg.Is<IOutboxTransactionContext>(t => ReferenceEquals(t, _transaction)),
            Arg.Is<OutboxMessageMetadata>(m => m.MessageType == "ScheduledTimeout"),
            Arg.Is<DateTimeOffset?>(d => d == baseTime.Add(delay)),
            Arg.Any<CancellationToken>());
    }
}
