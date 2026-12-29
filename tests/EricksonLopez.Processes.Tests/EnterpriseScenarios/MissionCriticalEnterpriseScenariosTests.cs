// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Storage.Sqlite;
using EricksonLopez.Processes.SystemTextJson;
using EricksonLopez.Processes.Testing;
using Microsoft.Data.Sqlite;
using Xunit;

namespace EricksonLopez.Processes.Tests.EnterpriseScenarios;

// Scenario 1: Fiscal Electronic Invoice Certification
public sealed record FiscalInvoiceState(
    string TrackId,
    string FiscalSequenceNumber,
    bool XmlSigned,
    bool IsOutcomeInDoubt,
    int ReconciliationAttempts,
    string? AuthorityAuthorizationCode) : IProcessState;

// Scenario 3: Multi-Warehouse Order Fulfillment with Typed Compensation Payloads
public sealed record MultiWarehouseOrderState(
    string OrderNumber,
    bool FraudHeld,
    bool CardCaptured,
    bool WarehouseAllocated,
    bool CarrierBooked) : IProcessState;

public sealed record FraudHoldReceipt(string HoldId, int RiskScore);
public sealed record PaymentCaptureReceipt(string CaptureId, decimal Amount, string Currency);
public sealed record StockAllocationReceipt(string WarehouseCode, string Sku, int Units);
public sealed record CarrierBookingReceipt(string CarrierCode, string TrackingNumber);

// Scenario 4: Multi-Tenant SaaS Onboarding
public sealed record SaasOnboardingState(
    string TenantId,
    string RequestCode,
    bool EmailVerified,
    bool PhoneVerified,
    bool KycCleared,
    bool SanctionsChecked,
    bool TaxIdValidated,
    bool PlanSubscribed,
    bool AdminProvisioned,
    bool WelcomeTriggered) : IProcessState
{
    public bool AllComplete =>
        EmailVerified && PhoneVerified && KycCleared && SanctionsChecked &&
        TaxIdValidated && PlanSubscribed && AdminProvisioned && WelcomeTriggered;
}

// Scenario 5: Rolling Schema Migration V1 -> V2 -> V3
public sealed record InvoiceSchemaV1(string Number, decimal Amount) : IProcessState;
public sealed record InvoiceSchemaV2(string Number, decimal Amount, string Currency) : IProcessState;
public sealed record InvoiceSchemaV3(string Number, decimal Subtotal, decimal TaxAmount, decimal TotalAmount, string Currency) : IProcessState;

[JsonSerializable(typeof(FiscalInvoiceState))]
[JsonSerializable(typeof(MultiWarehouseOrderState))]
[JsonSerializable(typeof(FraudHoldReceipt))]
[JsonSerializable(typeof(PaymentCaptureReceipt))]
[JsonSerializable(typeof(StockAllocationReceipt))]
[JsonSerializable(typeof(CarrierBookingReceipt))]
[JsonSerializable(typeof(SaasOnboardingState))]
[JsonSerializable(typeof(InvoiceSchemaV1))]
[JsonSerializable(typeof(InvoiceSchemaV2))]
[JsonSerializable(typeof(InvoiceSchemaV3))]
internal sealed partial class EnterpriseScenariosJsonContext : JsonSerializerContext
{
}

public sealed class MissionCriticalEnterpriseScenariosTests
{

    private sealed record InvoiceSubmittedEvent(ProcessId Id, string TrackId, string FiscalSequenceNumber);
    private sealed record InvoiceSignedEvent(ProcessId Id);
    private sealed record TaxAuthorityTimeoutEvent(ProcessId Id);
    private sealed record TaxAuthorityReconciledEvent(ProcessId Id, string Outcome, string? AuthCode, string? RejectionReason);
    private sealed record LateHttpOriginalResponseEvent(ProcessId Id, string AuthCode);

