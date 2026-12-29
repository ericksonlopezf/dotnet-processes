// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Storage.PostgreSql;
using Npgsql;

namespace EricksonLopez.Processes.Showcase.Levels;

public sealed class Level08_Customization : ILevel
{
    public int LevelNumber => 8;
    public string Title => "Custom Extensibility & Seam Replacement";

    public async Task RunAsync()
    {
        Console.WriteLine("=== LEVEL 08: CUSTOM EXTENSIBILITY & SEAM REPLACEMENT ===");

        // 1. Custom IProcessStore<TState>
        var customStore = new AuditingProcessStore<CustomAuditState>();
        var coordinator = new ProcessCoordinator<CustomAuditState>(customStore);
        var process = new CustomAuditProcess();
        var correlation = new EditPayloadCorrelation();
        var id = Guid.NewGuid();

        await coordinator.ExecuteAsync(process, correlation, new EditPayloadEvent(id, "Draft v1"), e => new CustomAuditState(e.NewPayload, 0), canInitiate: true);
        await coordinator.ExecuteAsync(process, correlation, new EditPayloadEvent(id, "Published v2"));
        var byCorr = await customStore.GetByCorrelationIdAsync(CorrelationId.From(id.ToString()));
        Console.WriteLine($"  CustomStore Saves={customStore.SaveOperationsCount}, FoundByCorrelation={byCorr is not null}");

        // 2. Custom IProcessStateSerializer<TState>
        var serializer = new CompactFormatProcessStateSerializer();
        var compact = new CompactState(42, "PRJ-ALPHA-01", 125000.50m);
        var bytes = serializer.Serialize(compact);
        var restored = serializer.Deserialize(bytes);
        Console.WriteLine($"  CustomSerializer Bytes={bytes.Length}, Match={compact == restored}");

        // 3. Custom ISagaSnapshotRepository<TState>
        var snapshotRepo = new InMemorySagaSnapshotRepository<SubscriptionState>();
        var subId = ProcessId.NewId();
        await snapshotRepo.SaveSnapshotAsync(subId, Revision.From(5), new SubscriptionState("SUB-001", "Pro", 5, true));
        var latest = await snapshotRepo.GetLatestSnapshotAsync(subId);
        Console.WriteLine($"  SnapshotRepo RestoredRevision={latest?.Revision.Value}, Count={snapshotRepo.Count}");

        // 4. Flat Storage DTOs: ProcessStateRecord & PersistedCompensationStepRecord
        var now = DateTimeOffset.UtcNow;
        var compRecord = new PersistedCompensationStepRecord("ReserveStock", now, "{\"sku\":\"SKU-1\"}", FailureReason: null, FailedAt: null);
        var stateRecord = new ProcessStateRecord
        {
            ProcessId = ProcessId.NewId().Value.ToString(),
            ProcessType = "shipment.fulfillment",
            Version = "1",
            Status = (int)ProcessStatus.Running,
            Revision = Revision.Initial.Value,
            CorrelationId = CorrelationId.NewId().Value,
            StatePayload = "{\"ShipmentId\":\"SHP-001\"}",
            RecordedCompensationsPayload = "[]",
            CreatedAt = now,
            UpdatedAt = now,
            CompletedAt = null
        };
        Console.WriteLine($"  FlatDTOs -> StateRecord.Status={(ProcessStatus)stateRecord.Status}, CompRecord.Step={compRecord.StepName}");

        // 5. Custom IProcessProjectionWriter<TState> implementation verification
        IProcessProjectionWriter<CustomAuditState> projectionWriter = new AuditProjectionWriter();
        Console.WriteLine($"  PostgreSql ProjectionWriter Type={projectionWriter.GetType().Name}");
    }

    public sealed record CustomAuditState(string Payload, int EditCount) : IProcessState;
    public sealed record EditPayloadEvent(Guid ProcessId, string NewPayload);
    public sealed record CompactState(int Id, string Code, decimal Balance) : IProcessState;
    public sealed record SubscriptionState(string SubscriptionId, string Plan, int BillingCyclesCompleted, bool IsActive) : IProcessState;

