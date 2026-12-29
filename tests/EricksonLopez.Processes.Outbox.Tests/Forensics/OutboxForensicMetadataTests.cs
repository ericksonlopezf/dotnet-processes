// Copyright © Erickson Lopez. MIT License.
using System;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Outbox;
using EricksonLopez.Outbox.Diagnostics;
using EricksonLopez.Outbox.Persistence;
using EricksonLopez.Outbox.Serialization;
using EricksonLopez.Outbox.Testing;
using EricksonLopez.Processes.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EricksonLopez.Processes.Outbox.Tests.Forensics;

public sealed record OutboxAuditCommand(string AccountId, decimal Amount);
public sealed record OutboxAuditEvent(string OrderNumber);
public sealed record OutboxAuditCompensation(string ReservationId);

[JsonSerializable(typeof(OutboxAuditCommand))]
[JsonSerializable(typeof(OutboxAuditEvent))]
[JsonSerializable(typeof(OutboxAuditCompensation))]
internal sealed partial class OutboxForensicJsonContext : JsonSerializerContext
{
}

public sealed class OutboxForensicMetadataTests
{
    [Fact]
    public async Task DispatchBatchAsync_WithRealDefaultOutbox_PreservesMessageTypeCorrelationAndCausationMetadata()
    {
        var repository = new InMemoryOutboxStoreRepository(TimeProvider.System);
        var serializer = new NativeAotJsonSerializer(OutboxForensicJsonContext.Default);
        var typeResolver = new InMemoryMessageTypeResolver(
        [
            ("ledger.debit.v1", typeof(OutboxAuditCommand)),
            ("orders.accepted.v1", typeof(OutboxAuditEvent)),
            ("inventory.release.v1", typeof(OutboxAuditCompensation))
        ]);
        var runtimeOptions = Options.Create(new OutboxRuntimeOptions { ThrowOnUnregisteredType = true });
        using var metrics = new OutboxMetrics();

        var realOutbox = new DefaultOutbox(
            repository,
            serializer,
            typeResolver,
            runtimeOptions,
            metrics,
            TimeProvider.System);

        var transaction = Substitute.For<IOutboxTransactionContext>();
        var dispatcher = new OutboxProcessDispatcher(realOutbox, TimeProvider.System);
        var processId = ProcessId.NewId();

        var effects = new ProcessEffect[]
        {
            new ProcessEffect.Command(new OutboxAuditCommand("ACC-01", 150.00m), "ledger.debit.v1"),
            new ProcessEffect.Event(new OutboxAuditEvent("ORD-900"), "orders.accepted.v1"),
            new ProcessEffect.Compensation(new CompensationAction("inventory.release.v1", new OutboxAuditCompensation("RES-77")))
        };

        await dispatcher.DispatchBatchAsync(effects, processId, transaction);

        var pending = repository.GetPending();
        pending.Should().HaveCount(3);
        System.Linq.Enumerable.Select(pending, p => p.MessageType)
            .Should()
            .BeEquivalentTo(["ledger.debit.v1", "orders.accepted.v1", "inventory.release.v1"]);
        pending.Should().OnlyContain(p =>
            p.CorrelationId == processId.Value.ToString() &&
            p.CausationId == processId.Value.ToString());
    }

    [Fact]
    public async Task DispatchEffectsAsync_WithRealDefaultOutboxAndExplicitBusinessCorrelation_PreservesBusinessCorrelationAndCausation()
    {
        var repository = new InMemoryOutboxStoreRepository(TimeProvider.System);
        var serializer = new NativeAotJsonSerializer(OutboxForensicJsonContext.Default);
        var typeResolver = new InMemoryMessageTypeResolver(
        [
            ("ledger.debit.v1", typeof(OutboxAuditCommand))
        ]);
        var runtimeOptions = Options.Create(new OutboxRuntimeOptions { ThrowOnUnregisteredType = true });
        using var metrics = new OutboxMetrics();

        var realOutbox = new DefaultOutbox(
            repository,
            serializer,
            typeResolver,
            runtimeOptions,
            metrics,
            TimeProvider.System);

        var transaction = Substitute.For<IOutboxTransactionContext>();
        var dispatcher = new OutboxProcessDispatcher(realOutbox, TimeProvider.System);
        var processId = ProcessId.NewId();
        var businessCorrelation = CorrelationId.From("TENANT-ACME:INV-2026-9001");
        var explicitCausation = CausationId.From("MSG-CAUSE-7712");
        var effect = new ProcessEffect.Command(new OutboxAuditCommand("ACC-01", 99.00m), "ledger.debit.v1");

        await dispatcher.DispatchEffectAsync(effect, processId, businessCorrelation, explicitCausation, transaction);

        var pending = repository.GetPending();
        pending.Should().ContainSingle();
        pending[0].MessageType.Should().Be("ledger.debit.v1");
        pending[0].CorrelationId.Should().Be("TENANT-ACME:INV-2026-9001");
        pending[0].CausationId.Should().Be("MSG-CAUSE-7712");

        // Exercise IProcessOutboxDispatcher explicit interface overloads (DIM forwarding) with active tracing
        var recordedSpans = new System.Collections.Concurrent.ConcurrentBag<System.Diagnostics.Activity>();
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = source => source.Name == "EricksonLopez.Processes",
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a =>
            {
                if (Equals(a.GetTagItem("process.id"), processId.Value.ToString()))
                {
                    recordedSpans.Add(a);
                }
            }
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);

        IProcessOutboxDispatcher interfaceDispatcher = dispatcher;
        await interfaceDispatcher.DispatchEffectsAsync([effect], processId, businessCorrelation, explicitCausation, transaction);
        await interfaceDispatcher.DispatchBatchAsync([effect], processId, businessCorrelation, explicitCausation, transaction);
        repository.GetPending().Should().HaveCount(3);

        recordedSpans.Should().Contain(a =>
            a.OperationName == "messaging.dispatch" &&
            Equals(a.GetTagItem("messaging.system"), "outbox") &&
            Equals(a.GetTagItem("messaging.operation"), "publish") &&
            Equals(a.GetTagItem("process.effect.type"), nameof(ProcessEffect.Command)));
    }
}