    private sealed class FiscalCorrelation<T> : IProcessCorrelation<T>
    {
        private readonly Func<T, ProcessId> _idExtractor;
        public FiscalCorrelation(Func<T, ProcessId> idExtractor) => _idExtractor = idExtractor;
        public ProcessId ExtractProcessId(T @event) => _idExtractor(@event);
        public CorrelationId ExtractCorrelationId(T @event) => CorrelationId.From($"fiscal-{_idExtractor(@event)}");
    }

    private sealed class FiscalInvoiceCertificationProcess :
        IProcess<FiscalInvoiceState>,
        IProcessHandler<FiscalInvoiceState, InvoiceSubmittedEvent>,
        IProcessHandler<FiscalInvoiceState, InvoiceSignedEvent>,
        IProcessHandler<FiscalInvoiceState, TaxAuthorityTimeoutEvent>,
        IProcessHandler<FiscalInvoiceState, TaxAuthorityReconciledEvent>,
        IProcessHandler<FiscalInvoiceState, LateHttpOriginalResponseEvent>
    {
        public ProcessType Type => ProcessType.From("fiscal.invoice.certification");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<FiscalInvoiceState>> HandleAsync(
            FiscalInvoiceState state,
            InvoiceSubmittedEvent message,
            ProcessContext context) =>
            ValueTask.FromResult(ProcessTransitionResult<FiscalInvoiceState>.Advance(
                state,
                ProcessStatus.Running,
                effects: [new ProcessEffect.Command(message.FiscalSequenceNumber, "SignXmlDocumentCommand")]));

        public ValueTask<ProcessTransitionResult<FiscalInvoiceState>> HandleAsync(
            FiscalInvoiceState state,
            InvoiceSignedEvent message,
            ProcessContext context) =>
            ValueTask.FromResult(ProcessTransitionResult<FiscalInvoiceState>.Advance(
                state with { XmlSigned = true },
                ProcessStatus.Running,
                effects: [new ProcessEffect.Command(state.FiscalSequenceNumber, "TransmitToTaxAuthorityCommand")]));

        public ValueTask<ProcessTransitionResult<FiscalInvoiceState>> HandleAsync(
            FiscalInvoiceState state,
            TaxAuthorityTimeoutEvent message,
            ProcessContext context) =>
            ValueTask.FromResult(ProcessTransitionResult<FiscalInvoiceState>.Suspend(
                state with { IsOutcomeInDoubt = true },
                effects: [new ProcessEffect.ScheduleTimeout(TimeSpan.FromSeconds(30), state.TrackId, "QueryTaxAuthorityReceiptStatusTrigger")]));

        public ValueTask<ProcessTransitionResult<FiscalInvoiceState>> HandleAsync(
            FiscalInvoiceState state,
            TaxAuthorityReconciledEvent message,
            ProcessContext context)
        {
            var updated = state with { ReconciliationAttempts = state.ReconciliationAttempts + 1 };
            return ValueTask.FromResult(message.Outcome switch
            {
                "Accepted" => ProcessTransitionResult<FiscalInvoiceState>.Complete(
                    updated with { IsOutcomeInDoubt = false, AuthorityAuthorizationCode = message.AuthCode },
                    effects: [new ProcessEffect.Event(message.AuthCode!, "PublishCertifiedInvoiceEvent")]),
                "NotReceived" => ProcessTransitionResult<FiscalInvoiceState>.Advance(
                    updated with { IsOutcomeInDoubt = false },
                    ProcessStatus.Running,
                    effects: [new ProcessEffect.Command(state.FiscalSequenceNumber, "TransmitToTaxAuthorityCommand")]),
                _ => ProcessTransitionResult<FiscalInvoiceState>.Fail(
                    updated with { IsOutcomeInDoubt = false },
                    message.RejectionReason ?? "Definitive tax authority fiscal rejection")
            });
        }

        public ValueTask<ProcessTransitionResult<FiscalInvoiceState>> HandleAsync(
            FiscalInvoiceState state,
            LateHttpOriginalResponseEvent message,
            ProcessContext context) =>
            ValueTask.FromResult(ProcessTransitionResult<FiscalInvoiceState>.Complete(
                state with { AuthorityAuthorizationCode = message.AuthCode },
                effects: [new ProcessEffect.Event(message.AuthCode, "PublishCertifiedInvoiceEvent")]));
    }

