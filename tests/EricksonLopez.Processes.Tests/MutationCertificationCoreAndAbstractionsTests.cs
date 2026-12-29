// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.SystemTextJson;
using EricksonLopez.Processes.Testing;
using Xunit;

namespace EricksonLopez.Processes.Tests;

public sealed record MutTestState(int Step, string Note) : IProcessState;
public sealed record MutTestV2State(int Step, string Note, int SchemaVer) : IProcessState;
public sealed record MutTypedCompPayload(string TxId, decimal Amount);
public sealed record MutStepCreateOnlyPayload(string Key);
public sealed record MutUnregisteredPayload(string Data);
public sealed record MutEvent(ProcessId Id, CorrelationId Corr, bool ShouldFailSave = false);

[JsonSerializable(typeof(MutTestState))]
[JsonSerializable(typeof(MutTypedCompPayload))]
internal sealed partial class MutCertJsonContext : JsonSerializerContext
{
}

[JsonSerializable(typeof(MutStepCreateOnlyPayload))]
internal sealed partial class MutStepCreateOnlyJsonContext : JsonSerializerContext
{
}

public sealed class MutationCertificationCoreAndAbstractionsTests
{
    private sealed class PlainObjectPart(string label)
    {
        public override string ToString() => label;
    }

    private sealed class CustomFormattablePart(int code) : IFormattable
    {
        public string ToString(string? format, IFormatProvider? formatProvider) =>
            $"FMT-{code.ToString(formatProvider)}";
    }

    private sealed class SameVersionBadMigrator : IProcessStateMigrator<MutTestState, MutTestV2State>
    {
        public ProcessVersion FromVersion => ProcessVersion.From(2);
        public ProcessVersion ToVersion => ProcessVersion.From(2);
        public MutTestV2State Migrate(MutTestState state) => new(state.Step, state.Note, 2);
    }

    private sealed class RegressionBadMigrator : IProcessStateMigrator<MutTestState, MutTestV2State>
    {
        public ProcessVersion FromVersion => ProcessVersion.From(2);
        public ProcessVersion ToVersion => ProcessVersion.From(1);
        public MutTestV2State Migrate(MutTestState state) => new(state.Step, state.Note, 1);
    }

    private sealed class MutTestCorrelation : IProcessCorrelation<MutEvent>
    {
        public ProcessId ExtractProcessId(MutEvent message) => message.Id;
        public CorrelationId ExtractCorrelationId(MutEvent message) => message.Corr;
    }

    private sealed class MutTestHandler : IProcessHandler<MutTestState, MutEvent>
    {
        public ProcessType Type => ProcessType.From("mut.proc");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<MutTestState>> HandleAsync(
            MutTestState currentState,
            MutEvent eventMessage,
            ProcessContext context)
        {
            var next = currentState with { Step = currentState.Step + 1 };
            return ValueTask.FromResult(ProcessTransitionResult<MutTestState>.Advance(
                next,
                ProcessStatus.Running,
                effects: [new ProcessEffect.Command("mut-cmd")]));
        }
    }

    private sealed class NonCancelingScopeStore(IProcessStore<MutTestState> inner) : IProcessStore<MutTestState>
    {
        public ValueTask<IAsyncDisposable?> BeginConnectionScopeAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IAsyncDisposable?>(null);

        public ValueTask<ProcessInstance<MutTestState>?> GetByIdAsync(ProcessId id, CancellationToken cancellationToken = default) =>
            inner.GetByIdAsync(id, cancellationToken);

        public ValueTask<ProcessSaveResult> SaveAsync(ProcessInstance<MutTestState> instance, CancellationToken cancellationToken = default) =>
            inner.SaveAsync(instance, cancellationToken);

        public ValueTask<bool> ExistsAsync(ProcessId id, CancellationToken cancellationToken = default) =>
            inner.ExistsAsync(id, cancellationToken);

        public ValueTask<ProcessInstance<MutTestState>?> GetByCorrelationIdAsync(CorrelationId correlationId, CancellationToken cancellationToken = default) =>
            inner.GetByCorrelationIdAsync(correlationId, cancellationToken);
    }

    private sealed class MutTestSaga(bool failOnStep2 = false) : ISaga<MutTestState>, ICompensationHandler<MutTestState>
    {
        public ProcessType Type => ProcessType.From("mut.saga");
        public ProcessVersion Version => ProcessVersion.Initial;

        public ValueTask<ProcessTransitionResult<MutTestState>> CompensateAsync(
            MutTestState currentState,
            CompensationAction action,
            ProcessContext context)
        {
            if (failOnStep2 && action.StepName == "Step2")
            {
                return ValueTask.FromResult(ProcessTransitionResult<MutTestState>.Fail(
                    currentState,
                    "Step2 compensation Password=\"TopSecret123\" failed"));
            }

            var next = currentState with { Note = $"Comp:{action.StepName}" };
            return ValueTask.FromResult(ProcessTransitionResult<MutTestState>.Compensate(
                next,
                [new CompensationAction($"Undo:{action.StepName}", action.Payload)]));
        }
    }