    public sealed class AuditingProcessStore<TState> : IProcessStore<TState>
        where TState : notnull
    {
        private readonly ConcurrentDictionary<ProcessId, ProcessInstance<TState>> _db = new();
        public int SaveOperationsCount { get; private set; }

        public ValueTask<ProcessInstance<TState>?> GetByIdAsync(ProcessId id, CancellationToken cancellationToken = default)
        {
            _db.TryGetValue(id, out var instance);
            return ValueTask.FromResult(instance);
        }

        public ValueTask<ProcessSaveResult> SaveAsync(ProcessInstance<TState> instance, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(instance);
            SaveOperationsCount++;
            _db[instance.Id] = instance;
            return ValueTask.FromResult(ProcessSaveResult.Success);
        }

        public ValueTask<bool> ExistsAsync(ProcessId id, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(_db.ContainsKey(id));

        public ValueTask<ProcessInstance<TState>?> GetByCorrelationIdAsync(CorrelationId correlationId, CancellationToken cancellationToken = default)
        {
            foreach (var inst in _db.Values)
            {
                if (inst.CorrelationId == correlationId)
                {
                    return ValueTask.FromResult<ProcessInstance<TState>?>(inst);
                }
            }

            return ValueTask.FromResult<ProcessInstance<TState>?>(null);
        }
    }

    public sealed class CustomAuditProcess :
        IProcess<CustomAuditState>,
        IProcessHandler<CustomAuditState, EditPayloadEvent>
    {
        public ProcessType Type => ProcessType.From("custom.audit.process");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<CustomAuditState>> HandleAsync(
            CustomAuditState state,
            EditPayloadEvent eventMessage,
            ProcessContext context) =>
            ValueTask.FromResult(ProcessTransitionResult<CustomAuditState>.Advance(
                state with { Payload = eventMessage.NewPayload, EditCount = state.EditCount + 1 }));
    }

    public sealed class EditPayloadCorrelation : IProcessCorrelation<EditPayloadEvent>
    {
        public ProcessId ExtractProcessId(EditPayloadEvent @event) => ProcessId.From(@event.ProcessId);
        public CorrelationId ExtractCorrelationId(EditPayloadEvent @event) => CorrelationId.From(@event.ProcessId.ToString());
    }

    public sealed class CompactFormatProcessStateSerializer : IProcessStateSerializer<CompactState>
    {
        public byte[] Serialize(CompactState state)
        {
            ArgumentNullException.ThrowIfNull(state);
            return Encoding.UTF8.GetBytes($"{state.Id.ToString(CultureInfo.InvariantCulture)}|{state.Code}|{state.Balance.ToString(CultureInfo.InvariantCulture)}");
        }

        public CompactState Deserialize(ReadOnlySpan<byte> data)
        {
            var parts = Encoding.UTF8.GetString(data).Split('|');
            return new CompactState(
                int.Parse(parts[0], CultureInfo.InvariantCulture),
                parts[1],
                decimal.Parse(parts[2], CultureInfo.InvariantCulture));
        }
    }

    public sealed class InMemorySagaSnapshotRepository<TState> : ISagaSnapshotRepository<TState>
        where TState : notnull
    {
        private readonly ConcurrentDictionary<ProcessId, (Revision Revision, TState State)> _snapshots = new();

        public int Count => _snapshots.Count;

        public ValueTask SaveSnapshotAsync(ProcessId processId, Revision revision, TState state, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(state);
            _snapshots[processId] = (revision, state);
            return ValueTask.CompletedTask;
        }

        public ValueTask<(Revision Revision, TState State)?> GetLatestSnapshotAsync(ProcessId processId, CancellationToken cancellationToken = default) =>
            _snapshots.TryGetValue(processId, out var snapshot)
                ? ValueTask.FromResult<(Revision, TState)?>(snapshot)
                : ValueTask.FromResult<(Revision, TState)?>(null);
    }

    public sealed class AuditProjectionWriter : IProcessProjectionWriter<CustomAuditState>
    {
        public ValueTask ProjectAsync(
            ProcessInstance<CustomAuditState> instance,
            NpgsqlConnection connection,
            NpgsqlTransaction transaction,
            CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }
}