    [Theory]
    [InlineData("Accepted")]
    [InlineData("NotReceived")]
    [InlineData("Rejected")]
    public async Task Scenario01_FiscalInvoiceCertification_HandlesAmbiguousTimeoutAndAbsorbsLateDuplicateResponses(string reconciliationOutcome)
    {
        var store = new InMemoryProcessStore<FiscalInvoiceState>();
        var coordinator = new ProcessCoordinator<FiscalInvoiceState>(store);
        var process = new FiscalInvoiceCertificationProcess();
        var id = ProcessId.NewId();

        var step1 = await coordinator.StartAsync(
            process,
            new FiscalCorrelation<InvoiceSubmittedEvent>(static e => e.Id),
            new InvoiceSubmittedEvent(id, "TRK-2026-0091", "E310000000042"),
            static e => new FiscalInvoiceState(e.TrackId, e.FiscalSequenceNumber, false, false, 0, null));
        step1.Instance.Status.Should().Be(ProcessStatus.Running);

        var step2 = await coordinator.ResumeAsync(
            process,
            new FiscalCorrelation<InvoiceSignedEvent>(static e => e.Id),
            new InvoiceSignedEvent(id));
        step2.Instance.State.XmlSigned.Should().BeTrue();

        // Ambiguous HTTP timeout -> Suspended + IsOutcomeInDoubt = true (NEVER blind re-transmission!)
        var step3 = await coordinator.ResumeAsync(
            process,
            new FiscalCorrelation<TaxAuthorityTimeoutEvent>(static e => e.Id),
            new TaxAuthorityTimeoutEvent(id));
        step3.Instance.Status.Should().Be(ProcessStatus.Suspended);
        step3.Instance.State.IsOutcomeInDoubt.Should().BeTrue();
        step3.Effects.OfType<ProcessEffect.ScheduleTimeout>().Should().ContainSingle(e => e.TriggerType == "QueryTaxAuthorityReceiptStatusTrigger");
        step3.Effects.OfType<ProcessEffect.Command>().Should().NotContain(e => e.CommandType == "TransmitToTaxAuthorityCommand");

        // Reconcile from Suspended
        var step4 = await coordinator.ResumeAsync(
            process,
            new FiscalCorrelation<TaxAuthorityReconciledEvent>(static e => e.Id),
            new TaxAuthorityReconciledEvent(id, reconciliationOutcome, "AUTH-DGII-88412", "Invalid RNC Checksum"));

        if (reconciliationOutcome == "Accepted")
        {
            step4.Instance.Status.Should().Be(ProcessStatus.Completed);
            step4.Instance.State.AuthorityAuthorizationCode.Should().Be("AUTH-DGII-88412");
            step4.Effects.OfType<ProcessEffect.Event>().Should().ContainSingle(e => e.EventType == "PublishCertifiedInvoiceEvent");

            // Inject late original HTTP response after reconciliation already completed -> absorbed with 0 effects!
            var lateDuplicate = await coordinator.ResumeAsync(
                process,
                new FiscalCorrelation<LateHttpOriginalResponseEvent>(static e => e.Id),
                new LateHttpOriginalResponseEvent(id, "AUTH-DGII-88412"));
            lateDuplicate.Effects.Should().BeEmpty("terminal absorption must prevent duplicate fiscal publication");
            lateDuplicate.Instance.Revision.Should().Be(step4.Instance.Revision);
        }
        else if (reconciliationOutcome == "NotReceived")
        {
            step4.Instance.Status.Should().Be(ProcessStatus.Running);
            step4.Instance.State.IsOutcomeInDoubt.Should().BeFalse();
            step4.Effects.OfType<ProcessEffect.Command>().Should().ContainSingle(e => e.CommandType == "TransmitToTaxAuthorityCommand");
        }
        else
        {
            step4.Instance.Status.Should().Be(ProcessStatus.Failed);
            step4.FailureReason.Should().Be("Invalid RNC Checksum");
        }
    }

