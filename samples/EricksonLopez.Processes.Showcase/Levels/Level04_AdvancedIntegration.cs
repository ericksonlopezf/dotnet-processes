// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Events.Contracts;
using EricksonLopez.Events.Identifiers;
using EricksonLopez.Mediator;
using EricksonLopez.Outbox;
using EricksonLopez.Outbox.Persistence;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Events;
using EricksonLopez.Processes.Generated;
using EricksonLopez.Processes.Mediator;
using EricksonLopez.Processes.Outbox;
using Microsoft.Extensions.DependencyInjection;

namespace EricksonLopez.Processes.Showcase.Levels;

public sealed class Level04_AdvancedIntegration : ILevel
{
    public int LevelNumber => 4;
    public string Title => "Advanced Pipelines, Dispatchers & Compile-Time Tooling";

    public async Task RunAsync()
    {
        Console.WriteLine("=== LEVEL 04: ADVANCED PIPELINES, DISPATCHERS & ROSLYN TOOLING ===");

        // 1. Compile-Time Roslyn Generator (EricksonLopez.Processes.Generator) & Analyzers (PROC001..PROC003)
        var generatedRegistry = GeneratedProcessRegistry.CreateRegistry();
        var manualRegistry = new ProcessRegistry();
        GeneratedProcessRegistry.RegisterDiscoveredProcesses(manualRegistry);

        var services = new ServiceCollection();
        services.AddGeneratedProcesses();
        services.AddProcessesOutbox();
        services.AddProcessesMediator();
        services.AddProcessesMediator(opts => opts.MapCommand<DecoupledDomainCommand>(c => new ProcessCommand(c.Operation, c.TargetId)));
        services.AddProcessEventsDispatcher();

        using var provider = services.BuildServiceProvider();
        var diRegistry = provider.GetRequiredService<IProcessRegistry>();
        Console.WriteLine($"  GeneratedRegistry Count={generatedRegistry.RegisteredProcesses.Count}, DI Registered={diRegistry.IsRegistered(ProcessType.From("showcase.attributed"), ProcessVersion.Initial)}");

        var processId = ProcessId.NewId();
        var correlationId = EricksonLopez.Processes.Abstractions.CorrelationId.From("CORR-L04-001");
        var causationId = EricksonLopez.Processes.Abstractions.CausationId.From("CAUSE-L04-001");

        // 2. Transactional Outbox Dispatcher
        var outbox = new InMemoryOutbox();
        var outboxDispatcher = new OutboxProcessDispatcher(outbox);
        var transaction = new DummyOutboxTransaction();
        var outboxEffects = new ProcessEffect[]
        {
            ProcessEffect.CreateCommand(new ChargeCardCommand(processId.Value, 199.95m), "ChargeCardCommand"),
            ProcessEffect.CreateEvent(new OrderConfirmedEvent(processId.Value), "OrderConfirmedEvent"),
            ProcessEffect.CreateTimeout(TimeSpan.FromHours(24), new SlaExpiredTrigger(processId.Value), "SlaExpiredTrigger"),
            ProcessEffect.CreateCompensation("ChargeCard", new RefundCardCommand(processId.Value, 199.95m))
        };

        await outboxDispatcher.DispatchEffectAsync(outboxEffects[0], processId, transaction);
        await outboxDispatcher.DispatchEffectsAsync(outboxEffects, processId, transaction);
        await outboxDispatcher.DispatchBatchAsync(outboxEffects[..2], processId, transaction);
        await outboxDispatcher.DispatchEffectAsync(outboxEffects[0], processId, correlationId, causationId, transaction);
        await outboxDispatcher.DispatchEffectsAsync(outboxEffects, processId, correlationId, causationId, transaction);
        await outboxDispatcher.DispatchBatchAsync(outboxEffects[..2], processId, correlationId, causationId, transaction);
        Console.WriteLine($"  Outbox Stored Messages={outbox.StoredMessages.Count}");

        // 3. In-Memory Mediator Dispatcher
        var mediator = new InMemoryMediator();
        var mediatorOptions = new MediatorProcessDispatcherOptions()
            .MapCommand<DecoupledDomainCommand>(cmd => new ProcessCommand(cmd.Operation, cmd.TargetId))
            .MapNotification<DecoupledDomainEvent>(evt => new ProcessNotification(evt.Topic, evt.TargetId))
            .RegisterHandler<CustomRoutedPayload>((med, payload, ct) =>
                med.Publish(new ProcessNotification(payload.CustomAction, payload.TargetId), ct));

        var mediatorDispatcher = new MediatorProcessDispatcher(mediator, options: mediatorOptions);
        mediatorDispatcher.OnUnrecognizedPayload = (_, _, _) => { };

        var mediatorEffects = new ProcessEffect[]
        {
            ProcessEffect.CreateCommand(new ProcessCommand("ProvisionResource", processId.Value)),
            ProcessEffect.CreateCommand(new DecoupledDomainCommand("MappedCommand", processId.Value)),
            ProcessEffect.CreateCommand(new CustomRoutedPayload("CustomRouted", processId.Value)),
            ProcessEffect.CreateEvent(new ProcessNotification("ResourceProvisioned", processId.Value)),
            ProcessEffect.CreateEvent(new DecoupledDomainEvent("MappedNotification", processId.Value)),
            ProcessEffect.CreateTimeout(TimeSpan.Zero, new ProcessNotification("ImmediateTimeout", processId.Value))
        };

        await mediatorDispatcher.DispatchEffectAsync(mediatorEffects[0], processId);
        await mediatorDispatcher.DispatchEffectsAsync(mediatorEffects, processId);
        Console.WriteLine($"  Mediator -> Commands={mediator.SentCommands.Count}, Notifications={mediator.PublishedNotifications.Count}");

        // 4. Event Bus Dispatcher
        var publisher = new InMemoryEventPublisher();
        var eventDispatcher = new EventProcessDispatcher(publisher);
        var domainEvent = new SampleDomainEvent("OrderPaymentCaptured", processId.Value);
        var eventEffects = new ProcessEffect[] { ProcessEffect.CreateEvent(domainEvent) };

        await eventDispatcher.DispatchEffectAsync(eventEffects[0], processId);
        await eventDispatcher.DispatchEffectsAsync(eventEffects, processId);
        Console.WriteLine($"  EventBus Published={publisher.PublishedEvents.Count}");
    }

