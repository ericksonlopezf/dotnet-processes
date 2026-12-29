// Copyright © Erickson Lopez. MIT License.
using System;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Outbox;
using EricksonLopez.Outbox.Diagnostics;
using EricksonLopez.Outbox.Persistence;
using EricksonLopez.Outbox.Serialization;
using EricksonLopez.Outbox.Testing;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Storage.Sqlite;
using EricksonLopez.Processes.SystemTextJson;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EricksonLopez.Processes.Outbox.Tests.EnterpriseScenarios;

public sealed record LedgerPostingState(
    string JournalNumber,
    decimal TotalDebits,
    decimal TotalCredits,
    bool IsBalanced) : IProcessState;

public sealed record PostDebitCommand(string AccountCode, decimal Amount);
public sealed record PostCreditCommand(string AccountCode, decimal Amount);
public sealed record JournalBalancedEvent(string JournalNumber, decimal NetZeroBalance);
public sealed record PostJournalEntryTrigger(ProcessId Id, string JournalNumber, decimal Amount);

[JsonSerializable(typeof(LedgerPostingState))]
[JsonSerializable(typeof(PostDebitCommand))]
[JsonSerializable(typeof(PostCreditCommand))]
[JsonSerializable(typeof(JournalBalancedEvent))]
internal sealed partial class LedgerScenarioJsonContext : JsonSerializerContext
{
}

public sealed class DoubleEntryLedgerOutboxScenarioTests
{
    private sealed class LedgerCorrelation : IProcessCorrelation<PostJournalEntryTrigger>
    {
        public ProcessId ExtractProcessId(PostJournalEntryTrigger @event) => @event.Id;
        public CorrelationId ExtractCorrelationId(PostJournalEntryTrigger @event) => CorrelationId.From($"GL-{@event.JournalNumber}");
        public CausationId? ExtractCausationId(PostJournalEntryTrigger @event) => CausationId.From($"CAUSE-{@event.JournalNumber}");
    }

    private sealed class DoubleEntryLedgerProcess :
        IProcess<LedgerPostingState>,
        IProcessHandler<LedgerPostingState, PostJournalEntryTrigger>
    {
        public ProcessType Type => ProcessType.From("accounting.general_ledger.posting");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<LedgerPostingState>> HandleAsync(
            LedgerPostingState state,
            PostJournalEntryTrigger message,
            ProcessContext context)
        {
            var next = state with
            {
                TotalDebits = state.TotalDebits + message.Amount,
                TotalCredits = state.TotalCredits + message.Amount,
                IsBalanced = (state.TotalDebits + message.Amount) - (state.TotalCredits + message.Amount) == 0m
            };

            return ValueTask.FromResult(ProcessTransitionResult<LedgerPostingState>.Complete(
                next,
                effects:
                [
                    new ProcessEffect.Command(new PostDebitCommand("1100-AR", message.Amount), "gl.debit.v1"),
                    new ProcessEffect.Command(new PostCreditCommand("4000-REV", message.Amount), "gl.credit.v1"),
                    new ProcessEffect.Event(new JournalBalancedEvent(message.JournalNumber, next.TotalDebits - next.TotalCredits), "gl.balanced.v1")
                ]));
        }
    }