    private sealed class MultiWarehouseSaga :
        ISaga<MultiWarehouseOrderState>,
        ICompensationHandler<MultiWarehouseOrderState>
    {
        public ProcessType Type => ProcessType.From("commerce.multiwarehouse.fulfillment");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<MultiWarehouseOrderState>> CompensateAsync(
            MultiWarehouseOrderState state,
            CompensationAction action,
            ProcessContext context)
        {
            switch (action.StepName)
            {
                case "BookCarrierLabel":
                    {
                        var receipt = action.ExtractPayload<CarrierBookingReceipt>();
                        receipt.TrackingNumber.Should().Be("1Z999AA10123456784");
                        return ValueTask.FromResult(ProcessTransitionResult<MultiWarehouseOrderState>.Advance(
                            state with { CarrierBooked = false },
                            ProcessStatus.Compensating,
                            effects: [new ProcessEffect.Command(receipt.TrackingNumber, "VoidCarrierLabelCommand")]));
                    }

                case "AllocateWarehouseAlpha":
                    {
                        var receipt = action.ExtractPayload<StockAllocationReceipt>();
                        receipt.WarehouseCode.Should().Be("WH-ALPHA");
                        receipt.Units.Should().Be(4);
                        return ValueTask.FromResult(ProcessTransitionResult<MultiWarehouseOrderState>.Advance(
                            state with { WarehouseAllocated = false },
                            ProcessStatus.Compensating,
                            effects: [new ProcessEffect.Command(receipt.Sku, "ReleaseWarehouseStockCommand")]));
                    }

                case "CaptureCardPayment":
                    {
                        var receipt = action.ExtractPayload<PaymentCaptureReceipt>();
                        receipt.CaptureId.Should().Be("CAP-7741");
                        throw new CompensationFailedException(
                            context.ProcessId,
                            action.StepName,
                            "GatewayDown: Acquirer fault on Host=payments.bank;Password=UltraSecretBankPwd99!;");
                    }

                default:
                    throw new InvalidOperationException($"Unexpected step {action.StepName}");
            }
        }
    }

    [Fact]
    public async Task Scenario03_MultiWarehouseFulfillmentOnRealSqlite_TypedPayloadsRoundTripAndMidRollbackFailurePreservesForensicsAndScrubsSecrets()
    {
        // Register typed compensation payload JsonTypeInfo context so SQL round-trip is 100% Native AOT safe and lossless!
        CompensationStepJsonSerializer.RegisterSerializerOptions(EnterpriseScenariosJsonContext.Default.Options);

        var dbName = $"MultiWarehouse_{Guid.NewGuid():N}";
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

        var serializer = new SystemTextJsonProcessStateSerializer<MultiWarehouseOrderState>(
            EnterpriseScenariosJsonContext.Default.MultiWarehouseOrderState);
        var sqliteStore = new SqliteProcessStore<MultiWarehouseOrderState>(connectionString, serializer);
        var coordinator = new ProcessCoordinator<MultiWarehouseOrderState>(sqliteStore);
        var saga = new MultiWarehouseSaga();
        var id = ProcessId.NewId();
        var now = new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);

        var created = ProcessInstance<MultiWarehouseOrderState>.Create(
            id,
            saga.Type,
            saga.Version,
            CorrelationId.From($"ORD-MW-{id}"),
            new MultiWarehouseOrderState("ORD-9901", false, false, false, false),
            now);
        (await sqliteStore.SaveAsync(created)).Should().Be(ProcessSaveResult.Success);

