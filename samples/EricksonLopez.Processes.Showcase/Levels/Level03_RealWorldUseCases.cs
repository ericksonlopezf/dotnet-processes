// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Testing;

namespace EricksonLopez.Processes.Showcase.Levels;

public sealed class Level03_RealWorldUseCases : ILevel
{
    public int LevelNumber => 3;
    public string Title => "Real-World Domain Scenarios (Sagas & Suspended Workflows)";

    public async Task RunAsync()
    {
        Console.WriteLine("=== LEVEL 03: REAL-WORLD DOMAIN SCENARIOS ===");

        // Scenario A: Order Fulfillment Saga with Reverse LIFO Compensation
        var sagaStore = new InMemoryProcessStore<OrderSagaState>();
        var sagaCoordinator = new ProcessCoordinator<OrderSagaState>(sagaStore);
        var saga = new OrderFulfillmentSaga();
        var orderId = Guid.NewGuid();

        await sagaCoordinator.ExecuteAsync(
            saga,
            new OrderCreatedCorrelation(),
            new OrderCreatedEvent(orderId, "CUSTOMER-884", 259.99m),
            e => OrderSagaState.Initial(e.OrderId.ToString(), e.CustomerId, e.Amount),
            canInitiate: true);

        await sagaCoordinator.ExecuteAsync(saga, new PaymentCompletedCorrelation(), new PaymentCompletedEvent(orderId));
        await sagaCoordinator.ExecuteAsync(saga, new InventoryReservedCorrelation(), new InventoryReservedEvent(orderId));
        await sagaCoordinator.ExecuteAsync(saga, new ShipmentFailedCorrelation(), new ShipmentFailedEvent(orderId, "Courier dispatch capacity exceeded"));

        var compensationResult = await sagaCoordinator.CompensateAsync(ProcessId.From(orderId), saga);
        var finalSaga = compensationResult.Instance;
        Console.WriteLine($"  [Saga] Final Status={finalSaga.Status}, Log=[{string.Join(" -> ", finalSaga.State.CompensationAuditLog)}]");

        // Scenario B: Long-Running Invoice Certification with Timeout Intent & Callback
        var invoiceStore = new InMemoryProcessStore<InvoiceState>();
        var invoiceCoordinator = new ProcessCoordinator<InvoiceState>(invoiceStore);
        var invoiceProcess = new InvoiceCertificationProcess();
        var invoiceId = Guid.NewGuid();

        var submitted = await invoiceCoordinator.ExecuteAsync(
            invoiceProcess,
            new SubmitInvoiceCorrelation(),
            new SubmitInvoiceEvent(invoiceId, "TAX-US-991122", 15400.00m),
            e => InvoiceState.Initial(e.InvoiceId.ToString(), e.IssuerTaxId, e.TotalAmount, DateTimeOffset.UtcNow),
            canInitiate: true);

        var certified = await invoiceCoordinator.ExecuteAsync(
            invoiceProcess,
            new InvoiceCertifiedCorrelation(),
            new InvoiceCertifiedEvent(invoiceId, "GOV-CERT-2026-98765"));

        Console.WriteLine($"  [Process] SubmittedStatus={submitted.Instance.Status}, CertifiedStatus={certified.Instance.Status}, Code={certified.Instance.State.CertificationCode}");
    }

    public sealed record OrderSagaState(
        string OrderId,
        string CustomerId,
        decimal Amount,
        bool PaymentCharged,
        bool InventoryReserved,
        List<string> CompensationAuditLog) : IProcessState
    {
        public static OrderSagaState Initial(string orderId, string customerId, decimal amount) =>
            new(orderId, customerId, amount, false, false, []);
    }

    public sealed record OrderCreatedEvent(Guid OrderId, string CustomerId, decimal Amount);
    public sealed record PaymentCompletedEvent(Guid OrderId);
    public sealed record InventoryReservedEvent(Guid OrderId);
    public sealed record ShipmentCreatedEvent(Guid OrderId, string TrackingNumber);
    public sealed record ShipmentFailedEvent(Guid OrderId, string Reason);

    public sealed record ChargePaymentCommand(Guid OrderId, decimal Amount);
    public sealed record ReserveInventoryCommand(Guid OrderId);
    public sealed record CreateShipmentCommand(Guid OrderId);
    public sealed record RefundPaymentCommand(Guid OrderId, decimal Amount);
    public sealed record ReleaseInventoryCommand(Guid OrderId);