    [ProcessType("showcase.attributed")]
    public sealed record AttributedState(string Id, bool Done) : IProcessState;
    public sealed record AttributedStartEvent(Guid Id);

    [ProcessDefinition("showcase.attributed", 1)]
    public sealed class AttributedProcess :
        IProcess<AttributedState>,
        IProcessHandler<AttributedState, AttributedStartEvent>
    {
        public ProcessType Type => ProcessType.From("showcase.attributed");
        public ProcessVersion Version => ProcessVersion.Initial;

        [ProcessHandler(canInitiate: true)]
        public ValueTask<ProcessTransitionResult<AttributedState>> HandleAsync(
            AttributedState state,
            AttributedStartEvent eventMessage,
            ProcessContext context) =>
            ValueTask.FromResult(ProcessTransitionResult<AttributedState>.Complete(state with { Done = true }));
    }

    public sealed record ChargeCardCommand(Guid OrderId, decimal Amount);
    public sealed record OrderConfirmedEvent(Guid OrderId);
    public sealed record SlaExpiredTrigger(Guid OrderId);
    public sealed record RefundCardCommand(Guid OrderId, decimal Amount);

    public sealed record ProcessNotification(string EventName, Guid AggregateId) : INotification;
    public sealed record ProcessCommand(string CommandName, Guid AggregateId) : ICommand<bool>;
    public sealed record DecoupledDomainCommand(string Operation, Guid TargetId);
    public sealed record DecoupledDomainEvent(string Topic, Guid TargetId);
    public sealed record CustomRoutedPayload(string CustomAction, Guid TargetId);

