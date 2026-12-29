// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Outbox;
using EricksonLopez.Processes.Abstractions;
using NSubstitute;
using Xunit;

namespace EricksonLopez.Processes.Outbox.Tests;

[Trait("Category", "Unit")]
public sealed class Milestone2OutboxChallengerTests
{
    public sealed record SampleCommand(string Value);
    public sealed record SampleEvent(string Name);

    [Fact]
    public async Task SEC02_EmpiricalVerification_DispatchEffectsAsync_NullTransaction_SilentlyDropsAllEffectsWithoutError()
    {
        // ARRANGE: Setup outbox substitute
        var outbox = Substitute.For<IOutbox>();
        var dispatcher = new OutboxProcessDispatcher(outbox);
        var processId = ProcessId.NewId();

        var effects = new ProcessEffect[]
        {
            new ProcessEffect.Command(new SampleCommand("DebitCard"), "ProcessDebit"),
            new ProcessEffect.Event(new SampleEvent("PaymentInitiated"), "PaymentEvent")
        };

        // ACT & ASSERT: EMPIRICAL PROOF OF SEC-02 FAIL-FAST REMEDIATION
        Func<Task> act = async () => await dispatcher.DispatchEffectsAsync(effects, processId, transaction: null);

        // The call fails fast with InvalidOperationException instead of silently dropping side-effects
        (await act.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("*IOutboxTransactionContext is required*", "OutboxProcessDispatcher must enforce active transaction");

        // The outbox received ZERO StoreAsync calls, protecting consistency
        await outbox.DidNotReceiveWithAnyArgs().StoreAsync<object>(
            default!,
            default!,
            default,
            default,
            default);
    }
}