        var steps = new[]
        {
            CompensationStep.Create("HoldFraudScore", new FraudHoldReceipt("FRD-01", 12), now.AddSeconds(1)),
            CompensationStep.Create("CaptureCardPayment", new PaymentCaptureReceipt("CAP-7741", 1250.50m, "USD"), now.AddSeconds(2)),
            CompensationStep.Create("AllocateWarehouseAlpha", new StockAllocationReceipt("WH-ALPHA", "SKU-NVME-2TB", 4), now.AddSeconds(3)),
            CompensationStep.Create("BookCarrierLabel", new CarrierBookingReceipt("DHL", "1Z999AA10123456784"), now.AddSeconds(4))
        };

        var runningWith4Steps = created.Advance(
            new MultiWarehouseOrderState("ORD-9901", true, true, true, true),
            ProcessStatus.Running,
            now.AddSeconds(4),
            newCompensations: steps);
        (await sqliteStore.SaveAsync(runningWith4Steps)).Should().Be(ProcessSaveResult.Success);

        Activity? capturedCompActivity = null;
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == ProcessDiagnostics.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a =>
            {
                if (Equals(a.GetTagItem("process.id"), id.ToString()) && a.DisplayName.Contains("Compensate", StringComparison.Ordinal))
                {
                    capturedCompActivity = a;
                }
            }
        };
        ActivitySource.AddActivityListener(activityListener);

        var durablyCheckpointedEffects = new List<ProcessEffect>();
        var result = await coordinator.CompensateAsync(
            id,
            saga,
            (_, stepEffects, _) =>
            {
                durablyCheckpointedEffects.AddRange(stepEffects);
                return ValueTask.CompletedTask;
            });

        // Verify post-failure database state in real SQLite
        result.Instance.Status.Should().Be(ProcessStatus.Failed);
        result.Effects.Should().HaveCount(2, "effects from steps 4 and 3 must be returned so carrier and stock releases are not lost");
        durablyCheckpointedEffects.Should().HaveCount(2);

        var persisted = await sqliteStore.GetByIdAsync(id);
        persisted.Should().NotBeNull();
        persisted!.Status.Should().Be(ProcessStatus.Failed);
        persisted.CompletedAt.Should().NotBeNull();
        persisted.RecordedCompensations.Should().HaveCount(2);
        persisted.RecordedCompensations[0].StepName.Should().Be("HoldFraudScore");
        persisted.RecordedCompensations[0].HasFailed.Should().BeFalse();
        persisted.RecordedCompensations[0].ExtractPayload<FraudHoldReceipt>().HoldId.Should().Be("FRD-01");

        persisted.RecordedCompensations[1].StepName.Should().Be("CaptureCardPayment");
        persisted.RecordedCompensations[1].HasFailed.Should().BeTrue();
        persisted.RecordedCompensations[1].FailedAt.Should().NotBeNull();
        persisted.RecordedCompensations[1].FailureReason.Should().Contain("GatewayDown");

        // Verify OpenTelemetry span scrubbed the connection string secret!
        capturedCompActivity.Should().NotBeNull();
        capturedCompActivity!.Status.Should().Be(ActivityStatusCode.Error);
        var eventReasons = capturedCompActivity.Events
            .SelectMany(e => e.Tags)
            .Where(t => t.Key == "error.reason")
            .Select(t => t.Value?.ToString() ?? string.Empty)
            .ToList();
        eventReasons.Should().NotBeEmpty();
        eventReasons.Should().OnlyContain(r => !r.Contains("UltraSecretBankPwd99", StringComparison.Ordinal) && r.Contains("[REDACTED]", StringComparison.Ordinal));
    }

    private sealed record OnboardingWebhook(string TenantId, string RequestCode, string WebhookKind);

    private sealed class TenantWebhookCorrelation : IProcessCorrelation<OnboardingWebhook>
    {
        public ProcessId ExtractProcessId(OnboardingWebhook @event)
        {
            var composite = CompositeCorrelationKey.Create(@event.TenantId, @event.RequestCode);
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(composite.ToString()));
            Span<byte> guidBytes = stackalloc byte[16];
            hash.AsSpan(0, 16).CopyTo(guidBytes);
            guidBytes[7] = (byte)((guidBytes[7] & 0x0F) | 0x50);
            guidBytes[8] = (byte)((guidBytes[8] & 0x3F) | 0x80);
            return ProcessId.From(new Guid(guidBytes));
        }

        public CorrelationId ExtractCorrelationId(OnboardingWebhook @event) =>
            CompositeCorrelationKey.Create(@event.TenantId, @event.RequestCode).ToCorrelationId();
    }

    private sealed class SaasOnboardingProcess :
        IProcess<SaasOnboardingState>,
        IProcessHandler<SaasOnboardingState, OnboardingWebhook>
    {
        public ProcessType Type => ProcessType.From("saas.tenant.onboarding");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<SaasOnboardingState>> HandleAsync(
            SaasOnboardingState state,
            OnboardingWebhook message,
            ProcessContext context)
        {
            if (!string.Equals(state.TenantId, message.TenantId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Cross-tenant contamination detected: state={state.TenantId}, msg={message.TenantId}");
            }

            var next = message.WebhookKind switch
            {
                "EmailVerified" => state with { EmailVerified = true },
                "PhoneVerified" => state with { PhoneVerified = true },
                "KycCleared" => state with { KycCleared = true },
                "SanctionsChecked" => state with { SanctionsChecked = true },
                "TaxIdValidated" => state with { TaxIdValidated = true },
                "PlanSubscribed" => state with { PlanSubscribed = true },
                "AdminProvisioned" => state with { AdminProvisioned = true },
                "WelcomeTriggered" => state with { WelcomeTriggered = true },
                _ => state
            };

            return ValueTask.FromResult(next.AllComplete
                ? ProcessTransitionResult<SaasOnboardingState>.Complete(
                    next,
                    effects: [new ProcessEffect.Event(next.TenantId, "TenantActivatedEvent")])
                : ProcessTransitionResult<SaasOnboardingState>.Advance(next, ProcessStatus.Running));
        }
    }

    [Fact]
    public async Task Scenario04_MultiTenantSaasOnboarding_64ConcurrentOutOfOrderWebhooks_ConvergesAll8TenantsWithZeroCrossTenantLeak()
    {
        var store = new InMemoryProcessStore<SaasOnboardingState>();
        var coordinator = new ProcessCoordinator<SaasOnboardingState>(
            store,
            options: new ProcessCoordinatorOptions { MaxConcurrencyRetries = 24 },
            backoffStrategy: static _ => TimeSpan.Zero);

        var process = new SaasOnboardingProcess();
        var correlation = new TenantWebhookCorrelation();
        const string sharedRequestCode = "REQ-2026-0001";

        var tenants = Enumerable.Range(1, 8).Select(i => $"tenant-{i:D2}").ToArray();
        var webhookKinds = new[]
        {
            "EmailVerified", "PhoneVerified", "KycCleared", "SanctionsChecked",
            "TaxIdValidated", "PlanSubscribed", "AdminProvisioned", "WelcomeTriggered"
        };

        // 64 concurrent out-of-order webhooks + 16 duplicate deliveries = 80 concurrent operations!
        var allWebhooks = tenants
            .SelectMany((t, tIdx) => webhookKinds.Reverse().Skip(tIdx % 3).Concat(webhookKinds.Reverse().Take(tIdx % 3))
                .Select(k => new OnboardingWebhook(t, sharedRequestCode, k)))
            .Concat(tenants.SelectMany(t => new[]
            {
                new OnboardingWebhook(t, sharedRequestCode, "KycCleared"),
                new OnboardingWebhook(t, sharedRequestCode, "WelcomeTriggered")
            }))
            .ToArray();

        var tasks = allWebhooks.Select(wh =>
            coordinator.StartAsync(
                process,
                correlation,
                wh,
                static e => new SaasOnboardingState(e.TenantId, e.RequestCode, false, false, false, false, false, false, false, false)).AsTask());

        var results = await Task.WhenAll(tasks);
        results.Should().OnlyContain(r => r.IsSuccess);

        foreach (var tenant in tenants)
        {
            var corr = CompositeCorrelationKey.Create(tenant, sharedRequestCode).ToCorrelationId();
            var hydrated = await store.GetByCorrelationIdAsync(corr);
            hydrated.Should().NotBeNull();
            hydrated!.Status.Should().Be(ProcessStatus.Completed);
            hydrated.State.TenantId.Should().Be(tenant);
            hydrated.State.AllComplete.Should().BeTrue();
        }
    }

    [Fact]
    public void Scenario05_ZeroDowntimeRollingMigration_PreservesExactDecimalPrecisionAndRejectsVersionGapsOrRegressions()
    {
        var v1ToV3Pipeline = ProcessStateMigrationPipeline
            .Create<InvoiceSchemaV1>(ProcessVersion.From(1))
            .AddStep<InvoiceSchemaV2>(
                ProcessVersion.From(2),
                static v1 => new InvoiceSchemaV2(v1.Number, v1.Amount, "DOP"))
            .AddStep<InvoiceSchemaV3>(
                ProcessVersion.From(3),
                static v2 =>
                {
                    var tax = Math.Round(v2.Amount * 0.18m, 4, MidpointRounding.ToEven);
                    return new InvoiceSchemaV3(v2.Number, v2.Amount, tax, v2.Amount + tax, v2.Currency);
                })
            .Build<InvoiceSchemaV1>();

        var legacyV1 = new InvoiceSchemaV1("FAC-2026-7781", 19999.95m);
        var migratedV3 = v1ToV3Pipeline.Migrate(legacyV1);

        migratedV3.Number.Should().Be("FAC-2026-7781");
        migratedV3.Currency.Should().Be("DOP");
        migratedV3.Subtotal.Should().Be(19999.95m);
        migratedV3.TaxAmount.Should().Be(3599.9910m);
        migratedV3.TotalAmount.Should().Be(23599.9410m);

        // Advance migrated state in a v3 ProcessInstance
        var now = DateTimeOffset.UtcNow;
        var v3Instance = ProcessInstance<InvoiceSchemaV3>.Create(
            ProcessId.NewId(),
            ProcessType.From("billing.invoice"),
            ProcessVersion.From(3),
            CorrelationId.From("FAC-2026-7781"),
            migratedV3,
            now).Advance(migratedV3, ProcessStatus.Completed, now.AddSeconds(1));

        v3Instance.Version.Should().Be(ProcessVersion.From(3));
        v3Instance.Revision.Should().Be(Revision.From(2));

        // Reject backward regression V2 -> V1
        Action regressionAct = () => ProcessStateMigrationPipeline
            .Create<InvoiceSchemaV2>(ProcessVersion.From(2))
            .AddStep<InvoiceSchemaV3>(ProcessVersion.From(1), static s => new InvoiceSchemaV3(s.Number, s.Amount, 0m, s.Amount, s.Currency));
        regressionAct.Should().Throw<InvalidOperationException>();

        // Reject wrong TFrom type at Build<TFrom>()
        Action wrongTFromAct = () => ProcessStateMigrationPipeline
            .Create<InvoiceSchemaV1>(ProcessVersion.From(1))
            .AddStep<InvoiceSchemaV2>(ProcessVersion.From(2), static v1 => new InvoiceSchemaV2(v1.Number, v1.Amount, "USD"))
            .Build<InvoiceSchemaV2>();
        wrongTFromAct.Should().Throw<InvalidOperationException>();
    }
}
