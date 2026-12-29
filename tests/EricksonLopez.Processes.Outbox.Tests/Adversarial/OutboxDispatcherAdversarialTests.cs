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

namespace EricksonLopez.Processes.Outbox.Tests.Adversarial;

[Trait("Category", "Unit")]
public sealed class OutboxDispatcherAdversarialTests
{
    private readonly IOutbox _outbox = Substitute.For<IOutbox>();
    private readonly IOutboxTransactionContext _tx = Substitute.For<IOutboxTransactionContext>();

    public sealed record SamplePayload(int Id, string Data);

    [Fact]
    public async Task SEC02_DispatchEffectsAsync_WhenTransactionIsNull_ThrowsInvalidOperationExceptionFailFast()
    {
        var dispatcher = new OutboxProcessDispatcher(_outbox);
        var effects = new ProcessEffect[]
        {
            new ProcessEffect.Event(new SamplePayload(1, "Test"), "TestEvent")
        };

        Func<Task> act = async () => await dispatcher.DispatchEffectsAsync(effects, ProcessId.NewId(), transaction: null);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*IOutboxTransactionContext is required*");

        await _outbox.DidNotReceiveWithAnyArgs().StoreAsync<object>(
            default!,
            default!,
            default,
            default,
            default);
    }

    [Fact]
    public async Task SEC02_DispatchEffectAsync_WhenTransactionIsNull_ThrowsInvalidOperationExceptionFailFast()
    {
        var dispatcher = new OutboxProcessDispatcher(_outbox);
        var effect = new ProcessEffect.Command(new SamplePayload(2, "Cmd"), "TestCommand");

        Func<Task> act = async () => await dispatcher.DispatchEffectAsync(effect, ProcessId.NewId(), transaction: null);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*IOutboxTransactionContext is required*");

        await _outbox.DidNotReceiveWithAnyArgs().StoreAsync<object>(
            default!,
            default!,
            default,
            default,
            default);
    }

    [Fact]
    public async Task SEC02_DispatchBatchAsync_WhenTransactionIsNull_ThrowsInvalidOperationExceptionFailFast()
    {
        var dispatcher = new OutboxProcessDispatcher(_outbox);
        var effects = new ProcessEffect[]
        {
            new ProcessEffect.Event(new SamplePayload(3, "BatchItem"), "TestEvent")
        };

        Func<Task> act = async () => await dispatcher.DispatchBatchAsync(effects, ProcessId.NewId(), transaction: null!);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*IOutboxTransactionContext is required*");

        await _outbox.DidNotReceiveWithAnyArgs().StoreAsync<object>(
            default!,
            default!,
            default,
            default,
            default);
    }