    public sealed record SampleDomainEvent(string EventName, Guid AggregateId) : IDomainEvent
    {
        public EventId Id { get; init; } = EventId.New();
        public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;
    }

    public sealed class InMemoryEventPublisher : IEventPublisher
    {
        public List<IEvent> PublishedEvents { get; } = [];

        public ValueTask PublishAsync<TEvent>(TEvent @event, CancellationToken cancellationToken = default)
            where TEvent : IEvent
        {
            ArgumentNullException.ThrowIfNull(@event);
            PublishedEvents.Add(@event);
            return ValueTask.CompletedTask;
        }
    }

    public sealed class InMemoryMediator : IMediator
    {
        public List<INotification> PublishedNotifications { get; } = [];
        public List<object> SentCommands { get; } = [];

        public ValueTask<TResponse> Send<TResponse>(ICommand<TResponse> command, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(command);
            SentCommands.Add(command);
            return typeof(TResponse) == typeof(bool)
                ? ValueTask.FromResult((TResponse)(object)true)
                : ValueTask.FromResult(default(TResponse)!);
        }

        public ValueTask<TResponse> Send<TResponse>(IQuery<TResponse> query, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(default(TResponse)!);

        public ValueTask<TResponse> SendCommand<TCommand, TResponse>(TCommand command, CancellationToken cancellationToken = default)
            where TCommand : ICommand<TResponse> => Send(command, cancellationToken);

        public ValueTask<TResponse> SendQuery<TQuery, TResponse>(TQuery query, CancellationToken cancellationToken = default)
            where TQuery : IQuery<TResponse> => ValueTask.FromResult(default(TResponse)!);

        public ValueTask Publish(INotification notification, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(notification);
            PublishedNotifications.Add(notification);
            return ValueTask.CompletedTask;
        }

        public ValueTask Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
            where TNotification : INotification
        {
            ArgumentNullException.ThrowIfNull(notification);
            PublishedNotifications.Add(notification);
            return ValueTask.CompletedTask;
        }

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();
    }

    public sealed class InMemoryOutbox : IOutbox
    {
        public List<(object Payload, OutboxMessageMetadata Metadata, DateTimeOffset? DeliverAt)> StoredMessages { get; } = [];

        public ValueTask StoreAsync<TMessage>(TMessage message, IOutboxTransactionContext transaction, CancellationToken cancellationToken = default)
            where TMessage : notnull =>
            StoreAsync(message, transaction, new OutboxMessageMetadata(string.Empty, string.Empty, typeof(TMessage).Name), null, cancellationToken);

        public ValueTask StoreAsync<TMessage>(ReadOnlyMemory<TMessage> messages, IOutboxTransactionContext transaction, CancellationToken cancellationToken = default)
            where TMessage : notnull
        {
            for (var i = 0; i < messages.Length; i++)
            {
                StoredMessages.Add((messages.Span[i]!, new OutboxMessageMetadata(string.Empty, string.Empty, typeof(TMessage).Name), null));
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask StoreAsync<TMessage>(
            TMessage message,
            IOutboxTransactionContext transaction,
            OutboxMessageMetadata metadata,
            DateTimeOffset? deliverAt = null,
            CancellationToken cancellationToken = default)
            where TMessage : notnull
        {
            ArgumentNullException.ThrowIfNull(message);
            ArgumentNullException.ThrowIfNull(transaction);
            StoredMessages.Add((message, metadata, deliverAt));
            return ValueTask.CompletedTask;
        }

        public OutboxMessageBuilder<TMessage> Publish<TMessage>(TMessage message) where TMessage : notnull =>
            throw new NotImplementedException();
    }

    public sealed class DummyOutboxTransaction : IOutboxTransactionContext
    {
        public object Connection { get; } = new();
        public object Transaction { get; } = new();
    }
}
