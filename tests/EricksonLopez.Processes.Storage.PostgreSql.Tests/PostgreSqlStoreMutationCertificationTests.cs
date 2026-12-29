// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.SystemTextJson;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace EricksonLopez.Processes.Storage.PostgreSql.Tests;

[Trait("Category", "Integration")]
public sealed class PostgreSqlStoreMutationCertificationTests : IClassFixture<PostgreSqlFixture>
{
    private readonly PostgreSqlFixture _fixture;
    private readonly SystemTextJsonProcessStateSerializer<SampleOrderState> _serializer;

    public PostgreSqlStoreMutationCertificationTests(PostgreSqlFixture fixture)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        _fixture = fixture;
        _serializer = new SystemTextJsonProcessStateSerializer<SampleOrderState>(
            PostgreSqlTestJsonContext.Default.SampleOrderState);
    }

    private sealed class ReEntrantDeserializeSerializer(
        IProcessStateSerializer<SampleOrderState> inner,
        Func<Task> onDeserializeCallback) : IProcessStateSerializer<SampleOrderState>
    {
        public byte[] Serialize(SampleOrderState state) => inner.Serialize(state);

        public SampleOrderState Deserialize(ReadOnlySpan<byte> payload)
        {
            onDeserializeCallback().GetAwaiter().GetResult();
            return inner.Deserialize(payload);
        }
    }

    [Fact]
    public async Task Constructor_DiExtensions_IdentifierLimits_Scopes_Transactions_And_Tracing_KillAllMutants()
    {
        // 1. Constructor & DI guards
        ((Action)(() => _ = new PostgreSqlProcessStore<SampleOrderState>("   ", _serializer))).Should().Throw<ArgumentException>();
        ((Action)(() => _ = new PostgreSqlProcessStore<SampleOrderState>(_fixture.ConnectionString, null!))).Should().Throw<ArgumentNullException>();
        ((Action)(() => _ = new PostgreSqlProcessStore<SampleOrderState>(_fixture.ConnectionString, _serializer, null!))).Should().Throw<ArgumentNullException>();
        ((Action)(() => _ = new PostgreSqlProcessStore<SampleOrderState>(_fixture.ConnectionString, _serializer, "bad;drop"))).Should().Throw<ArgumentException>();

        var qualifiedStore = new PostgreSqlProcessStore<SampleOrderState>(_fixture.ConnectionString, _serializer, "public.process_instances");
        qualifiedStore.QuotedTableName.Should().Be("\"public\".\"process_instances\"");

        IServiceCollection? nullServices = null;
        ((Action)(() => nullServices!.AddPostgreSqlProcessStore<SampleOrderState>(_fixture.ConnectionString))).Should().Throw<ArgumentNullException>();
        var services = new ServiceCollection();
        ((Action)(() => services.AddPostgreSqlProcessStore<SampleOrderState>("   "))).Should().Throw<ArgumentException>();
        services.AddSingleton<IProcessStateSerializer<SampleOrderState>>(_serializer);
        services.AddPostgreSqlProcessStore<SampleOrderState>(_fixture.ConnectionString);
        using var sp = services.BuildServiceProvider();
        sp.GetRequiredService<IProcessStore<SampleOrderState>>().Should().BeOfType<PostgreSqlProcessStore<SampleOrderState>>();

        var store = new PostgreSqlProcessStore<SampleOrderState>(_fixture.ConnectionString, _serializer);

        // 2. Pre-canceled OpenAsync failure exercises catch { DisposeAsync; throw; }
        using var canceledCts = new CancellationTokenSource();
        await canceledCts.CancelAsync();
        await ((Func<Task>)(async () => await store.BeginConnectionScopeAsync(canceledCts.Token))).Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(async () => await store.GetByIdAsync(ProcessId.NewId(), canceledCts.Token))).Should().ThrowAsync<OperationCanceledException>();

        // 3. Identifier validation boundaries (Guid.Empty, 128 OK vs 129 rejected, null instance)
        await ((Func<Task>)(async () => await store.SaveAsync(null!))).Should().ThrowAsync<ArgumentNullException>();

        var now = DateTimeOffset.UtcNow;
        var emptyIdInst = new ProcessInstance<SampleOrderState>(
            default,
            ProcessType.From("t.pg"),
            ProcessVersion.Initial,
            ProcessStatus.Initialized,
            Revision.Initial,
            CorrelationId.From("c-empty"),
            now,
            now,
            null,
            new SampleOrderState("C", 1m, false));
        await ((Func<Task>)(async () => await store.SaveAsync(emptyIdInst))).Should().ThrowAsync<ArgumentException>().WithMessage("*Id cannot be empty*");

        var len128Type = ProcessType.From(new string('p', 128));
        var len128Corr = ("pg128-" + Guid.NewGuid().ToString("N")).PadRight(128, 'x');
        var exact128Inst = ProcessInstance<SampleOrderState>.Create(
            ProcessId.NewId(), len128Type, ProcessVersion.Initial, CorrelationId.From(len128Corr), new SampleOrderState("C128", 10m, false), now);
        (await store.SaveAsync(exact128Inst)).Should().Be(ProcessSaveResult.Success);
        (await store.GetByCorrelationIdAsync(CorrelationId.From(len128Corr)))!.Id.Should().Be(exact128Inst.Id);

        var over129TypeInst = ProcessInstance<SampleOrderState>.Create(
            ProcessId.NewId(), ProcessType.From(new string('p', 129)), ProcessVersion.Initial, CorrelationId.From("c-ok-" + Guid.NewGuid()), new SampleOrderState("C", 1m, false), now);
        var over129CorrInst = ProcessInstance<SampleOrderState>.Create(
            ProcessId.NewId(), ProcessType.From("p.ok"), ProcessVersion.Initial, CorrelationId.From(new string('c', 129)), new SampleOrderState("C", 1m, false), now);
        await ((Func<Task>)(async () => await store.SaveAsync(over129TypeInst))).Should().ThrowAsync<ArgumentException>().WithMessage("*128*");
        await ((Func<Task>)(async () => await store.SaveAsync(over129CorrInst))).Should().ThrowAsync<ArgumentException>().WithMessage("*128*");
        await ((Func<Task>)(async () => await store.GetByCorrelationIdAsync(CorrelationId.From(new string('c', 129))))).Should().ThrowAsync<ArgumentException>().WithMessage("*128*");
        await ((Func<Task>)(async () => await store.GetByCorrelationIdAsync(default))).Should().ThrowAsync<ArgumentException>();

        var sharedDupCorr = CorrelationId.From("pg-dup-corr-" + Guid.NewGuid().ToString("N"));
        var dupInst1 = ProcessInstance<SampleOrderState>.Create(ProcessId.NewId(), ProcessType.From("pg.dup1"), ProcessVersion.Initial, sharedDupCorr, new SampleOrderState("D1", 1m, false), now);
        var dupInst2 = ProcessInstance<SampleOrderState>.Create(ProcessId.NewId(), ProcessType.From("pg.dup2"), ProcessVersion.Initial, sharedDupCorr, new SampleOrderState("D2", 2m, false), now);
        (await store.SaveAsync(dupInst1)).Should().Be(ProcessSaveResult.Success);
        (await store.SaveAsync(dupInst2)).Should().Be(ProcessSaveResult.ConcurrencyConflict);

        // 4. BeginConnectionScopeAsync reuse + nested no-op + parallel Task.WhenAll exclusive fallback + OTel spans
        var recordedSpans = new ConcurrentBag<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "EricksonLopez.Processes" && s.Version == "3.0.0",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a => recordedSpans.Add(a)
        };
        ActivitySource.AddActivityListener(listener);

        var openBefore = store.ConnectionOpenCount;
        var scopedId = ProcessId.NewId();
        await using (var outerScope = await store.BeginConnectionScopeAsync())
        {
            store.ConnectionOpenCount.Should().Be(openBefore + 1);
            await using (var nestedScope = await store.BeginConnectionScopeAsync())
            {
                nestedScope.Should().NotBeNull();
                store.ConnectionOpenCount.Should().Be(openBefore + 1);
            }

            var scopedInst = ProcessInstance<SampleOrderState>.Create(
                scopedId, ProcessType.From("pg.scoped"), ProcessVersion.Initial, CorrelationId.From("corr-pgsc-" + Guid.NewGuid()), new SampleOrderState("SC", 50m, false), now);
            (await store.SaveAsync(scopedInst)).Should().Be(ProcessSaveResult.Success);
            var withComp = scopedInst.Advance(
                new SampleOrderState("SC2", 60m, true),
                ProcessStatus.Running,
                now.AddSeconds(1),
                newCompensations: [CompensationStep.Create("PgStep1", "p1", now)]);
            (await store.SaveAsync(withComp)).Should().Be(ProcessSaveResult.Success);

            var r1 = store.GetByIdAsync(scopedId).AsTask();
            var r2 = store.GetByIdAsync(scopedId).AsTask();
            var r3 = store.ExistsAsync(scopedId).AsTask();
            await Task.WhenAll(r1, r2, r3);
            (await r1)!.RecordedCompensations.Should().ContainSingle().Which.StepName.Should().Be("PgStep1");
            (await r2).Should().NotBeNull();
            (await r3).Should().BeTrue();
        }

        var countAfterScope = store.ConnectionOpenCount;
        (await store.ExistsAsync(scopedId)).Should().BeTrue();
        store.ConnectionOpenCount.Should().Be(countAfterScope + 1);

        recordedSpans.Should().Contain(a =>
            a.OperationName == "db.save" &&
            Equals(a.GetTagItem("db.system"), "postgresql") &&
            Equals(a.GetTagItem("process.id"), scopedId.Value.ToString()) &&
            Equals(a.GetTagItem("process.revision"), 1L));
        recordedSpans.Should().Contain(a =>
            a.OperationName == "db.get_by_id" &&
            Equals(a.GetTagItem("db.system"), "postgresql") &&
            Equals(a.GetTagItem("process.id"), scopedId.Value.ToString()));

        // 5. BeginTransactionScope guards, nested scope restoration, concurrent active-tx rejection, & rollback atomicity
        await using var openConn = new NpgsqlConnection(_fixture.ConnectionString);
        await openConn.OpenAsync();
        await using var tx = await openConn.BeginTransactionAsync();

        ((Action)(() => store.BeginTransactionScope(null!, tx))).Should().Throw<ArgumentNullException>().WithParameterName("connection");
        ((Action)(() => store.BeginTransactionScope(openConn, null!))).Should().Throw<ArgumentNullException>().WithParameterName("transaction");

        await using var closedConn2 = new NpgsqlConnection(_fixture.ConnectionString);
        ((Action)(() => store.BeginTransactionScope(closedConn2, tx))).Should().Throw<ArgumentException>().WithMessage("*must be open*");

        PostgreSqlProcessStore<SampleOrderState>? reEntrantStore = null;
        var probeSerializer = new ReEntrantDeserializeSerializer(_serializer, async () =>
        {
            await reEntrantStore!.ExistsAsync(ProcessId.NewId());
        });
        reEntrantStore = new PostgreSqlProcessStore<SampleOrderState>(_fixture.ConnectionString, probeSerializer);

        var txPid = ProcessId.NewId();
        await using (await store.BeginConnectionScopeAsync())
        {
            var outerCount = store.ConnectionOpenCount;
            using (store.BeginTransactionScope(openConn, tx))
            {
                var txInst = ProcessInstance<SampleOrderState>.Create(
                    txPid, ProcessType.From("pg.tx"), ProcessVersion.Initial, CorrelationId.From("corr-pgtx-" + Guid.NewGuid()), new SampleOrderState("TX", 77m, false), now);
                (await store.SaveAsync(txInst)).Should().Be(ProcessSaveResult.Success);

                using (reEntrantStore.BeginTransactionScope(openConn, tx))
                {
                    await ((Func<Task>)(async () => await reEntrantStore.GetByIdAsync(txPid)))
                        .Should().ThrowAsync<InvalidOperationException>().WithMessage("*Concurrent operations are not supported*");
                }

                await tx.RollbackAsync();
            }

            (await store.ExistsAsync(txPid)).Should().BeFalse();
            store.ConnectionOpenCount.Should().Be(outerCount);
        }
    }
}