    [SagaDefinition("order.fulfillment", 1)]
    public sealed class OrderFulfillmentSaga :
        ISaga<OrderSagaState>,
        ICompensationHandler<OrderSagaState>,
        IProcessHandler<OrderSagaState, OrderCreatedEvent>,
        IProcessHandler<OrderSagaState, PaymentCompletedEvent>,
        IProcessHandler<OrderSagaState, InventoryReservedEvent>,
        IProcessHandler<OrderSagaState, ShipmentCreatedEvent>,
        IProcessHandler<OrderSagaState, ShipmentFailedEvent>
    {
        public ProcessType Type => ProcessType.From("order.fulfillment");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<OrderSagaState>> HandleAsync(
            OrderSagaState state,
            OrderCreatedEvent eventMessage,
            ProcessContext context)
        {
            var updated = state with { OrderId = eventMessage.OrderId.ToString(), CustomerId = eventMessage.CustomerId, Amount = eventMessage.Amount };
            var effect = ProcessEffect.CreateCommand(new ChargePaymentCommand(eventMessage.OrderId, eventMessage.Amount));
            return ValueTask.FromResult(ProcessTransitionResult<OrderSagaState>.Advance(updated, ProcessStatus.Running, effects: [effect]));
        }

        public ValueTask<ProcessTransitionResult<OrderSagaState>> HandleAsync(
            OrderSagaState state,
            PaymentCompletedEvent eventMessage,
            ProcessContext context)
        {
            var updated = state with { PaymentCharged = true };
            var effect = ProcessEffect.CreateCommand(new ReserveInventoryCommand(eventMessage.OrderId));
            var compensation = CompensationStep.Create("ChargePayment", new RefundPaymentCommand(eventMessage.OrderId, state.Amount), context.Now);
            return ValueTask.FromResult(ProcessTransitionResult<OrderSagaState>.Advance(
                updated, ProcessStatus.Running, effects: [effect], recordedCompensations: [compensation]));
        }

        public ValueTask<ProcessTransitionResult<OrderSagaState>> HandleAsync(
            OrderSagaState state,
            InventoryReservedEvent eventMessage,
            ProcessContext context)
        {
            var updated = state with { InventoryReserved = true };
            var effect = ProcessEffect.CreateCommand(new CreateShipmentCommand(eventMessage.OrderId));
            var compensation = CompensationStep.Create("ReserveInventory", new ReleaseInventoryCommand(eventMessage.OrderId), context.Now);
            return ValueTask.FromResult(ProcessTransitionResult<OrderSagaState>.Advance(
                updated, ProcessStatus.Running, effects: [effect], recordedCompensations: [compensation]));
        }

        public ValueTask<ProcessTransitionResult<OrderSagaState>> HandleAsync(
            OrderSagaState state,
            ShipmentCreatedEvent eventMessage,
            ProcessContext context)
        {
            var completedEvent = ProcessEffect.CreateEvent(new { eventMessage.OrderId, eventMessage.TrackingNumber, CompletedAt = context.Now });
            return ValueTask.FromResult(ProcessTransitionResult<OrderSagaState>.Complete(state, effects: [completedEvent]));
        }

        public ValueTask<ProcessTransitionResult<OrderSagaState>> HandleAsync(
            OrderSagaState state,
            ShipmentFailedEvent eventMessage,
            ProcessContext context)
        {
            return ValueTask.FromResult(ProcessTransitionResult<OrderSagaState>.Compensate(
                state,
                compensationActions: [
                    CompensationAction.Create("ReserveInventory", new ReleaseInventoryCommand(eventMessage.OrderId)),
                    CompensationAction.Create("ChargePayment", new RefundPaymentCommand(eventMessage.OrderId, state.Amount))
                ]));
        }

        public ValueTask<ProcessTransitionResult<OrderSagaState>> CompensateAsync(
            OrderSagaState state,
            CompensationAction action,
            ProcessContext context)
        {
            state.CompensationAuditLog.Add(action.StepName);
            var updated = action.StepName switch
            {
                "ReserveInventory" => state with { InventoryReserved = false },
                "ChargePayment" => state with { PaymentCharged = false },
                _ => state
            };

            var effect = ProcessEffect.CreateCommand(action.Payload);
            return ValueTask.FromResult(ProcessTransitionResult<OrderSagaState>.Advance(updated, ProcessStatus.Compensating, effects: [effect]));
        }
    }

    public sealed class OrderCreatedCorrelation : IProcessCorrelation<OrderCreatedEvent>
    {
        public ProcessId ExtractProcessId(OrderCreatedEvent @event) => ProcessId.From(@event.OrderId);
        public CorrelationId ExtractCorrelationId(OrderCreatedEvent @event) => CorrelationId.From(@event.OrderId.ToString());
    }

    public sealed class PaymentCompletedCorrelation : IProcessCorrelation<PaymentCompletedEvent>
    {
        public ProcessId ExtractProcessId(PaymentCompletedEvent @event) => ProcessId.From(@event.OrderId);
        public CorrelationId ExtractCorrelationId(PaymentCompletedEvent @event) => CorrelationId.From(@event.OrderId.ToString());
    }