    [Fact]
    public async Task Scenario02_DoubleEntryGeneralLedger_FaultInSecondOutboxEffectRollsBackSqliteProcessStateAtomicallyAndCommitPreservesMetadata()
    {
        var dbName = $"LedgerSqlite_{Guid.NewGuid():N}";
        var connectionString = $"Data Source={dbName};Mode=Memory;Cache=Shared";
        await using var keepAlive = new SqliteConnection(connectionString);
        await keepAlive.OpenAsync();

        const string ddl = """
            CREATE TABLE ProcessInstances (
                ProcessId TEXT PRIMARY KEY,
                ProcessType TEXT NOT NULL,
                Version INTEGER NOT NULL,
                Status INTEGER NOT NULL,
                Revision INTEGER NOT NULL,
                CorrelationId TEXT NOT NULL,
                StatePayload TEXT NOT NULL,
                RecordedCompensations TEXT NOT NULL DEFAULT '[]',
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL,
                CompletedAt TEXT NULL
            );
            """;
        await using (var cmd = new SqliteCommand(ddl, keepAlive))
        {
            await cmd.ExecuteNonQueryAsync();
        }

        var serializer = new SystemTextJsonProcessStateSerializer<LedgerPostingState>(
            LedgerScenarioJsonContext.Default.LedgerPostingState);
        var sqliteStore = new SqliteProcessStore<LedgerPostingState>(connectionString, serializer);
        var coordinator = new ProcessCoordinator<LedgerPostingState>(sqliteStore);
        var process = new DoubleEntryLedgerProcess();
        var correlation = new LedgerCorrelation();

        // Part A: Fault injected on 2nd Outbox effect inside shared BeginTransactionScope -> atomic rollback leaves ZERO orphaned Completed state in SQLite!
        var failingOutbox = new FaultingSecondEffectOutbox();
        var failingDispatcher = new OutboxProcessDispatcher(failingOutbox);
        var abortedId = ProcessId.NewId();

        await using (var txConn = new SqliteConnection(connectionString))
        {
            await txConn.OpenAsync();
            await using var sqliteTx = (SqliteTransaction)await txConn.BeginTransactionAsync();
            using var scope = sqliteStore.BeginTransactionScope(txConn, sqliteTx);
            var outboxTx = Substitute.For<IOutboxTransactionContext>();

            var execRes = await coordinator.StartAsync(
                process,
                correlation,
                new PostJournalEntryTrigger(abortedId, "JE-2026-ABORT", 7500.00m),
                static e => new LedgerPostingState(e.JournalNumber, 0m, 0m, true));

            Func<Task> act = async () => await failingDispatcher.DispatchEffectsAsync(
                execRes.Effects,
                abortedId,
                execRes.Instance.CorrelationId,
                CausationId.From("CAUSE-JE-2026-ABORT"),
                outboxTx);

            await act.Should().ThrowAsync<InvalidOperationException>();
            await sqliteTx.RollbackAsync();
        }

        // Verify zero orphaned Completed state exists in SQLite after rollback (WIN-05 closed!)
        (await sqliteStore.GetByIdAsync(abortedId)).Should().BeNull();

        // Part B: Clean commit with real DefaultOutbox via DispatchBatchAsync preserves accounting CorrelationId, CausationId, MessageType, and Debits - Credits == 0
        var outboxRepo = new InMemoryOutboxStoreRepository(TimeProvider.System);
        var outboxSerializer = new NativeAotJsonSerializer(LedgerScenarioJsonContext.Default);
        var typeResolver = new InMemoryMessageTypeResolver(
        [
            ("gl.debit.v1", typeof(PostDebitCommand)),
            ("gl.credit.v1", typeof(PostCreditCommand)),
            ("gl.balanced.v1", typeof(JournalBalancedEvent))
        ]);
        using var metrics = new OutboxMetrics();
        var realOutbox = new DefaultOutbox(
            outboxRepo,
            outboxSerializer,
            typeResolver,
            Options.Create(new OutboxRuntimeOptions { ThrowOnUnregisteredType = true }),
            metrics,
            TimeProvider.System);

        var realDispatcher = new OutboxProcessDispatcher(realOutbox, TimeProvider.System);
        var committedId = ProcessId.NewId();

        await using (var txConn = new SqliteConnection(connectionString))
        {
            await txConn.OpenAsync();
            await using var sqliteTx = (SqliteTransaction)await txConn.BeginTransactionAsync();
            using var scope = sqliteStore.BeginTransactionScope(txConn, sqliteTx);
            var outboxTx = Substitute.For<IOutboxTransactionContext>();

            var execRes = await coordinator.StartAsync(
                process,
                correlation,
                new PostJournalEntryTrigger(committedId, "JE-2026-9001", 14250.75m),
                static e => new LedgerPostingState(e.JournalNumber, 0m, 0m, true));

            execRes.Instance.State.TotalDebits.Should().Be(14250.75m);
            execRes.Instance.State.TotalCredits.Should().Be(14250.75m);
            (execRes.Instance.State.TotalDebits - execRes.Instance.State.TotalCredits).Should().Be(0m);

            await realDispatcher.DispatchBatchAsync(
                execRes.Effects,
                committedId,
                execRes.Instance.CorrelationId,
                CausationId.From("CAUSE-JE-2026-9001"),
                outboxTx);

            await sqliteTx.CommitAsync();
        }

        var committedInstance = await sqliteStore.GetByIdAsync(committedId);
        committedInstance.Should().NotBeNull();
        committedInstance!.Status.Should().Be(ProcessStatus.Completed);

        var outboxMessages = outboxRepo.GetPending();
        outboxMessages.Should().HaveCount(3);
        outboxMessages.Select(m => m.MessageType).Should().BeEquivalentTo(["gl.debit.v1", "gl.credit.v1", "gl.balanced.v1"]);
        outboxMessages.Should().OnlyContain(m =>
            m.CorrelationId == "GL-JE-2026-9001" &&
            m.CausationId == "CAUSE-JE-2026-9001");
    }

    private sealed class FaultingSecondEffectOutbox : IOutbox
    {
        private int _callIndex;

        public ValueTask StoreAsync<TMessage>(
            TMessage message,
            IOutboxTransactionContext transaction,
            CancellationToken cancellationToken = default)
            where TMessage : notnull =>
            ValueTask.CompletedTask;

        public ValueTask StoreAsync<TMessage>(
            TMessage message,
            IOutboxTransactionContext transaction,
            OutboxMessageMetadata metadata,
            DateTimeOffset? deliverAt = null,
            CancellationToken cancellationToken = default)
            where TMessage : notnull
        {
            if (Interlocked.Increment(ref _callIndex) == 2)
            {
                throw new InvalidOperationException("Simulated Outbox write failure on Credit leg!");
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask StoreAsync<TMessage>(
            ReadOnlyMemory<TMessage> messages,
            IOutboxTransactionContext transaction,
            CancellationToken cancellationToken = default)
            where TMessage : notnull =>
            ValueTask.CompletedTask;
    }
}
