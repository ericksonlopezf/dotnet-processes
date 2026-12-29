// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Processes;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.DependencyInjection;
using EricksonLopez.Processes.SystemTextJson;
using EricksonLopez.Processes.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EricksonLopez.Processes.TrimTests;

// JsonSerializerContext must be a top-level partial class at namespace scope — not nested.
[JsonSerializable(typeof(TrimTestOrderState))]
[JsonSerializable(typeof(ProcessId))]
[JsonSerializable(typeof(CorrelationId))]
[JsonSerializable(typeof(ProcessVersion))]
[JsonSerializable(typeof(Revision))]
internal sealed partial class TrimTestJsonContext : JsonSerializerContext { }

internal sealed record TrimTestOrderState(string OrderId, decimal Amount, bool IsComplete) : IProcessState;

internal sealed record TrimTestOrderEvent(Guid OrderId, decimal Amount);

[Trait("Category", "Trim")]
public class TrimVerificationTests
{
    private sealed class TrimTestCorrelation : IProcessCorrelation<TrimTestOrderEvent>
    {
        public ProcessId ExtractProcessId(TrimTestOrderEvent @event) => ProcessId.From(@event.OrderId);
        public CorrelationId ExtractCorrelationId(TrimTestOrderEvent @event) => CorrelationId.From(@event.OrderId.ToString());
    }

    private sealed class TrimTestHandler : IProcessHandler<TrimTestOrderState, TrimTestOrderEvent>
    {
        public ProcessType Type => ProcessType.From("trim.test.order");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<TrimTestOrderState>> HandleAsync(
            TrimTestOrderState state, TrimTestOrderEvent @event, ProcessContext context)
        {
            var updated = state with { Amount = @event.Amount, IsComplete = true };
            return ValueTask.FromResult(
                ProcessTransitionResult<TrimTestOrderState>.Advance(updated, ProcessStatus.Completed));
        }
    }