    public sealed class InventoryReservedCorrelation : IProcessCorrelation<InventoryReservedEvent>
    {
        public ProcessId ExtractProcessId(InventoryReservedEvent @event) => ProcessId.From(@event.OrderId);
        public CorrelationId ExtractCorrelationId(InventoryReservedEvent @event) => CorrelationId.From(@event.OrderId.ToString());
    }

    public sealed class ShipmentFailedCorrelation : IProcessCorrelation<ShipmentFailedEvent>
    {
        public ProcessId ExtractProcessId(ShipmentFailedEvent @event) => ProcessId.From(@event.OrderId);
        public CorrelationId ExtractCorrelationId(ShipmentFailedEvent @event) => CorrelationId.From(@event.OrderId.ToString());
    }

    public sealed record InvoiceState(
        string InvoiceId,
        string IssuerTaxId,
        decimal TotalAmount,
        DateTimeOffset SubmittedAt,
        string? CertificationCode,
        bool IsCertified) : IProcessState
    {
        public static InvoiceState Initial(string invoiceId, string issuerTaxId, decimal totalAmount, DateTimeOffset now) =>
            new(invoiceId, issuerTaxId, totalAmount, now, null, false);
    }

    public sealed record SubmitInvoiceEvent(Guid InvoiceId, string IssuerTaxId, decimal TotalAmount);
    public sealed record InvoiceCertifiedEvent(Guid InvoiceId, string CertificationCode);
    public sealed record InvoiceExpiredEvent(Guid InvoiceId);
    public sealed record InvoiceCertifiedIntegrationEvent(Guid InvoiceId, string CertificationCode, DateTimeOffset CertifiedAt);

    [ProcessDefinition("invoice.certification", 1)]
    public sealed class InvoiceCertificationProcess :
        IProcess<InvoiceState>,
        IProcessHandler<InvoiceState, SubmitInvoiceEvent>,
        IProcessHandler<InvoiceState, InvoiceCertifiedEvent>,
        IProcessHandler<InvoiceState, InvoiceExpiredEvent>
    {
        public ProcessType Type => ProcessType.From("invoice.certification");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<InvoiceState>> HandleAsync(
            InvoiceState state,
            SubmitInvoiceEvent eventMessage,
            ProcessContext context)
        {
            var updated = state with
            {
                InvoiceId = eventMessage.InvoiceId.ToString(),
                IssuerTaxId = eventMessage.IssuerTaxId,
                TotalAmount = eventMessage.TotalAmount,
                SubmittedAt = context.Now
            };

            var timeoutIntent = ProcessEffect.CreateTimeout(
                TimeSpan.FromHours(48),
                new InvoiceExpiredEvent(eventMessage.InvoiceId));

            return ValueTask.FromResult(ProcessTransitionResult<InvoiceState>.Suspend(updated, effects: [timeoutIntent]));
        }

        public ValueTask<ProcessTransitionResult<InvoiceState>> HandleAsync(
            InvoiceState state,
            InvoiceCertifiedEvent eventMessage,
            ProcessContext context)
        {
            var updated = state with { CertificationCode = eventMessage.CertificationCode, IsCertified = true };
            var outbound = ProcessEffect.CreateEvent(new InvoiceCertifiedIntegrationEvent(
                eventMessage.InvoiceId,
                eventMessage.CertificationCode,
                context.Now));

            return ValueTask.FromResult(ProcessTransitionResult<InvoiceState>.Complete(updated, effects: [outbound]));
        }

        public ValueTask<ProcessTransitionResult<InvoiceState>> HandleAsync(
            InvoiceState state,
            InvoiceExpiredEvent eventMessage,
            ProcessContext context)
        {
            return ValueTask.FromResult(ProcessTransitionResult<InvoiceState>.Fail(
                state,
                "Timeout waiting for tax authority certification callback"));
        }
    }

    public sealed class SubmitInvoiceCorrelation : IProcessCorrelation<SubmitInvoiceEvent>
    {
        public ProcessId ExtractProcessId(SubmitInvoiceEvent @event) => ProcessId.From(@event.InvoiceId);
        public CorrelationId ExtractCorrelationId(SubmitInvoiceEvent @event) => CorrelationId.From(@event.InvoiceId.ToString());
    }

    public sealed class InvoiceCertifiedCorrelation : IProcessCorrelation<InvoiceCertifiedEvent>
    {
        public ProcessId ExtractProcessId(InvoiceCertifiedEvent @event) => ProcessId.From(@event.InvoiceId);
        public CorrelationId ExtractCorrelationId(InvoiceCertifiedEvent @event) => CorrelationId.From(@event.InvoiceId.ToString());
    }
}