    [Fact]
    public void SystemTextJson_ConvertersAndProcessJsonSerializerOptions_KillAllMutants()
    {
        var opts = ProcessJsonSerializerOptions.Create();
        opts.MaxDepth.Should().Be(64);
        opts.Converters.Should().HaveCount(7);

        // Configure idempotency and explicit MaxDepth preservation
        var customDepthOpts = new JsonSerializerOptions { MaxDepth = 24 };
        ProcessJsonSerializerOptions.Configure(customDepthOpts);
        ProcessJsonSerializerOptions.Configure(customDepthOpts);
        customDepthOpts.MaxDepth.Should().Be(24);
        customDepthOpts.Converters.Should().HaveCount(7);

        var defaultDepthOpts = new JsonSerializerOptions();
        ProcessJsonSerializerOptions.Configure(defaultDepthOpts);
        defaultDepthOpts.MaxDepth.Should().Be(64);

        // Empty/whitespace strings throw JsonException with exact expected message across all 4 string converters (AOT-safe direct Utf8JsonReader calls)
        static T ReadWithConverter<T>(JsonConverter<T> converter, string json, JsonSerializerOptions o)
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json));
            reader.Read();
            return converter.Read(ref reader, typeof(T), o)!;
        }

        Action badCausation = () => ReadWithConverter(new CausationIdJsonConverter(), "\"   \"", opts);
        Action badCorrelation = () => ReadWithConverter(new CorrelationIdJsonConverter(), "\"   \"", opts);
        Action badMessage = () => ReadWithConverter(new MessageIdJsonConverter(), "\"   \"", opts);
        Action badProcessType = () => ReadWithConverter(new ProcessTypeJsonConverter(), "\"   \"", opts);

        badCausation.Should().Throw<JsonException>().WithMessage("Expected non-empty string value for CausationId.");
        badCorrelation.Should().Throw<JsonException>().WithMessage("Expected non-empty string value for CorrelationId.");
        badMessage.Should().Throw<JsonException>().WithMessage("Expected non-empty string value for MessageId.");
        badProcessType.Should().Throw<JsonException>().WithMessage("Expected non-empty string value for ProcessType.");

        // Create(typeInfoResolver) registers CompensationStepJsonSerializer options
        var resolvedOpts = ProcessJsonSerializerOptions.Create(MutCertJsonContext.Default);
        resolvedOpts.TypeInfoResolver.Should().BeSameAs(MutCertJsonContext.Default);
        CompensationStepJsonSerializer.TryResolveTypeInfo(typeof(MutTypedCompPayload), out var resolvedInfo).Should().BeTrue();
        resolvedInfo.Should().NotBeNull();
    }

    [Fact]
    public async Task TestingStores_CancellationGuardsAndDeterministicGetByCorrelationIdOrdering_KillAllMutants()
    {
        var inMemory = new InMemoryProcessStore<MutTestState>();
        var faultStore = new FaultInjectingProcessStore<MutTestState>(inMemory);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var pid = ProcessId.NewId();
        var cid = CorrelationId.From("corr-cancel");
        var sampleInst = ProcessInstance<MutTestState>.Create(
            pid,
            ProcessType.From("t.cancel"),
            ProcessVersion.Initial,
            cid,
            new MutTestState(1, "init"),
            DateTimeOffset.UtcNow);

        await ((Func<Task>)(async () => await inMemory.GetByIdAsync(pid, cts.Token))).Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(async () => await inMemory.SaveAsync(sampleInst, cts.Token))).Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(async () => await inMemory.ExistsAsync(pid, cts.Token))).Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(async () => await inMemory.GetByCorrelationIdAsync(cid, cts.Token))).Should().ThrowAsync<OperationCanceledException>();

        await ((Func<Task>)(async () => await faultStore.BeginConnectionScopeAsync(cts.Token))).Should().ThrowAsync<OperationCanceledException>();

        // Configure Forced* / ExceptionToThrow* on FaultInjectingProcessStore so ThrowIfCancellationRequested() MUST fire before Forced* returns!
        faultStore.ExceptionToThrowOnGet = new InvalidOperationException("must-not-reach-when-canceled");
        faultStore.ForcedSaveResult = ProcessSaveResult.Success;
        faultStore.ForcedExistsResult = true;
        faultStore.ForcedGetByCorrelationIdResult = sampleInst;

        await ((Func<Task>)(async () => await faultStore.GetByIdAsync(pid, cts.Token))).Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(async () => await faultStore.SaveAsync(sampleInst, cts.Token))).Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(async () => await faultStore.ExistsAsync(pid, cts.Token))).Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(async () => await faultStore.GetByCorrelationIdAsync(cid, cts.Token))).Should().ThrowAsync<OperationCanceledException>();

        // Tie-breaking in InMemoryProcessStore.GetByCorrelationIdAsync across 25 random pairs so both ConcurrentDictionary bucket orders are guaranteed
        var tOlder = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var tNewer = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero);
        for (var idx = 0; idx < 25; idx++)
        {
            var storeBucket = new InMemoryProcessStore<MutTestState>();
            var corrPair = CorrelationId.From($"corr-bucket-{idx}");
            var g1 = ProcessId.NewId();
            var g2 = ProcessId.NewId();
            var lowId = g1.CompareTo(g2) < 0 ? g1 : g2;
            var highId = g1.CompareTo(g2) < 0 ? g2 : g1;

            // Older timestamp has HIGHER ProcessId, newer timestamp has LOWER ProcessId -> newer timestamp MUST win over higher ProcessId!
            var olderButHigherId = ProcessInstance<MutTestState>.Create(highId, ProcessType.From("p"), ProcessVersion.Initial, corrPair, new MutTestState(0, "old"), tOlder);
            var newerButLowerId = ProcessInstance<MutTestState>.Create(lowId, ProcessType.From("p"), ProcessVersion.Initial, corrPair, new MutTestState(1, "new"), tNewer);
            await storeBucket.SaveAsync(olderButHigherId);
            await storeBucket.SaveAsync(newerButLowerId);
            (await storeBucket.GetByCorrelationIdAsync(corrPair))!.Id.Should().Be(lowId);

            // Equal timestamps -> HIGHER ProcessId MUST win!
            var storeTie = new InMemoryProcessStore<MutTestState>();
            var tieA = ProcessInstance<MutTestState>.Create(lowId, ProcessType.From("p"), ProcessVersion.Initial, corrPair, new MutTestState(1, "low"), tNewer);
            var tieB = ProcessInstance<MutTestState>.Create(highId, ProcessType.From("p"), ProcessVersion.Initial, corrPair, new MutTestState(2, "high"), tNewer);
            await storeTie.SaveAsync(tieA);
            await storeTie.SaveAsync(tieB);
            (await storeTie.GetByCorrelationIdAsync(corrPair))!.Id.Should().Be(highId);
        }
    }

    [Fact]
    public void Utf8SpanParsable_AcrossAllSevenIdentifiers_KillsAllWhitespacePoolAndBoundaryMutants()
    {
        var nbspUtf8 = new byte[] { 0xC2, 0xA0 }; // Valid UTF-8 non-breaking space (non-ASCII whitespace)
        var invalidUtf8 = new byte[] { 0xFF, 0xFE };
        ReadOnlySpan<byte> singleSpace = " "u8;
        ReadOnlySpan<byte> singleTab = "\t"u8;
        ReadOnlySpan<byte> singleCr = "\r"u8;
        ReadOnlySpan<byte> singleLf = "\n"u8;

        // CausationId, CorrelationId, MessageId
        CausationId.Parse("cause-utf8"u8).Value.Should().Be("cause-utf8");
        CorrelationId.Parse("corr-utf8"u8).Value.Should().Be("corr-utf8");
        MessageId.Parse("msg-utf8"u8).Value.Should().Be("msg-utf8");

        foreach (var ws in new[] { Array.Empty<byte>(), singleSpace.ToArray(), singleTab.ToArray(), singleCr.ToArray(), singleLf.ToArray(), nbspUtf8, invalidUtf8 })
        {
            CausationId.TryParse(ws, null, out _).Should().BeFalse();
            CorrelationId.TryParse(ws, null, out _).Should().BeFalse();
            MessageId.TryParse(ws, null, out _).Should().BeFalse();
            ProcessType.TryParse(ws, null, out _).Should().BeFalse();

            Action p1 = () => CausationId.Parse(ws, null);
            Action p2 = () => CorrelationId.Parse(ws, null);
            Action p3 = () => MessageId.Parse(ws, null);
            Action p4 = () => ProcessType.Parse(ws, null);

            p1.Should().Throw<ArgumentException>().WithMessage("*UTF-8*");
            p2.Should().Throw<ArgumentException>().WithMessage("*UTF-8*");
            p3.Should().Throw<ArgumentException>().WithMessage("*UTF-8*");
            p4.Should().Throw<ArgumentException>().WithMessage("*UTF-8*");
        }

        // ProcessType UTF-8 pool hit (<= 128 bytes) and unpooled path (> 128 bytes + NBSP > 128 bytes)
        var exact128 = Encoding.UTF8.GetBytes(new string('p', 128));
        var over128 = Encoding.UTF8.GetBytes(new string('q', 129));
        var over128Nbsp = Enumerable.Repeat(nbspUtf8, 70).SelectMany(b => b).ToArray();

        var pt1 = ProcessType.Parse(exact128, null);
        var pt2 = ProcessType.Parse(exact128, null);
        ReferenceEquals(pt1.Value, pt2.Value).Should().BeTrue();

        // Exercise FNV-1a distribution across multiple distinct keys so hash &= / |= / /= mutations collide or fail
        for (var k = 0; k < 40; k++)
        {
            var keyBytes = Encoding.UTF8.GetBytes($"tenant.order.workflow.v{k}");
            ProcessType.Parse(keyBytes, null).Value.Should().Be($"tenant.order.workflow.v{k}");
        }

        ProcessType.Parse(over128, null).Value.Length.Should().Be(129);
        ProcessType.TryParse(over128Nbsp, null, out _).Should().BeFalse();

        // ProcessVersion & Revision UTF-8 parsing boundaries (1 valid, 0 and -1 invalid, non-numeric invalid)
        ProcessVersion.Parse("1"u8, CultureInfo.InvariantCulture).Value.Should().Be(1);
        ProcessVersion.TryParse("1"u8, CultureInfo.InvariantCulture, out var pvOne).Should().BeTrue();
        pvOne.Value.Should().Be(1);
        ProcessVersion.TryParse("0"u8, CultureInfo.InvariantCulture, out _).Should().BeFalse();
        ProcessVersion.TryParse("-5"u8, CultureInfo.InvariantCulture, out _).Should().BeFalse();
        ProcessVersion.TryParse("abc"u8, CultureInfo.InvariantCulture, out _).Should().BeFalse();

        Revision.Parse("1"u8, CultureInfo.InvariantCulture).Value.Should().Be(1L);
        Revision.TryParse("0"u8, CultureInfo.InvariantCulture, out var zeroRev).Should().BeTrue();
        zeroRev.Should().Be(Revision.None);
        Revision.TryParse("-1"u8, CultureInfo.InvariantCulture, out _).Should().BeFalse();
        Revision.TryParse("xyz"u8, CultureInfo.InvariantCulture, out _).Should().BeFalse();

        // Zero-allocation invariant on ASCII UTF-8 whitespace rejection and ProcessType FNV-1a cache hits (kills fast-path bypass mutants!)
        var asciiWsSamples = new[] { " "u8.ToArray(), "\t"u8.ToArray(), "\r"u8.ToArray(), "\n"u8.ToArray() };
        foreach (var sample in asciiWsSamples)
        {
            _ = CausationId.TryParse(sample, null, out _);
            _ = CorrelationId.TryParse(sample, null, out _);
            _ = MessageId.TryParse(sample, null, out _);
            _ = ProcessType.TryParse(sample, null, out _);
        }

        var anyParsedWs = false;
        var allocBeforeWs = GC.GetAllocatedBytesForCurrentThread();
        for (var sIdx = 0; sIdx < asciiWsSamples.Length; sIdx++)
        {
            var sample = asciiWsSamples[sIdx];
            anyParsedWs |= CausationId.TryParse(sample, null, out _);
            anyParsedWs |= CorrelationId.TryParse(sample, null, out _);
            anyParsedWs |= MessageId.TryParse(sample, null, out _);
            anyParsedWs |= ProcessType.TryParse(sample, null, out _);
        }
        var allocAfterWs = GC.GetAllocatedBytesForCurrentThread();
        anyParsedWs.Should().BeFalse();
        (allocAfterWs - allocBeforeWs).Should().Be(0L);

        // Prime two distinct ProcessType keys and verify BOTH remain cached simultaneously with 0 B allocated (kills FNV-1a constant-slot collisions!)
        var cacheKeyA = "fnv.distinct.alpha"u8.ToArray();
        var cacheKeyB = "fnv.distinct.bravo"u8.ToArray();
        _ = ProcessType.Parse(cacheKeyA, null);
        _ = ProcessType.Parse(cacheKeyB, null);
        var allocBeforePool = GC.GetAllocatedBytesForCurrentThread();
        var hitA = ProcessType.Parse(cacheKeyA, null);
        var hitB = ProcessType.Parse(cacheKeyB, null);
        var allocAfterPool = GC.GetAllocatedBytesForCurrentThread();
        hitA.Value.Should().Be("fnv.distinct.alpha");
        hitB.Value.Should().Be("fnv.distinct.bravo");
        (allocAfterPool - allocBeforePool).Should().Be(0L);

        // ProcessId invalid UTF-8 GUID returns false; valid UTF-8 GUID succeeds
        ProcessId.TryParse("not-a-guid"u8, null, out _).Should().BeFalse();
        ProcessId.TryParse(Encoding.UTF8.GetBytes(Guid.Empty.ToString()), null, out var emptyPid).Should().BeTrue();
        emptyPid.Should().Be(ProcessId.Empty);
    }

    [Fact]
    public void CompositeCorrelationKey_And_CompensationStepJsonSerializer_KillAllBoundaryMutants()
    {
        // CompositeCorrelationKey boundaries
        new CompositeCorrelationKey("single-part").Value.Should().Be("single-part");
        var singleFrom = CompositeCorrelationKey.From(new CustomFormattablePart(42), new PlainObjectPart("PLAIN"));
        singleFrom.Value.Should().Be("FMT-42:PLAIN");

        var defaultKey = default(CompositeCorrelationKey);
        defaultKey.ToString(null, CultureInfo.InvariantCulture).Should().BeEmpty();
        Span<char> smallBuf = stackalloc char[2];
        defaultKey.TryFormat(smallBuf, out var writtenDefault, default, null).Should().BeTrue();
        writtenDefault.Should().Be(0);

        Action defaultToCorr = () => defaultKey.ToCorrelationId();
        defaultToCorr.Should().Throw<ArgumentNullException>();

        // Large (> 512 UTF-8 bytes) key exercises ArrayPool<byte>.Shared.Rent/Return path and matches deterministic SHA-256
        var longPart1 = new string('A', 400);
        var longPart2 = new string('B', 400);
        var largeKey = new CompositeCorrelationKey(longPart1, longPart2);
        var corrA = largeKey.ToCorrelationId();
        var corrB = largeKey.ToCorrelationId();
        corrA.Should().Be(corrB);

        // Parse/TryParse failure branches: invalid escape '\x', trailing '\', empty segment 'a::b', whitespace segment 'a:   '
        CompositeCorrelationKey.TryParse("a\\xb", null, out _).Should().BeFalse();
        CompositeCorrelationKey.TryParse("a\\", null, out _).Should().BeFalse();
        CompositeCorrelationKey.TryParse("a::b", null, out _).Should().BeFalse();
        CompositeCorrelationKey.TryParse("a:   ", null, out _).Should().BeFalse();
        Action badParse = () => CompositeCorrelationKey.Parse("a\\xb".AsSpan(), null);
        badParse.Should().Throw<ArgumentException>().WithMessage("*CompositeCorrelationKey*");

        // CompensationStepJsonSerializer null guards and all primitive/collection/camelCase/depth/cycle branches
        ((Action)(() => CompensationStepJsonSerializer.RegisterPayloadTypeInfo<MutTypedCompPayload>(null!))).Should().Throw<ArgumentNullException>();
        ((Action)(() => CompensationStepJsonSerializer.RegisterSerializerOptions(null!))).Should().Throw<ArgumentNullException>();
        CompensationStepJsonSerializer.RegisterSerializerOptions(new JsonSerializerOptions()); // null TypeInfoResolver -> no-op
        CompensationStepJsonSerializer.RegisterSerializerOptions(MutCertJsonContext.Default.Options);
        CompensationStepJsonSerializer.RegisterSerializerOptions(MutCertJsonContext.Default.Options); // duplicate -> idempotent
        ((Action)(() => CompensationStepJsonSerializer.TryResolveTypeInfo(null!, out _))).Should().Throw<ArgumentNullException>();

        CompensationStepJsonSerializer.TryConvertPayload<MutTypedCompPayload>(null, out _).Should().BeFalse();
        CompensationStepJsonSerializer.TryConvertPayload<MutUnregisteredPayload>("raw-mismatch", out _).Should().BeFalse();

        // TryConvertPayload from JsonElement, Dictionary<string, object?>, Dictionary<string, string>, and non-generic Hashtable
        using (var typedJeDoc = JsonDocument.Parse("{\"TxId\":\"TX-JE\",\"Amount\":88.5}"))
        {
            CompensationStepJsonSerializer.TryConvertPayload<MutTypedCompPayload>(typedJeDoc.RootElement, out var fromJe).Should().BeTrue();
            fromJe!.TxId.Should().Be("TX-JE");
        }

        using (var nullJeDoc = JsonDocument.Parse("null"))
        {
            CompensationStepJsonSerializer.TryConvertPayload<MutTypedCompPayload>(nullJeDoc.RootElement, out _).Should().BeFalse();
        }

        var strTypedDict = new Dictionary<string, string> { ["TxId"] = "TX-STR" };
        CompensationStepJsonSerializer.TryConvertPayload<MutTypedCompPayload>(strTypedDict, out var fromStrDict).Should().BeTrue();
        fromStrDict!.TxId.Should().Be("TX-STR");

        var objDict = new Dictionary<string, object?> { ["TxId"] = "TX-1", ["Amount"] = 19.5m };
        CompensationStepJsonSerializer.TryConvertPayload<MutTypedCompPayload>(objDict, out var fromObjDict).Should().BeTrue();
        fromObjDict!.TxId.Should().Be("TX-1");

        var hashtable = new Hashtable { ["TxId"] = "TX-HT", ["Amount"] = 44.25m };
        CompensationStepJsonSerializer.TryConvertPayload<MutTypedCompPayload>(hashtable, out var fromHt).Should().BeTrue();
        fromHt!.TxId.Should().Be("TX-HT");

        // Shared DAG sibling references inside same parent (verifies activeAncestors.Remove in finally across all 4 collection kinds!)
        var sharedStrDict = new Dictionary<string, string> { ["k"] = "v" };
        var sharedObjChild = new Dictionary<string, object?> { ["child"] = 1 };
        var sharedHtChild = new Hashtable { ["hk"] = "hv" };
        var sharedArrChild = new object?[] { 10, 20 };
        var dagParent = new Dictionary<string, object?>
        {
            ["s1"] = sharedStrDict,
            ["s2"] = sharedStrDict,
            ["o1"] = sharedObjChild,
            ["o2"] = sharedObjChild,
            ["h1"] = sharedHtChild,
            ["h2"] = sharedHtChild,
            ["a1"] = sharedArrChild,
            ["a2"] = sharedArrChild
        };
        var dagJson = CompensationStepJsonSerializer.Serialize([new CompensationStep("DagStep", dagParent, DateTimeOffset.UtcNow)]);
        var dagHydrated = CompensationStepJsonSerializer.Deserialize(dagJson);
        var dagDict = (Dictionary<string, object?>)dagHydrated[0].Payload;
        ((Dictionary<string, object?>)dagDict["s1"]!)["k"].Should().Be("v");

        // Direct string-dictionary cycle, hashtable cycle, and list cycle
        var htCycle = new Hashtable();
        htCycle["self"] = htCycle;
        ((Action)(() => CompensationStepJsonSerializer.Serialize([new CompensationStep("HtCycle", htCycle, DateTimeOffset.UtcNow)])))
            .Should().Throw<InvalidOperationException>();

        var listCycle = new ArrayList();
        listCycle.Add(listCycle);
        ((Action)(() => CompensationStepJsonSerializer.Serialize([new CompensationStep("ListCycle", listCycle, DateTimeOffset.UtcNow)])))
            .Should().Throw<InvalidOperationException>();

        // Nested Hashtable depth > 16 and nested JSON Object depth > 16
        object nestedHt17 = "leaf";
        for (var d = 0; d < 17; d++)
        {
            nestedHt17 = new Hashtable { ["n"] = nestedHt17 };
        }
        ((Action)(() => CompensationStepJsonSerializer.Serialize([new CompensationStep("HtDeep", nestedHt17, DateTimeOffset.UtcNow)])))
            .Should().Throw<InvalidOperationException>();

        var deepObjSb = new StringBuilder("[{\"StepName\":\"DeepObj\",\"ContextPayload\":");
        for (var d = 0; d < 18; d++) deepObjSb.Append("{\"a\":");
        deepObjSb.Append('1');
        deepObjSb.Append('}', 18).Append("}]");
        ((Action)(() => CompensationStepJsonSerializer.Deserialize(deepObjSb.ToString())))
            .Should().Throw<JsonException>();

        // Non-string JSON token types for StepName/stepName/RecordedAt/recordedAt/FailureReason/failureReason/FailedAt/failedAt
        const string nonStringPropsJson = """
            [
              { "StepName": 123 },
              { "stepName": 456 },
              { "StepName": "ok1", "RecordedAt": 123, "FailureReason": 456, "FailedAt": 789 },
              { "stepName": "ok2", "recordedAt": false, "failureReason": true, "failedAt": 999, "contextPayload": { "decVal": 12.34, "flagF": false } }
            ]
            """;
        var nonStrHydrated = CompensationStepJsonSerializer.Deserialize(nonStringPropsJson);
        nonStrHydrated.Should().HaveCount(2);
        nonStrHydrated[0].RecordedAt.Should().Be(DateTimeOffset.UnixEpoch);
        nonStrHydrated[0].FailureReason.Should().BeNull();
        nonStrHydrated[0].FailedAt.Should().BeNull();
        var ok2Payload = (Dictionary<string, object?>)nonStrHydrated[1].Payload;
        ok2Payload["decVal"].Should().Be(12.34m);
        ok2Payload["flagF"].Should().Be(false);

        // All primitive types + identifiers + shared sibling reference (verifies visited.Clear() between steps!)
        var sharedDict = new Dictionary<string, string> { ["k"] = "v" };
        using var jsonDoc = JsonDocument.Parse("{\"inline\":true}");
        var now = new DateTimeOffset(2026, 5, 10, 12, 30, 45, 123, 456, TimeSpan.FromHours(2));
        var allTypesPayload = new Dictionary<string, object?>
        {
            ["nullVal"] = null,
            ["str"] = "hello",
            ["boolT"] = true,
            ["boolF"] = false,
            ["int"] = 7,
            ["long"] = 9_000_000_000L,
            ["short"] = (short)12,
            ["byte"] = (byte)3,
            ["uint"] = 42u,
            ["ulong"] = 99UL,
            ["dec"] = 123.45m,
            ["dbl"] = 1.5e100d,
            ["flt"] = 2.5f,
            ["guid"] = Guid.NewGuid(),
            ["dto"] = now,
            ["dt"] = now.UtcDateTime,
            ["pid"] = ProcessId.NewId(),
            ["cid"] = CorrelationId.From("c-1"),
            ["caid"] = CausationId.From("ca-1"),
            ["mid"] = MessageId.From("m-1"),
            ["pt"] = ProcessType.From("pt-1"),
            ["pv"] = ProcessVersion.From(2),
            ["rev"] = Revision.From(3),
            ["je"] = jsonDoc.RootElement,
            ["ht"] = new Hashtable { ["hk"] = "hv" },
            ["arr"] = new object?[] { 1, "two", false },
            ["fallback"] = new MutUnregisteredPayload("anon-str")
        };

        var stepA = new CompensationStep("StepA", sharedDict, now, "ReasonA", now.AddMinutes(1));
        var stepB = new CompensationStep("StepB", sharedDict, now);
        var stepC = new CompensationStep("StepC", allTypesPayload, now);

        var serialized = CompensationStepJsonSerializer.Serialize([stepA, stepB, stepC]);
        var hydrated = CompensationStepJsonSerializer.Deserialize(serialized);
        hydrated.Should().HaveCount(3);
        hydrated[0].StepName.Should().Be("StepA");
        hydrated[0].RecordedAt.Should().Be(now);
        hydrated[0].FailureReason.Should().Be("ReasonA");
        hydrated[0].FailedAt.Should().Be(now.AddMinutes(1));
        var hydratedCPayload = (Dictionary<string, object?>)hydrated[2].Payload;
        DateTimeOffset.Parse((string)hydratedCPayload["dto"]!, CultureInfo.InvariantCulture).Should().Be(now);
        DateTime.Parse((string)hydratedCPayload["dt"]!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).Should().Be(now.UtcDateTime);

        // Exclusive JsonTypeInfo registration strictly through CompensationStep.Create<TPayload>(..., JsonTypeInfo<TPayload>, ...)
        var createOnlyStep = CompensationStep.Create(
            "CreateOnly",
            new MutStepCreateOnlyPayload("K-EXCL"),
            MutStepCreateOnlyJsonContext.Default.MutStepCreateOnlyPayload,
            now);
        var createOnlyHydrated = CompensationStepJsonSerializer.Deserialize(CompensationStepJsonSerializer.Serialize([createOnlyStep]));
        createOnlyHydrated.Should().ContainSingle();
        createOnlyHydrated[0].ExtractPayload<MutStepCreateOnlyPayload>().Key.Should().Be("K-EXCL");

        // Missing ContextPayload defaults to string.Empty and 28-digit fractional decimal preserves full precision (not lossy double)
        var missingCtxAndHighDec = CompensationStepJsonSerializer.Deserialize(
            "[{\"StepName\":\"NoCtx\"},{\"StepName\":\"HiDec\",\"ContextPayload\":12.34567890123456789012345678}]");
        missingCtxAndHighDec.Should().HaveCount(2);
        missingCtxAndHighDec[0].Payload.Should().Be(string.Empty);
        missingCtxAndHighDec[1].Payload.Should().Be(12.34567890123456789012345678m);

        // CamelCase JSON + edge cases ([ ], {}, non-object items, missing stepName, large decimal vs double)
        CompensationStepJsonSerializer.Deserialize(null).Should().BeEmpty();
        CompensationStepJsonSerializer.Deserialize("   ").Should().BeEmpty();
        CompensationStepJsonSerializer.Deserialize("{}").Should().BeEmpty();
        CompensationStepJsonSerializer.Deserialize("[ ]").Should().BeEmpty();

        const string camelJson = """
            [
              123,
              { "stepName": "   " },
              {
                "stepName": "camel.step",
                "recordedAt": "2026-06-01T10:00:00.0000000+00:00",
                "contextPayload": { "bigDec": 79228162514264337593543950335, "sciDbl": 1.79e200, "flag": false, "items": [1, 2] },
                "failureReason": "camel-fail",
                "failedAt": "2026-06-01T10:05:00.0000000+00:00"
              }
            ]
            """;

        var camelHydrated = CompensationStepJsonSerializer.Deserialize(camelJson);
        camelHydrated.Should().ContainSingle();
        camelHydrated[0].StepName.Should().Be("camel.step");
        camelHydrated[0].RecordedAt.Should().Be(DateTimeOffset.Parse("2026-06-01T10:00:00+00:00", CultureInfo.InvariantCulture));
        camelHydrated[0].FailureReason.Should().Be("camel-fail");
        camelHydrated[0].FailedAt.Should().Be(DateTimeOffset.Parse("2026-06-01T10:05:00+00:00", CultureInfo.InvariantCulture));

        // Depth == 16 succeeds; Depth == 17 throws on both Serialize and Deserialize; Circular reference throws
        object nested16 = "leaf";
        for (var d = 0; d < 16; d++)
        {
            nested16 = new List<object?> { nested16 };
        }

        var json16 = CompensationStepJsonSerializer.Serialize([new CompensationStep("D16", nested16, now)]);
        CompensationStepJsonSerializer.Deserialize(json16).Should().ContainSingle();

        var nested17 = new List<object?> { nested16 };
        ((Action)(() => CompensationStepJsonSerializer.Serialize([new CompensationStep("D17", nested17, now)])))
            .Should().Throw<InvalidOperationException>().WithMessage("*maximum allowed nesting depth*");

        var deepJsonSb = new StringBuilder("[{\"StepName\":\"Deep\",\"ContextPayload\":");
        deepJsonSb.Append('[', 18).Append('1').Append(']', 18).Append("}]");
        ((Action)(() => CompensationStepJsonSerializer.Deserialize(deepJsonSb.ToString())))
            .Should().Throw<JsonException>().WithMessage("*maximum allowed nesting depth*");

        var cycle = new Dictionary<string, object?>();
        cycle["self"] = cycle;
        ((Action)(() => CompensationStepJsonSerializer.Serialize([new CompensationStep("Cycle", cycle, now)])))
            .Should().Throw<InvalidOperationException>().WithMessage("*Circular reference*");
    }

    [Fact]
    public void ProcessInstance_CompensationTypes_ExecutionResult_DefinitionBuilder_And_MigrationPipeline_KillAllMutants()
    {
        var now = DateTimeOffset.UtcNow;
        var pid = ProcessId.NewId();
        var ptype = ProcessType.From("fsm.mut");
        var pver = ProcessVersion.Initial;
        var corr = CorrelationId.From("corr-fsm");

        // ProcessInstance constructor, Advance, and AdvanceCompensation guard clauses
        ((Action)(() => _ = new ProcessInstance<MutTestState>(
            pid, ptype, pver, (ProcessStatus)99, Revision.Initial, corr, now, now, null, new MutTestState(0, "bad"))))
            .Should().Throw<ArgumentOutOfRangeException>().WithMessage("*defined lifecycle enum value*");

        var inst = ProcessInstance<MutTestState>.Create(pid, ptype, pver, corr, new MutTestState(1, "init"), now);
        ((Action)(() => inst.Advance(null!, ProcessStatus.Running, now))).Should().Throw<ArgumentNullException>();
        ((Action)(() => inst.AdvanceCompensation(null!, ProcessStatus.Compensating, now))).Should().Throw<ArgumentNullException>();

        var withTwoSteps = inst.Advance(
            new MutTestState(2, "run"),
            ProcessStatus.Running,
            now,
            newCompensations:
            [
                CompensationStep.Create("S1", new MutTypedCompPayload("T1", 10m), MutCertJsonContext.Default.MutTypedCompPayload, now),
                CompensationStep.Create("S2", "raw2", now)
            ]);

        ((Action)(() => withTwoSteps.Advance(new MutTestState(3, "bad"), ProcessStatus.Compensated, now)))
            .Should().Throw<InvalidProcessTransitionException>().WithMessage("*remain uncompensated*");

        ((Action)(() => withTwoSteps.AdvanceCompensation(new MutTestState(3, "bad"), ProcessStatus.Running, now)))
            .Should().Throw<InvalidProcessTransitionException>().WithMessage("*Cannot advance compensation*");

        ((Action)(() => withTwoSteps.AdvanceCompensation(new MutTestState(3, "bad"), ProcessStatus.Compensated, now)))
            .Should().Throw<InvalidProcessTransitionException>().WithMessage("*remain uncompensated*");

        // Default updatedCompensations == null on Failed preserves steps; on Compensating pops 1 step
        var failedComp = withTwoSteps.AdvanceCompensation(new MutTestState(3, "fail"), ProcessStatus.Failed, now);
        failedComp.RecordedCompensations.Should().HaveCount(2);

        var poppedOnce = withTwoSteps.AdvanceCompensation(new MutTestState(3, "comp1"), ProcessStatus.Compensating, now);
        poppedOnce.RecordedCompensations.Should().ContainSingle().Which.StepName.Should().Be("S1");

        // CompensationStep & CompensationAction null guards
        ((Action)(() => withTwoSteps.RecordedCompensations[0].WithFailure("   ", now))).Should().Throw<ArgumentException>();
        ((Action)(() => withTwoSteps.RecordedCompensations[0].ExtractPayload<MutTypedCompPayload>(null!))).Should().Throw<ArgumentNullException>();
        withTwoSteps.RecordedCompensations[0].ExtractPayload(MutCertJsonContext.Default.MutTypedCompPayload).TxId.Should().Be("T1");

        var action = CompensationAction.Create("S1", new MutTypedCompPayload("T2", 20m));
        ((Action)(() => action.ExtractPayload<MutTypedCompPayload>(null!))).Should().Throw<ArgumentNullException>();
        action.ExtractPayload(MutCertJsonContext.Default.MutTypedCompPayload).TxId.Should().Be("T2");

        // ProcessExecutionResult boolean properties on non-Success SaveResult vs Success SaveResult
        var unpersistedFailure = new ProcessExecutionResult<MutTestState>(failedComp, [], ProcessSaveResult.PersistenceError);
        unpersistedFailure.IsBusinessFailure.Should().BeFalse();
        unpersistedFailure.IsConcurrencyConflict.Should().BeFalse();

        var conflictRes = new ProcessExecutionResult<MutTestState>(withTwoSteps, [], ProcessSaveResult.ConcurrencyConflict);
        conflictRes.IsConcurrencyConflict.Should().BeTrue();

        var persistedFailure = new ProcessExecutionResult<MutTestState>(failedComp, [], ProcessSaveResult.Success);
        persistedFailure.IsBusinessFailure.Should().BeTrue();

        // ProcessStateRecord default RecordedCompensationsPayload
        var stateRec = new ProcessStateRecord
        {
            ProcessId = pid.Value.ToString(),
            ProcessType = "t",
            Version = "1",
            Status = 1,
            Revision = 1,
            CorrelationId = "c",
            StatePayload = "{}",
            CreatedAt = now,
            UpdatedAt = now
        };
        stateRec.RecordedCompensationsPayload.Should().Be("[]");

        // ProcessDefinition & ProcessDefinitionBuilder graph validation branches
        ((Action)(() => _ = new ProcessDefinition<MutTestState>(ptype, pver, null!))).Should().Throw<ArgumentNullException>();

        ((Action)(() => new ProcessDefinitionBuilder<MutTestState>(ptype, pver).Build()))
            .Should().Throw<InvalidOperationException>().WithMessage("*contains no transition edges*");

        ((Action)(() => new ProcessDefinition<MutTestState>(
            ptype, pver, [new ProcessTransitionEdge(ProcessStatus.Completed, ProcessStatus.Running)]).ValidateGraph()))
            .Should().Throw<InvalidOperationException>().WithMessage("*illegal outgoing transition from terminal*");

        ((Action)(() => new ProcessDefinition<MutTestState>(
            ptype, pver, [new ProcessTransitionEdge(ProcessStatus.Running, ProcessStatus.Initialized)]).ValidateGraph()))
            .Should().Throw<InvalidOperationException>().WithMessage("*invalid lifecycle transition*");

        ((Action)(() => new ProcessDefinition<MutTestState>(
            ptype, pver, [new ProcessTransitionEdge(ProcessStatus.Running, ProcessStatus.Completed)]).ValidateGraph()))
            .Should().Throw<InvalidOperationException>().WithMessage("*no transitions originating from 'Initialized'*");

        ((Action)(() => new ProcessDefinition<MutTestState>(
            ptype,
            pver,
            [
                new ProcessTransitionEdge(ProcessStatus.Initialized, ProcessStatus.Running),
                new ProcessTransitionEdge(ProcessStatus.Running, ProcessStatus.Completed),
                new ProcessTransitionEdge(ProcessStatus.Compensating, ProcessStatus.Compensated)
            ]).ValidateGraph()))
            .Should().Throw<InvalidOperationException>().WithMessage("*unreachable state*Compensating*");

        ((Action)(() => new ProcessDefinition<MutTestState>(
            ptype,
            pver,
            [
                new ProcessTransitionEdge(ProcessStatus.Initialized, ProcessStatus.Running),
                new ProcessTransitionEdge(ProcessStatus.Running, ProcessStatus.Suspended),
                new ProcessTransitionEdge(ProcessStatus.Suspended, ProcessStatus.Running)
            ]).ValidateGraph()))
            .Should().Throw<InvalidOperationException>().WithMessage("*does not contain any terminal state*");

        ((Action)(() => new ProcessDefinition<MutTestState>(
            ptype,
            pver,
            [
                new ProcessTransitionEdge(ProcessStatus.Initialized, ProcessStatus.Running),
                new ProcessTransitionEdge(ProcessStatus.Running, ProcessStatus.Completed),
                new ProcessTransitionEdge(ProcessStatus.Running, ProcessStatus.Compensating),
                new ProcessTransitionEdge(ProcessStatus.Compensating, ProcessStatus.Compensating)
            ]).ValidateGraph()))
            .Should().Throw<InvalidOperationException>().WithMessage("*dead-end non-terminal state*Compensating*");

        // Multi-hop valid graph passes both forward and backward BFS queues
        var validMultiHop = new ProcessDefinitionBuilder<MutTestState>(ptype, pver)
            .AddTransition(ProcessStatus.Initialized, ProcessStatus.Running)
            .AddTransition(ProcessStatus.Running, ProcessStatus.Suspended)
            .AddTransition(ProcessStatus.Suspended, ProcessStatus.Compensating)
            .AddTransition(ProcessStatus.Compensating, ProcessStatus.Compensated)
            .Build();
        validMultiHop.Transitions.Should().HaveCount(4);

        // ProcessStateMigrationPipeline & Builder equality/regression boundaries
        ((Action)(() => ProcessStateMigrationPipeline.Create<MutTestState>(default)))
            .Should().Throw<ArgumentOutOfRangeException>().WithMessage("*greater than or equal to 1*");

        var v2Builder = ProcessStateMigrationPipeline.Create<MutTestState>(ProcessVersion.From(2));
        ((Action)(() => v2Builder.AddStep(new SameVersionBadMigrator())))
            .Should().Throw<InvalidOperationException>().WithMessage("*strictly greater than current pipeline version*");
        ((Action)(() => v2Builder.AddStep(new RegressionBadMigrator())))
            .Should().Throw<InvalidOperationException>().WithMessage("*strictly greater than current pipeline version*");
        ((Action)(() => v2Builder.AddStep<MutTestV2State>(ProcessVersion.From(2), s => new MutTestV2State(s.Step, s.Note, 2))))
            .Should().Throw<InvalidOperationException>().WithMessage("*strictly greater than current pipeline version*");
        ((Action)(() => v2Builder.AddStep<MutTestV2State>(ProcessVersion.From(1), s => new MutTestV2State(s.Step, s.Note, 1))))
            .Should().Throw<InvalidOperationException>().WithMessage("*strictly greater than current pipeline version*");
        ((Action)(() => v2Builder.AddStep<MutTestV2State>(ProcessVersion.From(3), s => new MutTestV2State(s.Step, s.Note, 3)).Build<MutTestV2State>()))
            .Should().Throw<InvalidOperationException>().WithMessage("*does not match pipeline initial state type*");
    }

    [Fact]
    public async Task ProcessDiagnostics_And_ProcessCoordinator_TelemetryBackoffAndExplicitCompensation_KillAllMutants()
    {
        // 1. ClassifyFailureReason individual keyword isolation + ScrubSensitiveData individual patterns
        ProcessDiagnostics.ClassifyFailureReason(null).Should().Be(ProcessFailureCategory.Unknown);
        ProcessDiagnostics.ClassifyFailureReason("concurrency issue").Should().Be(ProcessFailureCategory.ConcurrencyConflict);
        ProcessDiagnostics.ClassifyFailureReason("version conflict").Should().Be(ProcessFailureCategory.ConcurrencyConflict);
        ProcessDiagnostics.ClassifyFailureReason("database down").Should().Be(ProcessFailureCategory.Database);
        ProcessDiagnostics.ClassifyFailureReason("sql syntax").Should().Be(ProcessFailureCategory.Database);
        ProcessDiagnostics.ClassifyFailureReason("connection reset").Should().Be(ProcessFailureCategory.Database);
        ProcessDiagnostics.ClassifyFailureReason("transient glitch").Should().Be(ProcessFailureCategory.TransientFault);
        ProcessDiagnostics.ClassifyFailureReason("service unavailable").Should().Be(ProcessFailureCategory.TransientFault);
        ProcessDiagnostics.ClassifyFailureReason("network unreachable").Should().Be(ProcessFailureCategory.TransientFault);

        ProcessDiagnostics.ScrubSensitiveData(null).Should().BeEmpty();
        ProcessDiagnostics.ScrubSensitiveData("   ").Should().BeEmpty();
        ProcessDiagnostics.ScrubSensitiveData("Password=\"s3cr3t\"").Should().Be("Password=[REDACTED]");
        ProcessDiagnostics.ScrubSensitiveData("postgres://admin:myPass@db.local/app").Should().Be("postgres://admin:[REDACTED]@db.local/app");
        ProcessDiagnostics.ScrubSensitiveData("Authorization: Bearer eyJhbGci.eyJzdWI.sig").Should().Be("Authorization: Bearer [REDACTED]");
        ProcessDiagnostics.ScrubSensitiveData("{\"apiKey\":\"sk-live-999\"}").Should().Be("{\"apiKey\":\"[REDACTED]\"}");

        // 2. Backoff mathematical bounds (zero/negative guard, small 10ms base, large 200ms base, DefaultBackoffStrategy)
        ((Action)(() => ProcessCoordinator<MutTestState>.CreateExponentialBackoffStrategy(TimeSpan.Zero)))
            .Should().Throw<ArgumentOutOfRangeException>().WithMessage("*strictly greater than zero*");

        var smallBackoff = ProcessCoordinator<MutTestState>.CreateExponentialBackoffStrategy(TimeSpan.FromMilliseconds(10));
        smallBackoff(0).TotalMilliseconds.Should().BeInRange(10, 19); // jitterBound = Ceiling(10) = 10
        smallBackoff(20).TotalMilliseconds.Should().BeInRange(1000, 1009); // maxDelay = Max(1000, 200) = 1000

        var largeBackoff = ProcessCoordinator<MutTestState>.CreateExponentialBackoffStrategy(TimeSpan.FromMilliseconds(200));
        largeBackoff(20).TotalMilliseconds.Should().BeInRange(4000, 4049); // maxDelay = Max(1000, 4000) = 4000, jitterBound = Min(50, 200) = 50

        ProcessCoordinator<MutTestState>.DefaultBackoffStrategy(1).TotalMilliseconds.Should().BeInRange(100, 149);

        // 3. Active ActivityListener capturing ProcessDiagnostics.RecordProcessFailed + ProcessCoordinator spans/events
        var capturedActivities = new ConcurrentBag<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "EricksonLopez.Processes",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a => capturedActivities.Add(a)
        };
        ActivitySource.AddActivityListener(listener);

        using (var spanWithReason = ProcessDiagnostics.ActivitySource.StartActivity("test.fail.reason"))
        {
            ProcessDiagnostics.RecordProcessFailed("mut.diag", 1, "sql failure Password=\"Secret99\"");
            spanWithReason!.Status.Should().Be(ActivityStatusCode.Error);
            spanWithReason.StatusDescription.Should().Be("sql failure Password=[REDACTED]");
            spanWithReason.GetTagItem("error.type").Should().Be("Database");
            var ev = spanWithReason.Events.Should().ContainSingle(e => e.Name == "ProcessFailed").Subject;
            ev.Tags.Should().Contain(new KeyValuePair<string, object?>("error.category", "Database"));
            ev.Tags.Should().Contain(new KeyValuePair<string, object?>("error.message", "sql failure Password=[REDACTED]"));
        }

        using (var spanNullReason = ProcessDiagnostics.ActivitySource.StartActivity("test.fail.null"))
        {
            ProcessDiagnostics.RecordProcessFailed("mut.diag", 1, null);
            spanNullReason!.Status.Should().Be(ActivityStatusCode.Error);
            spanNullReason.StatusDescription.Should().Be("Unknown");
            spanNullReason.Events.Should().BeEmpty();
        }

        // 4. Coordinator null guards, pre-canceled tokens, initial/update/compensation persistence errors, and 2-step explicit compensation
        var inner = new InMemoryProcessStore<MutTestState>();
        var fault = new FaultInjectingProcessStore<MutTestState>(inner);
        var coord = new ProcessCoordinator<MutTestState>(fault);
        var handler = new MutTestHandler();
        var corrExtractor = new MutTestCorrelation();

        await ((Func<Task>)(async () => await coord.StartAsync(handler, corrExtractor, new MutEvent(ProcessId.NewId(), CorrelationId.From("c")), null!)))
            .Should().ThrowAsync<ArgumentNullException>();

        using var preCanceled = new CancellationTokenSource();
        await preCanceled.CancelAsync();
        var nonCancelingCoord = new ProcessCoordinator<MutTestState>(new NonCancelingScopeStore(inner));
        await ((Func<Task>)(async () => await nonCancelingCoord.ExecuteAsync(handler, corrExtractor, new MutEvent(ProcessId.NewId(), CorrelationId.From("c")), _ => new MutTestState(0, "i"), true, preCanceled.Token)))
            .Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(async () => await nonCancelingCoord.CompensateAsync(ProcessId.NewId(), new MutTestSaga(), preCanceled.Token)))
            .Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(async () => await coord.CompensateAsync(ProcessId.NewId(), null!, new MutTestSaga())))
            .Should().ThrowAsync<ArgumentNullException>();
        await ((Func<Task>)(async () => await coord.CompensateAsync<MutTestSaga>(ProcessId.NewId(), null!, onStepCompensated: null)))
            .Should().ThrowAsync<ArgumentNullException>();

        // Empty explicit recordedSteps transitions directly to Compensated (0 effects)
        var idEmptyExplicit = ProcessId.NewId();
        await coord.StartAsync(handler, corrExtractor, new MutEvent(idEmptyExplicit, CorrelationId.From("c-ee")), _ => new MutTestState(0, "i"));
        var emptyExplicitRes = await coord.CompensateAsync(idEmptyExplicit, Array.Empty<CompensationStep>(), new MutTestSaga());
        emptyExplicitRes.Instance.Status.Should().Be(ProcessStatus.Compensated);
        emptyExplicitRes.Effects.Should().BeEmpty();

        // 3-step explicit recordedSteps where Step3 succeeds and Step2 fails -> preserves [Step1, Step2(failed)] in RecordedCompensations!
        var idThreeStepFail = ProcessId.NewId();
        await coord.StartAsync(handler, corrExtractor, new MutEvent(idThreeStepFail, CorrelationId.From("c-3sf")), _ => new MutTestState(0, "i"));
        var threeExplicitSteps = new[]
        {
            CompensationStep.Create("Step1", "p1", DateTimeOffset.UtcNow),
            CompensationStep.Create("Step2", "p2", DateTimeOffset.UtcNow),
            CompensationStep.Create("Step3", "p3", DateTimeOffset.UtcNow)
        };
        var threeFailRes = await coord.CompensateAsync(idThreeStepFail, threeExplicitSteps, new MutTestSaga(failOnStep2: true));
        threeFailRes.Instance.Status.Should().Be(ProcessStatus.Failed);
        threeFailRes.Instance.RecordedCompensations.Should().HaveCount(2);
        threeFailRes.Instance.RecordedCompensations[1].StepName.Should().Be("Step2");
        threeFailRes.Instance.RecordedCompensations[1].FailureReason.Should().NotBeNullOrWhiteSpace();

        // Initial SaveAsync PersistenceError sets ActivityStatusCode.Error
        var idInitErr = ProcessId.NewId();
        fault.ForcedSaveResult = ProcessSaveResult.PersistenceError;
        var initErrRes = await coord.StartAsync(handler, corrExtractor, new MutEvent(idInitErr, CorrelationId.From("c-ie")), _ => new MutTestState(0, "i"));
        initErrRes.SaveResult.Should().Be(ProcessSaveResult.PersistenceError);
        capturedActivities.Should().Contain(a =>
            Equals(a.GetTagItem("process.id"), idInitErr.ToString()) &&
            a.Status == ActivityStatusCode.Error &&
            a.StatusDescription != null &&
            a.StatusDescription.Contains("Initial persistence failed", StringComparison.Ordinal));

        // Update SaveAsync PersistenceError sets ActivityStatusCode.Error
        fault.ForcedSaveResult = null;
        var idUpdErr = ProcessId.NewId();
        await coord.StartAsync(handler, corrExtractor, new MutEvent(idUpdErr, CorrelationId.From("c-ue")), _ => new MutTestState(0, "i"));
        fault.ForcedSaveResult = ProcessSaveResult.PersistenceError;
        var updErrRes = await coord.ResumeAsync(handler, corrExtractor, new MutEvent(idUpdErr, CorrelationId.From("c-ue")));
        updErrRes.SaveResult.Should().Be(ProcessSaveResult.PersistenceError);
        capturedActivities.Should().Contain(a =>
            Equals(a.GetTagItem("process.id"), idUpdErr.ToString()) &&
            a.Status == ActivityStatusCode.Error &&
            a.StatusDescription != null &&
            a.StatusDescription.Contains("State persistence failed", StringComparison.Ordinal));

        // 2-step explicit recordedSteps compensation (verifies LIFO pop from 2 -> 1 -> 0 + CompensationStepCompleted event!)
        fault.ForcedSaveResult = null;
        var idExplicit = ProcessId.NewId();
        await coord.StartAsync(handler, corrExtractor, new MutEvent(idExplicit, CorrelationId.From("c-exp")), _ => new MutTestState(0, "i"));
        var explicitSteps = new[]
        {
            CompensationStep.Create("Step1", "p1", DateTimeOffset.UtcNow),
            CompensationStep.Create("Step2", "p2", DateTimeOffset.UtcNow)
        };
        var explicitCompRes = await coord.CompensateAsync(idExplicit, explicitSteps, new MutTestSaga());
        explicitCompRes.IsSuccess.Should().BeTrue();
        explicitCompRes.Instance.Status.Should().Be(ProcessStatus.Compensated);
        explicitCompRes.Effects.Should().HaveCount(2);

        var compActivity = capturedActivities.Single(a =>
            a.OperationName.EndsWith(".Compensate", StringComparison.Ordinal) &&
            Equals(a.GetTagItem("process.id"), idExplicit.ToString()));
        compActivity.Events.Should().HaveCount(2);
        compActivity.Events.First().Name.Should().Be("CompensationStepCompleted");
        compActivity.Events.First().Tags.Should().Contain(new KeyValuePair<string, object?>("step.name", "Step2"));
        compActivity.Events.First().Tags.Should().Contain(new KeyValuePair<string, object?>("remaining.steps", 1));

        // Step failure during compensation records scrubbed CompensationStepFailed event + ActivityStatusCode.Error
        var idFailComp = ProcessId.NewId();
        await coord.StartAsync(handler, corrExtractor, new MutEvent(idFailComp, CorrelationId.From("c-fc")), _ => new MutTestState(0, "i"));
        var failCompRes = await coord.CompensateAsync(idFailComp, explicitSteps, new MutTestSaga(failOnStep2: true));
        failCompRes.Instance.Status.Should().Be(ProcessStatus.Failed);

        var failCompActivity = capturedActivities.Single(a =>
            a.OperationName.EndsWith(".Compensate", StringComparison.Ordinal) &&
            Equals(a.GetTagItem("process.id"), idFailComp.ToString()));
        failCompActivity.Status.Should().Be(ActivityStatusCode.Error);
        var failEv = failCompActivity.Events.Should().ContainSingle(e => e.Name == "CompensationStepFailed").Subject;
        failEv.Tags.Should().Contain(new KeyValuePair<string, object?>("step.name", "Step2"));
        failEv.Tags.Should().Contain(t => t.Key == "error.reason" && t.Value!.ToString()!.Contains("Password=[REDACTED]", StringComparison.Ordinal));

        // Zero-step final SaveAsync PersistenceError + ConcurrencyConflict retry + checkpoint SaveAsync PersistenceError
        var idZeroSaveFail = ProcessId.NewId();
        await coord.StartAsync(handler, corrExtractor, new MutEvent(idZeroSaveFail, CorrelationId.From("c-zsf")), _ => new MutTestState(0, "i"));
        fault.ConcurrencyConflictsToSimulate = 1;
        var zeroRetryOk = await coord.CompensateAsync(idZeroSaveFail, new MutTestSaga());
        zeroRetryOk.Instance.Status.Should().Be(ProcessStatus.Compensated);

        var idZeroPersistErr = ProcessId.NewId();
        await coord.StartAsync(handler, corrExtractor, new MutEvent(idZeroPersistErr, CorrelationId.From("c-zpe")), _ => new MutTestState(0, "i"));
        fault.ForcedSaveResult = ProcessSaveResult.PersistenceError;
        var zeroPersistErr = await coord.CompensateAsync(idZeroPersistErr, new MutTestSaga());
        zeroPersistErr.SaveResult.Should().Be(ProcessSaveResult.PersistenceError);
        capturedActivities.Should().Contain(a =>
            Equals(a.GetTagItem("process.id"), idZeroPersistErr.ToString()) &&
            a.Status == ActivityStatusCode.Error &&
            a.StatusDescription != null &&
            a.StatusDescription.Contains("Final compensation persistence failed", StringComparison.Ordinal));

        fault.ForcedSaveResult = null;
        var idStepPersistErr = ProcessId.NewId();
        await coord.StartAsync(handler, corrExtractor, new MutEvent(idStepPersistErr, CorrelationId.From("c-spe")), _ => new MutTestState(0, "i"));
        fault.ForcedSaveResult = ProcessSaveResult.PersistenceError;
        var stepPersistErr = await coord.CompensateAsync(idStepPersistErr, explicitSteps, new MutTestSaga());
        stepPersistErr.SaveResult.Should().Be(ProcessSaveResult.PersistenceError);
        capturedActivities.Should().Contain(a =>
            Equals(a.GetTagItem("process.id"), idStepPersistErr.ToString()) &&
            a.Status == ActivityStatusCode.Error &&
            a.StatusDescription != null &&
            a.StatusDescription.Contains("Compensation checkpoint persistence failed", StringComparison.Ordinal));
    }
}
