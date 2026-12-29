// Copyright © Erickson Lopez. MIT License.
using System;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.DependencyInjection;
using EricksonLopez.Processes.Generated;
using EricksonLopez.Processes.SystemTextJson;
using EricksonLopez.Processes.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace EricksonLopez.Processes.Showcase.Levels;

public sealed partial class Level10_EnterpriseArchitecture : ILevel
{
    public int LevelNumber => 10;
    public string Title => "Enterprise Reference Architecture (Migration & Native AOT)";

    public async Task RunAsync()
    {
        Console.WriteLine("=== LEVEL 10: ENTERPRISE ARCHITECTURE (SCHEMA MIGRATION & NATIVE AOT) ===");

        // 1. Multi-version synchronous schema migration pipeline (V1 -> V2 -> V3)
        var pipeline = ProcessStateMigrationPipeline
            .Create<OrderStateV1>(ProcessVersion.From(1))
            .AddStep(new OrderStateV1ToV2Migrator())
            .AddStep(ProcessVersion.From(3), v2 => new OrderStateV3(
                v2.OrderId,
                v2.Customer,
                v2.Total,
                v2.Currency,
                v2.Tax,
                DateTimeOffset.UtcNow,
                "PIPELINE_INLINE_V3"))
            .Build<OrderStateV1>();

        var v1State = new OrderStateV1("ORD-2026-8899", "Enterprise Client Alpha", 45000.00m);
        var v3State = pipeline.Migrate(v1State);
        Console.WriteLine($"  Migrated v{pipeline.FromVersion.Value}->v{pipeline.ToVersion.Value}: Currency={v3State.Currency}, Tax={v3State.Tax:F2}, Tag={v3State.AuditTag}");

        // 2. Layered DI Composition (Abstractions + Engine + Source Generator + SystemTextJson + InMemoryStore)
        var services = new ServiceCollection();
        services.AddProcesses();
        services.AddGeneratedProcesses();
        services.AddSingleton<IProcessStateSerializer<NativePaymentState>>(
            new SystemTextJsonProcessStateSerializer<NativePaymentState>(ShowcaseAotJsonContext.Default.NativePaymentState));
        services.AddSingleton<IProcessStore<NativePaymentState>, InMemoryProcessStore<NativePaymentState>>();
        services.AddProcessCoordinator<NativePaymentState>(opts =>
        {
            opts.MaxConcurrencyRetries = 4;
            opts.InitialBackoffDelay = TimeSpan.FromMilliseconds(10);
        });

        using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<IProcessRegistry>();
        var coordinator = provider.GetRequiredService<IProcessCoordinator<NativePaymentState>>();
        var serializer = provider.GetRequiredService<IProcessStateSerializer<NativePaymentState>>();

        var workflow = new NativePaymentWorkflow();
        var paymentId = Guid.NewGuid();
        var exec = await coordinator.StartAsync(
            workflow,
            new NativePaymentCorrelation(),
            new AuthorizeNativePaymentEvent(paymentId, 999.50m),
            e => new NativePaymentState(e.PaymentId.ToString(), e.Amount, "Pending"));

        var serialized = serializer.Serialize(exec.Instance.State);
        var restored = serializer.Deserialize(serialized);

        Console.WriteLine($"  AOT Registry Has 'native.payment.workflow'={registry.IsRegistered(workflow.Type, workflow.Version)}");
        Console.WriteLine($"  AOT Coordinator Status={exec.Instance.Status}, StateRoundTrip={exec.Instance.State == restored}");
    }

    public sealed record OrderStateV1(string OrderId, string Customer, decimal Total) : IProcessState;
    public sealed record OrderStateV2(string OrderId, string Customer, decimal Total, string Currency, decimal Tax) : IProcessState;
    public sealed record OrderStateV3(string OrderId, string Customer, decimal Total, string Currency, decimal Tax, DateTimeOffset MigratedAt, string AuditTag) : IProcessState;

    public sealed class OrderStateV1ToV2Migrator : IProcessStateMigrator<OrderStateV1, OrderStateV2>
    {
        public ProcessVersion FromVersion => ProcessVersion.From(1);
        public ProcessVersion ToVersion => ProcessVersion.From(2);

        public OrderStateV2 Migrate(OrderStateV1 source)
        {
            ArgumentNullException.ThrowIfNull(source);
            return new OrderStateV2(source.OrderId, source.Customer, source.Total, "USD", source.Total * 0.18m);
        }
    }

    public sealed record NativePaymentState(string PaymentId, decimal Amount, string Status) : IProcessState;
    public sealed record AuthorizeNativePaymentEvent(Guid PaymentId, decimal Amount);

    [JsonSerializable(typeof(NativePaymentState))]
    internal sealed partial class ShowcaseAotJsonContext : JsonSerializerContext
    {
    }

    [ProcessDefinition("native.payment.workflow", 1)]
    public sealed class NativePaymentWorkflow :
        IProcess<NativePaymentState>,
        IProcessHandler<NativePaymentState, AuthorizeNativePaymentEvent>
    {
        public ProcessType Type => ProcessType.From("native.payment.workflow");
        public ProcessVersion Version => ProcessVersion.Initial;

        [ProcessHandler(canInitiate: true)]
        public ValueTask<ProcessTransitionResult<NativePaymentState>> HandleAsync(
            NativePaymentState state,
            AuthorizeNativePaymentEvent eventMessage,
            ProcessContext context) =>
            ValueTask.FromResult(ProcessTransitionResult<NativePaymentState>.Complete(
                state with { Status = "Authorized" }));
    }

    public sealed class NativePaymentCorrelation : IProcessCorrelation<AuthorizeNativePaymentEvent>
    {
        public ProcessId ExtractProcessId(AuthorizeNativePaymentEvent @event) => ProcessId.From(@event.PaymentId);
        public CorrelationId ExtractCorrelationId(AuthorizeNativePaymentEvent @event) => CorrelationId.From(@event.PaymentId.ToString());
    }
}
