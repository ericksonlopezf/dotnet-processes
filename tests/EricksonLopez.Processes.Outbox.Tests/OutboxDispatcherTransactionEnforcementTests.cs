// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Outbox;
using EricksonLopez.Outbox.Persistence;
using EricksonLopez.Processes.Abstractions;
using NSubstitute;
using Xunit;

namespace EricksonLopez.Processes.Outbox.Tests;

[Trait("Category", "Unit")]
public sealed class OutboxDispatcherTransactionEnforcementTests
{
    private readonly IOutbox _outbox = Substitute.For<IOutbox>();

    public sealed record SampleTestEvent(string Name);
    public sealed record SampleTestCommand(string Action);

    [Fact]
    public async Task DispatchEffectsAsync_WhenTransactionIsNull_ThrowsInvalidOperationException()
    {
        // Arrange
        var dispatcher = new OutboxProcessDispatcher(_outbox);
        var processId = ProcessId.NewId();
        var effects = new ProcessEffect[]
        {
            new ProcessEffect.Event(new SampleTestEvent("OrderPlaced"), "OrderPlaced")
        };

        // Act
        Func<Task> act = async () => await dispatcher.DispatchEffectsAsync(effects, processId, transaction: null);

        // Assert: SEC-02 / ARCH-05 transaction enforcement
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
    public async Task DispatchEffectAsync_WhenTransactionIsNull_ThrowsInvalidOperationException()
    {
        // Arrange
        var dispatcher = new OutboxProcessDispatcher(_outbox);
        var processId = ProcessId.NewId();
        var effect = new ProcessEffect.Command(new SampleTestCommand("ChargeCard"), "ChargeCard");

        // Act
        Func<Task> act = async () => await dispatcher.DispatchEffectAsync(effect, processId, transaction: null);

        // Assert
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
    public async Task DispatchBatchAsync_WhenTransactionIsNull_ThrowsInvalidOperationException()
    {
        // Arrange
        var dispatcher = new OutboxProcessDispatcher(_outbox);
        var processId = ProcessId.NewId();
        var effects = new ProcessEffect[]
        {
            new ProcessEffect.Event(new SampleTestEvent("OrderSubmitted"), "OrderSubmitted")
        };

        // Act
        Func<Task> act = async () => await dispatcher.DispatchBatchAsync(effects, processId, transaction: null!);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*IOutboxTransactionContext is required*");

        await _outbox.DidNotReceiveWithAnyArgs().StoreAsync<object>(
            default!,
            default!,
            default,
            default,
            default);
    }
}