    [Fact]
    public async Task ARCH05_DispatchBatchAsync_OneThousandEffects_BatchesIntoSingleStoreAsyncCall()
    {
        // Arrange: 1000 effects emitted in a high-throughput burst
        var dispatcher = new OutboxProcessDispatcher(_outbox);
        var processId = ProcessId.NewId();
        using var cts = new CancellationTokenSource();

        const int effectCount = 1000;
        var effects = Enumerable.Range(1, effectCount)
            .Select(i => (ProcessEffect)new ProcessEffect.Event(new SamplePayload(i, $"Data-{i}"), "BurstEvent"))
            .ToList();

        // Act
        await dispatcher.DispatchBatchAsync(effects, processId, _tx, cts.Token);

        // Assert: All 1000 items stored within the single shared transaction preserving full OutboxMessageMetadata
        await _outbox.Received(effectCount).StoreAsync(
            Arg.Any<object>(),
            Arg.Is<IOutboxTransactionContext>(t => ReferenceEquals(t, _tx)),
            Arg.Is<OutboxMessageMetadata>(m =>
                m.MessageType == "BurstEvent" &&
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
    public async Task ARCH05_DispatchBatchAsync_MixedHomogeneousEffects_BatchesAllPayloads()
    {
        // Arrange: Mix of Commands, Events, and Compensations (all immediate)
        var dispatcher = new OutboxProcessDispatcher(_outbox);
        var processId = ProcessId.NewId();
        var now = DateTimeOffset.UtcNow;

        var cmdPayload = new SamplePayload(1, "Command");
        var evtPayload = new SamplePayload(2, "Event");
        var compStep = new CompensationStep("CompStep", new SamplePayload(3, "Compensation"), now);

        var effects = new ProcessEffect[]
        {
            new ProcessEffect.Command(cmdPayload, "ProcessOrder"),
            new ProcessEffect.Event(evtPayload, "OrderProcessed"),
            new ProcessEffect.Compensation(new CompensationAction("CompStep", compStep.Payload))
        };

        // Act
        await dispatcher.DispatchBatchAsync(effects, processId, _tx);

        // Assert: All 3 payloads stored inside the shared transaction with exact per-effect metadata
        await _outbox.Received(1).StoreAsync(
            Arg.Is<object>(p => ReferenceEquals(p, cmdPayload)),
            Arg.Is<IOutboxTransactionContext>(t => ReferenceEquals(t, _tx)),
            Arg.Is<OutboxMessageMetadata>(m => m.MessageType == "ProcessOrder"),
            Arg.Is<DateTimeOffset?>(d => d == null),
            Arg.Any<CancellationToken>());

        await _outbox.Received(1).StoreAsync(
            Arg.Is<object>(p => ReferenceEquals(p, evtPayload)),
            Arg.Is<IOutboxTransactionContext>(t => ReferenceEquals(t, _tx)),
            Arg.Is<OutboxMessageMetadata>(m => m.MessageType == "OrderProcessed"),
            Arg.Is<DateTimeOffset?>(d => d == null),
            Arg.Any<CancellationToken>());

        await _outbox.Received(1).StoreAsync(
            Arg.Is<object>(p => ReferenceEquals(p, compStep.Payload)),
            Arg.Is<IOutboxTransactionContext>(t => ReferenceEquals(t, _tx)),
            Arg.Is<OutboxMessageMetadata>(m => m.MessageType == "CompStep"),
            Arg.Is<DateTimeOffset?>(d => d == null),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARCH05_DispatchBatchAsync_MixedScheduledAndImmediateEffects_PreservesIndividualDeliverAtTimestamps()
    {
        // Arrange: 5 immediate events + 3 scheduled timeouts with distinct delays
        var baseTime = new DateTimeOffset(2026, 11, 6, 14, 0, 0, TimeSpan.Zero);
        var timeProvider = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(baseTime);
        var dispatcher = new OutboxProcessDispatcher(_outbox, timeProvider);
        var processId = ProcessId.NewId();

        var immediatePayload = new SamplePayload(100, "Immediate");
        var timeoutPayload1 = new SamplePayload(101, "Timeout1");
        var timeoutPayload2 = new SamplePayload(102, "Timeout2");

        var delay1 = TimeSpan.FromMinutes(10);
        var delay2 = TimeSpan.FromMinutes(30);

        var effects = new ProcessEffect[]
        {
            new ProcessEffect.Event(immediatePayload, "ImmediateEvt"),
            new ProcessEffect.ScheduleTimeout(delay1, timeoutPayload1, "TimeoutEvt1"),
            new ProcessEffect.ScheduleTimeout(delay2, timeoutPayload2, "TimeoutEvt2")
        };

        // Act: Mixed batch with positive timeouts falls back to individual storage preserving metadata & schedule
        await dispatcher.DispatchBatchAsync(effects, processId, _tx);

        // Assert: Immediate stored with deliverAt == null
        await _outbox.Received(1).StoreAsync(
            Arg.Is<SamplePayload>(p => ReferenceEquals(p, immediatePayload)),
            Arg.Is<IOutboxTransactionContext>(t => ReferenceEquals(t, _tx)),
            Arg.Is<OutboxMessageMetadata>(m => m.MessageType == "ImmediateEvt"),
            Arg.Is<DateTimeOffset?>(d => d == null),
            Arg.Any<CancellationToken>());

        // Assert: Timeout 1 stored with baseTime + 10min
        await _outbox.Received(1).StoreAsync(
            Arg.Is<SamplePayload>(p => ReferenceEquals(p, timeoutPayload1)),
            Arg.Is<IOutboxTransactionContext>(t => ReferenceEquals(t, _tx)),
            Arg.Is<OutboxMessageMetadata>(m => m.MessageType == "TimeoutEvt1"),
            Arg.Is<DateTimeOffset?>(d => d == baseTime.Add(delay1)),
            Arg.Any<CancellationToken>());

        // Assert: Timeout 2 stored with baseTime + 30min
        await _outbox.Received(1).StoreAsync(
            Arg.Is<SamplePayload>(p => ReferenceEquals(p, timeoutPayload2)),
            Arg.Is<IOutboxTransactionContext>(t => ReferenceEquals(t, _tx)),
            Arg.Is<OutboxMessageMetadata>(m => m.MessageType == "TimeoutEvt2"),
            Arg.Is<DateTimeOffset?>(d => d == baseTime.Add(delay2)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARCH05_DispatchBatchAsync_EmptyCollection_DoesNothingAndReturnsCompleted()
    {
        var dispatcher = new OutboxProcessDispatcher(_outbox);

        await dispatcher.DispatchBatchAsync(Array.Empty<ProcessEffect>(), ProcessId.NewId(), _tx);

        await _outbox.DidNotReceiveWithAnyArgs().StoreAsync<object>(
            default!,
            default!,
            default,
            default,
            default);
    }
}
