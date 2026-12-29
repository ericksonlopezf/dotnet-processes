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
public sealed class OutboxDispatcherAdversarialStressTests
{
    private readonly IOutbox _outbox = Substitute.For<IOutbox>();
    private readonly IOutboxTransactionContext _transaction = Substitute.For<IOutboxTransactionContext>();

    public sealed record AdversarialEvent(int Id, string Payload);
    public sealed record AdversarialCommand(int Id, string Payload);

    [Fact]
    public async Task ARCH05_DispatchBatchAsync_FiveHundredHeterogeneousEffects_ExecutesSingleBatchWriteCall()
    {
        // ARRANGE: 500 heterogeneous effects (events, commands, compensations, zero-delay timeouts)
        var dispatcher = new OutboxProcessDispatcher(_outbox);
        var processId = ProcessId.NewId();
        using var cts = new CancellationTokenSource();

        var effects = new List<ProcessEffect>();
        for (var i = 1; i <= 500; i++)
        {
            var effect = (i % 4) switch
            {
                0 => (ProcessEffect)new ProcessEffect.Event(new AdversarialEvent(i, $"Event-{i}"), "AdversarialEvent"),
                1 => new ProcessEffect.Command(new AdversarialCommand(i, $"Command-{i}"), "AdversarialCommand"),
                2 => new ProcessEffect.Compensation(new CompensationAction($"Comp-{i}", new { Id = i })),
                _ => new ProcessEffect.ScheduleTimeout(TimeSpan.Zero, new AdversarialEvent(i, $"Timeout-{i}"))
            };
            effects.Add(effect);
        }

        // ACT
        await dispatcher.DispatchBatchAsync(effects, processId, _transaction, cts.Token);

        // ASSERT: All 500 heterogeneous items stored inside the single shared transaction preserving metadata
        await _outbox.Received(500).StoreAsync(
            Arg.Any<object>(),
            Arg.Is<IOutboxTransactionContext>(t => ReferenceEquals(t, _transaction)),
            Arg.Is<OutboxMessageMetadata>(m =>
                m.CorrelationId == processId.Value.ToString() &&
                m.CausationId == processId.Value.ToString()),
            Arg.Any<DateTimeOffset?>(),
            Arg.Is<CancellationToken>(c => c == cts.Token));

        // Metadata-stripping StoreAsync<object>(ReadOnlyMemory<object>) must NEVER be called
        await _outbox.DidNotReceive().StoreAsync<object>(
            Arg.Any<ReadOnlyMemory<object>>(),
            Arg.Any<IOutboxTransactionContext>(),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(100)]
    public async Task SEC02_DispatchBatchAsync_WhenTransactionIsNull_AlwaysThrowsFailFastAcrossAllCollectionSizes(int count)
    {
        var dispatcher = new OutboxProcessDispatcher(_outbox);
        var processId = ProcessId.NewId();

        var effects = Enumerable.Range(1, count)
            .Select(i => (ProcessEffect)new ProcessEffect.Event(new AdversarialEvent(i, "data"), "type"))
            .ToList();

        // ACT
        Func<Task> act = async () => await dispatcher.DispatchBatchAsync(effects, processId, transaction: null!);

        // ASSERT: Always throws InvalidOperationException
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
    public async Task SEC02_DispatchEffectsAsync_EveryEffectVariantFailsFastOnNullTransaction()
    {
        var dispatcher = new OutboxProcessDispatcher(_outbox);
        var processId = ProcessId.NewId();

        var variants = new ProcessEffect[]
        {
            new ProcessEffect.Event(new AdversarialEvent(1, "evt"), "evt"),
            new ProcessEffect.Command(new AdversarialCommand(2, "cmd"), "cmd"),
            new ProcessEffect.Compensation(new CompensationAction("step", new { })),
            new ProcessEffect.ScheduleTimeout(TimeSpan.FromSeconds(30), new AdversarialEvent(4, "to"))
        };

        foreach (var effect in variants)
        {
            // Single effect
            Func<Task> actSingle = async () => await dispatcher.DispatchEffectAsync(effect, processId, transaction: null);
            await actSingle.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*IOutboxTransactionContext is required*");

            // Batch effect
            Func<Task> actBatch = async () => await dispatcher.DispatchEffectsAsync(new[] { effect }, processId, transaction: null);
            await actBatch.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*IOutboxTransactionContext is required*");
        }

        // Store is NEVER called
        await _outbox.DidNotReceiveWithAnyArgs().StoreAsync<object>(
            default!,
            default!,
            default,
            default,
            default);
    }

    [Fact]
    public async Task ARCH05_MixedEffectsWithPositiveTimeout_CorrectlyPreservesTimestampsInFallback()
    {
        var baseTime = new DateTimeOffset(2026, 11, 6, 15, 0, 0, TimeSpan.Zero);
        var fakeTime = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(baseTime);
        var dispatcher = new OutboxProcessDispatcher(_outbox, fakeTime);
        var processId = ProcessId.NewId();

        var immediateEvt = new AdversarialEvent(1, "Immediate");
        var delay = TimeSpan.FromMinutes(15);
        var scheduledEvt = new AdversarialEvent(2, "Delayed");

        var effects = new ProcessEffect[]
        {
            new ProcessEffect.Event(immediateEvt, "ImmediateType"),
            new ProcessEffect.ScheduleTimeout(delay, scheduledEvt, "ScheduledType")
        };

        // ACT
        await dispatcher.DispatchBatchAsync(effects, processId, _transaction);

        // ASSERT: Immediate has null deliverAt, Scheduled has baseTime + delay
        await _outbox.Received(1).StoreAsync(
            Arg.Is<AdversarialEvent>(e => ReferenceEquals(e, immediateEvt)),
            Arg.Is<IOutboxTransactionContext>(t => ReferenceEquals(t, _transaction)),
            Arg.Is<OutboxMessageMetadata>(m => m.MessageType == "ImmediateType"),
            Arg.Is<DateTimeOffset?>(d => d == null),
            Arg.Any<CancellationToken>());

        await _outbox.Received(1).StoreAsync(
            Arg.Is<AdversarialEvent>(e => ReferenceEquals(e, scheduledEvt)),
            Arg.Is<IOutboxTransactionContext>(t => ReferenceEquals(t, _transaction)),
            Arg.Is<OutboxMessageMetadata>(m => m.MessageType == "ScheduledType"),
            Arg.Is<DateTimeOffset?>(d => d == baseTime.Add(delay)),
            Arg.Any<CancellationToken>());
    }
}