    [Fact]
    public void Identifiers_AreFullyTrimSafe()
    {
        var id = ProcessId.NewId();
        var type = ProcessType.From("trim.safe.process");
        var version = ProcessVersion.Initial;
        var revision = Revision.Initial;
        var corr = CorrelationId.NewId();
        var cause = CausationId.NewId();
        var msg = MessageId.NewId();

        id.Value.Should().NotBe(Guid.Empty);
        type.Value.Should().Be("trim.safe.process");
        version.Value.Should().Be(1);
        revision.Value.Should().Be(1);
        corr.Value.Should().NotBeNullOrEmpty();
        cause.Value.Should().NotBeNullOrEmpty();
        msg.Value.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void Identifiers_SpanParsableAndFormattable_AreTrimSafe()
    {
        var id = ProcessId.NewId();
        Span<char> buffer = stackalloc char[36];
        var formatted = id.TryFormat(buffer, out var written, default, null);
        formatted.Should().BeTrue();
        written.Should().Be(36);

        var reparsed = ProcessId.Parse(buffer, null);
        reparsed.Should().Be(id);
    }

    [Fact]
    public void ProcessInstance_LifecycleTransitions_AreTrimSafe()
    {
        var id = ProcessId.NewId();
        var state = new TrimTestOrderState(id.ToString(), 99.99m, false);

        var instance = ProcessInstance<TrimTestOrderState>.Create(
            id,
            ProcessType.From("trim.test"),
            ProcessVersion.Initial,
            CorrelationId.NewId(),
            state,
            DateTimeOffset.UtcNow);

        instance.Should().NotBeNull();
        instance.Status.Should().Be(ProcessStatus.Initialized);
        instance.Revision.Should().Be(Revision.Initial);

        var advanced = instance.Advance(
            state with { IsComplete = true },
            ProcessStatus.Completed,
            DateTimeOffset.UtcNow);

        advanced.Status.Should().Be(ProcessStatus.Completed);
        advanced.Revision.Value.Should().Be(2);
    }

    [Fact]
    public async Task ProcessCoordinator_FullPipeline_IsTrimSafe()
    {
        var store = new InMemoryProcessStore<TrimTestOrderState>();
        var coordinator = new ProcessCoordinator<TrimTestOrderState>(store);
        var handler = new TrimTestHandler();
        var correlation = new TrimTestCorrelation();

        var orderId = Guid.NewGuid();
        var @event = new TrimTestOrderEvent(orderId, 199.99m);

        var result = await coordinator.ExecuteAsync(
            handler,
            correlation,
            @event,
            initialStateFactory: e => new TrimTestOrderState(e.OrderId.ToString(), e.Amount, false),
            canInitiate: true);

        result.Should().NotBeNull();
        result.Instance.Status.Should().Be(ProcessStatus.Completed);
        result.Instance.State.IsComplete.Should().BeTrue();
    }

    [Fact]
    public void SystemTextJsonSerializer_SerializeDeserialize_IsTrimSafe()
    {
        var serializer = new SystemTextJsonProcessStateSerializer<TrimTestOrderState>(
            TrimTestJsonContext.Default.TrimTestOrderState);

        var state = new TrimTestOrderState("order-123", 299.99m, true);
        var bytes = serializer.Serialize(state);
        bytes.Should().NotBeNullOrEmpty();

        var deserialized = serializer.Deserialize(bytes);
        deserialized.OrderId.Should().Be("order-123");
        deserialized.Amount.Should().Be(299.99m);
        deserialized.IsComplete.Should().BeTrue();
    }

    [Fact]
    public void DependencyInjection_Extensions_AreTrimSafe()
    {
        var services = new ServiceCollection();
        var store = new InMemoryProcessStore<TrimTestOrderState>();

        services.AddSingleton<IProcessStore<TrimTestOrderState>>(store);
        services.AddProcessCoordinator<TrimTestOrderState>(options =>
        {
            options.MaxConcurrencyRetries = 3;
            options.InitialBackoffDelay = TimeSpan.FromMilliseconds(10);
        });

        var provider = services.BuildServiceProvider();
        var coordinator = provider.GetRequiredService<ProcessCoordinator<TrimTestOrderState>>();
        coordinator.Should().NotBeNull();
    }

    [Fact]
    public void StateMigrationPipeline_IsTrimSafe()
    {
        var pipeline = ProcessStateMigrationPipeline
            .Create<TrimTestOrderState>(ProcessVersion.Initial)
            .AddStep(
                ProcessVersion.From(2),
                old => old with { OrderId = old.OrderId + "_migrated" })
            .Build<TrimTestOrderState>();

        var original = new TrimTestOrderState("order-trim-1", 50m, false);
        var migrated = pipeline.Migrate(original);

        migrated.OrderId.Should().EndWith("_migrated");
        migrated.Amount.Should().Be(50m);
    }

    [Fact]
    public void Identifiers_Utf8SpanParsable_AreTrimSafe()
    {
        var guidBytes = System.Text.Encoding.UTF8.GetBytes(Guid.NewGuid().ToString("D"));
        ProcessId.TryParse(guidBytes, null, out var pid).Should().BeTrue();
        ProcessId.Parse(guidBytes).Should().Be(pid);

        ProcessVersion.TryParse("3"u8, null, out var ver).Should().BeTrue();
        ver.Value.Should().Be(3);

        Revision.TryParse("42"u8, null, out var rev).Should().BeTrue();
        rev.Value.Should().Be(42);

        ProcessType.TryParse("trim.utf8.type"u8, null, out var ptype).Should().BeTrue();
        ptype.Value.Should().Be("trim.utf8.type");

        CorrelationId.TryParse("corr-utf8-1"u8, null, out var corr).Should().BeTrue();
        corr.Value.Should().Be("corr-utf8-1");

        CausationId.TryParse("cause-utf8-1"u8, null, out var cause).Should().BeTrue();
        cause.Value.Should().Be("cause-utf8-1");

        MessageId.TryParse("msg-utf8-1"u8, null, out var msg).Should().BeTrue();
        msg.Value.Should().Be("msg-utf8-1");
    }

    [Fact]
    public void OracleStorageProvider_ExplicitlyOptsOutOfTrimmingAndAotMetadata()
    {
        var oracleCsprojPath = System.IO.Path.GetFullPath(
            System.IO.Path.Combine(AppContext.BaseDirectory, "../../../../../src/EricksonLopez.Processes.Storage.Oracle/EricksonLopez.Processes.Storage.Oracle.csproj"));
        System.IO.File.Exists(oracleCsprojPath).Should().BeTrue();

        var xml = System.IO.File.ReadAllText(oracleCsprojPath);
        xml.Should().Contain("<IsTrimmable>false</IsTrimmable>");
        xml.Should().Contain("<IsAotCompatible>false</IsAotCompatible>");
    }
}

