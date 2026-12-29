// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.SystemTextJson;
using EricksonLopez.Processes.Testing;
using EricksonLopez.Processes.Testing.Doubles;
using Xunit;

namespace EricksonLopez.Processes.Tests.Adversarial;

public sealed record ForensicCompensationReceipt(string Code, int Attempt, decimal Amount);

[JsonSerializable(typeof(ForensicCompensationReceipt))]
[JsonSerializable(typeof(ProcessId))]
[JsonSerializable(typeof(CorrelationId))]
[JsonSerializable(typeof(CausationId))]
[JsonSerializable(typeof(MessageId))]
[JsonSerializable(typeof(ProcessType))]
[JsonSerializable(typeof(ProcessVersion))]
[JsonSerializable(typeof(Revision))]
internal sealed partial class ForensicMutationJsonContext : JsonSerializerContext
{
}

public sealed class ForensicCoverageAndMutationTests
{
    [Fact]
    public void CompositeCorrelationKey_AllFactoriesSpanFormattingParsingAndLargePayload_ExecuteLosslessly()
    {
        var k2 = CompositeCorrelationKey.Create("tenant", 42);
        var k3 = CompositeCorrelationKey.Create("tenant", "region:eu", 99L);
        var k4 = CompositeCorrelationKey.Create("tenant", "region\\us", 7, true);

        k2.Value.Should().Be("tenant:42");
        k3.Value.Should().Be("tenant:region\\:eu:99");
        k4.Value.Should().Be("tenant:region\\\\us:7:True");

        // > 512 UTF-8 bytes triggers ArrayPool fallback in ToCorrelationId()
        var longPart = new string('x', 600);
        var largeKey = CompositeCorrelationKey.Create("tenant-large", longPart);
        var largeCorr = largeKey.ToCorrelationId();
        largeCorr.Value.Should().NotBeNullOrWhiteSpace();
        largeKey.ToCorrelationId().Should().Be(largeCorr);

        // Parse & TryParse branches
        CompositeCorrelationKey.Parse(k3.Value, null).Should().Be(k3);
        CompositeCorrelationKey.Parse(k4.Value.AsSpan(), null).Should().Be(k4);

        var actNull = () => CompositeCorrelationKey.Parse(null!, null);
        actNull.Should().Throw<ArgumentNullException>();

        CompositeCorrelationKey.TryParse((string?)null, null, out _).Should().BeFalse();
        CompositeCorrelationKey.TryParse("   ", null, out _).Should().BeFalse();
        CompositeCorrelationKey.TryParse("singlepart", null, out var singleParsed).Should().BeTrue();
        singleParsed.Value.Should().Be("singlepart");
        CompositeCorrelationKey.TryParse("a:\\badEscape", null, out _).Should().BeFalse();
        CompositeCorrelationKey.TryParse("a:trailing\\", null, out _).Should().BeFalse();
        CompositeCorrelationKey.TryParse(":emptyFirst", null, out _).Should().BeFalse();
        CompositeCorrelationKey.TryParse("emptyLast:", null, out _).Should().BeFalse();

        var actBadSpan = () => CompositeCorrelationKey.Parse("a:\\badEscape".AsSpan(), null);
        actBadSpan.Should().Throw<ArgumentException>();

        // TryFormat exact & buffer-too-small
        Span<char> tiny = stackalloc char[3];
        k2.TryFormat(tiny, out var tinyWritten, default, null).Should().BeFalse();
        tinyWritten.Should().Be(0);

        Span<char> exact = stackalloc char[k2.Value.Length];
        k2.TryFormat(exact, out var exactWritten, default, null).Should().BeTrue();
        exactWritten.Should().Be(k2.Value.Length);
        new string(exact).Should().Be(k2.Value);
        k2.ToString(null, null).Should().Be(k2.Value);
    }

    [Fact]
    public void Identifiers_Utf8SpanParsingAndBufferBoundaries_CoverAllDefensiveBranches()
    {
        var utf8 = "order.fulfillment.v3"u8;
        ProcessType.TryParse(utf8, null, out var parsedType).Should().BeTrue();
        parsedType.Value.Should().Be("order.fulfillment.v3");
        ProcessType.Parse(utf8, null).Should().Be(parsedType);

        ProcessType.TryParse(ReadOnlySpan<byte>.Empty, null, out _).Should().BeFalse();
        ProcessType.TryParse("   \t\r\n"u8, null, out _).Should().BeFalse();
        var actBadUtf8 = () => ProcessType.Parse("   "u8, null);
        actBadUtf8.Should().Throw<ArgumentException>();

        // Populate multiple distinct slots in UTF-8 FNV-1a cache
        for (var i = 0; i < 32; i++)
        {
            var bytes = Encoding.UTF8.GetBytes($"forensic.type.slot.{i}");
            ProcessType.Parse(bytes, null).Value.Should().Be($"forensic.type.slot.{i}");
        }

        // TryFormat buffer-too-small across all 7 identifiers
        Span<char> buf1 = stackalloc char[1];
        ProcessId.NewId().TryFormat(buf1, out var w1, default, null).Should().BeFalse();
        w1.Should().Be(0);
        CorrelationId.From("corr-123").TryFormat(buf1, out var w2, default, null).Should().BeFalse();
        w2.Should().Be(0);
        CausationId.From("caus-123").TryFormat(buf1, out var w3, default, null).Should().BeFalse();
        w3.Should().Be(0);
        MessageId.From("msg-123").TryFormat(buf1, out var w4, default, null).Should().BeFalse();
        w4.Should().Be(0);
        ProcessType.From("proc-123").TryFormat(buf1, out var w5, default, null).Should().BeFalse();
        w5.Should().Be(0);
        ProcessVersion.From(123).TryFormat(buf1, out var w6, default, null).Should().BeFalse();
        w6.Should().Be(0);
        Revision.From(123).TryFormat(buf1, out var w7, default, null).Should().BeFalse();
        w7.Should().Be(0);

        // Invalid numeric & string parse throws
        var actVer = () => ProcessVersion.Parse("0".AsSpan(), null);
        actVer.Should().Throw<ArgumentOutOfRangeException>();
        var actRev = () => Revision.Parse("-5".AsSpan(), null);
        actRev.Should().Throw<ArgumentOutOfRangeException>();
        var actCorr = () => CorrelationId.Parse("   ".AsSpan(), null);
        actCorr.Should().Throw<ArgumentException>();
        var actCaus = () => CausationId.Parse("   ".AsSpan(), null);
        actCaus.Should().Throw<ArgumentException>();
        var actMsg = () => MessageId.Parse("   ".AsSpan(), null);
        actMsg.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void CompensationStepJsonSerializer_AllValueTypesCollectionsCyclesDepthAndCamelCase_AreVerified()
    {
        CompensationStepJsonSerializer.RegisterPayloadTypeInfo(ForensicMutationJsonContext.Default.ForensicCompensationReceipt);
        CompensationStepJsonSerializer.TryResolveTypeInfo(typeof(ForensicCompensationReceipt), out var resolved).Should().BeTrue();
        resolved.Should().NotBeNull();

        using var rawDoc = JsonDocument.Parse("{\"nested\":true,\"num\":9223372036854775800,\"flt\":3.14159e40}");
        var hashtable = new Hashtable { ["legacyKey"] = "legacyVal", ["count"] = (short)7 };
        var stringDict = new Dictionary<string, string> { ["k1"] = "v1" };
        var objDict = new Dictionary<string, object?>
        {
            ["nullVal"] = null,
            ["boolVal"] = true,
            ["byteVal"] = (byte)9,
            ["uintVal"] = 42u,
            ["ulongVal"] = 99UL,
            ["floatVal"] = 1.5f,
            ["doubleVal"] = 2.75d,
            ["decVal"] = 19.95m,
            ["longVal"] = 5_000_000_000L,
            ["guidVal"] = Guid.NewGuid(),
            ["dtoVal"] = DateTimeOffset.UtcNow,
            ["dtVal"] = DateTime.UtcNow,
            ["pid"] = ProcessId.NewId(),
            ["cid"] = CorrelationId.From("c-1"),
            ["caid"] = CausationId.From("ca-1"),
            ["mid"] = MessageId.From("m-1"),
            ["ptype"] = ProcessType.From("p.t"),
            ["pver"] = ProcessVersion.Initial,
            ["rev"] = Revision.Initial,
            ["je"] = rawDoc.RootElement.Clone(),
            ["arr"] = new object?[] { 1, "two", false }
        };

        var failedStep = CompensationStep.Create("StepObj", objDict, DateTimeOffset.UtcNow)
            .WithFailure("Gateway rejected", DateTimeOffset.UtcNow);
        var steps = new[]
        {
            failedStep,
            CompensationStep.Create("StepStrDict", stringDict, DateTimeOffset.UtcNow),
            CompensationStep.Create("StepHash", hashtable, DateTimeOffset.UtcNow),
            CompensationStep.Create("StepTyped", new ForensicCompensationReceipt("R-1", 2, 55.5m), DateTimeOffset.UtcNow),
            CompensationStep.Create("StepAnon", new { Tag = "anon" }, DateTimeOffset.UtcNow)
        };

        var json = CompensationStepJsonSerializer.Serialize(steps);
        var hydrated = CompensationStepJsonSerializer.Deserialize(json);
        hydrated.Should().HaveCount(5);
        hydrated[0].FailureReason.Should().Be("Gateway rejected");
        hydrated[0].FailedAt.Should().NotBeNull();

        hydrated[3].TryExtractPayload<ForensicCompensationReceipt>(out var receipt).Should().BeTrue();
        receipt.Should().Be(new ForensicCompensationReceipt("R-1", 2, 55.5m));
        hydrated[3].ExtractPayload(ForensicMutationJsonContext.Default.ForensicCompensationReceipt)
            .Should().Be(new ForensicCompensationReceipt("R-1", 2, 55.5m));

        var action = CompensationAction.Create("StepTyped", hydrated[3].Payload);
        action.TryExtractPayload<ForensicCompensationReceipt>(out var actionReceipt).Should().BeTrue();
        actionReceipt.Should().Be(new ForensicCompensationReceipt("R-1", 2, 55.5m));
        action.ExtractPayload(ForensicMutationJsonContext.Default.ForensicCompensationReceipt)
            .Should().Be(new ForensicCompensationReceipt("R-1", 2, 55.5m));

        // CamelCase & malformed array element resilience
        var camelJson = """
            [
              123,
              {"stepName":"   "},
              {"stepName":"camel.step","recordedAt":"2026-12-13T00:00:00Z","contextPayload":{"code":"C1","attempt":1,"amount":10.5},"failureReason":"err","failedAt":"2026-12-13T00:01:00Z"}
            ]
            """;
        var camelHydrated = CompensationStepJsonSerializer.Deserialize(camelJson);
        camelHydrated.Should().ContainSingle();
        camelHydrated[0].StepName.Should().Be("camel.step");
        camelHydrated[0].FailureReason.Should().Be("err");
        camelHydrated[0].FailedAt.Should().NotBeNull();

        CompensationStepJsonSerializer.Serialize(null).Should().Be("[]");
        CompensationStepJsonSerializer.Deserialize("").Should().BeEmpty();
        CompensationStepJsonSerializer.Deserialize("{}").Should().BeEmpty();

        // PersistedCompensationStepRecord DTO coverage
        var dto = new PersistedCompensationStepRecord("DtoStep", DateTimeOffset.UnixEpoch, "{}", "none", DateTimeOffset.UnixEpoch);
        dto.StepName.Should().Be("DtoStep");
        dto.ContextPayload.Should().Be("{}");
        dto.FailureReason.Should().Be("none");

        // Circular reference guard
        var cycle = new Dictionary<string, object?>();
        cycle["self"] = cycle;
        var actCycle = () => CompensationStepJsonSerializer.Serialize([CompensationStep.Create("Cycle", cycle, DateTimeOffset.UtcNow)]);
        actCycle.Should().Throw<InvalidOperationException>().WithMessage("*Circular*");

        // Max depth > 16 guard
        Dictionary<string, object?> root = new();
        var current = root;
        for (var d = 0; d < 20; d++)
        {
            var next = new Dictionary<string, object?>();
            current["child"] = next;
            current = next;
        }
        var actDepth = () => CompensationStepJsonSerializer.Serialize([CompensationStep.Create("Deep", root, DateTimeOffset.UtcNow)]);
        actDepth.Should().Throw<InvalidOperationException>().WithMessage("*depth*");
    }

    [Fact]
    public void SystemTextJsonConverters_TestingDoubles_AndProcessDefinitionBuilder_CoverRemainingBranches()
    {
        var options = new JsonSerializerOptions();
        ProcessJsonSerializerOptions.Configure(options);
        ProcessJsonSerializerOptions.Configure(options); // Idempotent second call
        var ctx = new ForensicMutationJsonContext(options);

        var pid = ProcessId.NewId();
        var cid = CorrelationId.From("corr-json");
        var caid = CausationId.From("caus-json");
        var mid = MessageId.From("msg-json");
        var ptype = ProcessType.From("type.json");
        var pver = ProcessVersion.From(3);
        var rev = Revision.From(9);

        JsonSerializer.Deserialize(JsonSerializer.Serialize(pid, ctx.ProcessId), ctx.ProcessId).Should().Be(pid);
        JsonSerializer.Deserialize(JsonSerializer.Serialize(cid, ctx.CorrelationId), ctx.CorrelationId).Should().Be(cid);
        JsonSerializer.Deserialize(JsonSerializer.Serialize(caid, ctx.CausationId), ctx.CausationId).Should().Be(caid);
        JsonSerializer.Deserialize(JsonSerializer.Serialize(mid, ctx.MessageId), ctx.MessageId).Should().Be(mid);
        JsonSerializer.Deserialize(JsonSerializer.Serialize(ptype, ctx.ProcessType), ctx.ProcessType).Should().Be(ptype);
        JsonSerializer.Deserialize(JsonSerializer.Serialize(pver, ctx.ProcessVersion), ctx.ProcessVersion).Should().Be(pver);
        JsonSerializer.Deserialize(JsonSerializer.Serialize(rev, ctx.Revision), ctx.Revision).Should().Be(rev);

        // Testing package doubles
        var addr = new Address("1 Main St", "Santo Domingo", "DO");
        var item = new OrderItem("SKU-1", 2, 25.0m);
        var sample = new SampleOrderState("CUST-1", 50.0m, true);
        var complex = new ComplexOrderState("CUST-1", addr, addr, new Dictionary<string, string> { ["tier"] = "vip" }, [item]);
        sample.IsDelivered.Should().BeTrue();
        complex.Items.Should().ContainSingle();

        // ProcessDefinitionBuilder validation branches
        var builder = new ProcessDefinitionBuilder<SampleOrderState>(ProcessType.From("order.def"), ProcessVersion.Initial);
        builder.AddTransition(ProcessStatus.Initialized, ProcessStatus.Running, "Start");
        builder.AddTransition(ProcessStatus.Running, ProcessStatus.Completed, "Complete");
        var def = builder.Build();
        def.Type.Value.Should().Be("order.def");
        def.Version.Should().Be(ProcessVersion.Initial);
        def.Transitions.Should().HaveCount(2);
        def.Transitions[0].StepName.Should().Be("Start");

        var emptyBuilder = new ProcessDefinitionBuilder<SampleOrderState>(ProcessType.From("empty.def"), ProcessVersion.Initial);
        Action actEmpty = () => emptyBuilder.Build();
        actEmpty.Should().Throw<InvalidOperationException>();

        var fromTerminalBuilder = new ProcessDefinitionBuilder<SampleOrderState>(ProcessType.From("term.def"), ProcessVersion.Initial);
        fromTerminalBuilder.AddTransition(ProcessStatus.Completed, ProcessStatus.Running, "Illegal");
        Action actTerm = () => fromTerminalBuilder.Build();
        actTerm.Should().Throw<InvalidOperationException>();

        var illegalBuilder = new ProcessDefinitionBuilder<SampleOrderState>(ProcessType.From("illegal.def"), ProcessVersion.Initial);
        illegalBuilder.AddTransition(ProcessStatus.Running, ProcessStatus.Initialized, "Backwards");
        Action actIllegal = () => illegalBuilder.Build();
        actIllegal.Should().Throw<InvalidOperationException>();

        var noInitBuilder = new ProcessDefinitionBuilder<SampleOrderState>(ProcessType.From("noinit.def"), ProcessVersion.Initial);
        noInitBuilder.AddTransition(ProcessStatus.Running, ProcessStatus.Completed, "Done");
        Action actNoInit = () => noInitBuilder.Build();
        actNoInit.Should().Throw<InvalidOperationException>();

        var unreachableBuilder = new ProcessDefinitionBuilder<SampleOrderState>(ProcessType.From("unreach.def"), ProcessVersion.Initial);
        unreachableBuilder.AddTransition(ProcessStatus.Initialized, ProcessStatus.Completed, "Fast");
        unreachableBuilder.AddTransition(ProcessStatus.Compensating, ProcessStatus.Compensated, "Island");
        Action actUnreach = () => unreachableBuilder.Build();
        actUnreach.Should().Throw<InvalidOperationException>();

        var deadEndBuilder = new ProcessDefinitionBuilder<SampleOrderState>(ProcessType.From("dead.def"), ProcessVersion.Initial);
        deadEndBuilder.AddTransition(ProcessStatus.Initialized, ProcessStatus.Running, "Spin");
        Action actDeadEnd = () => deadEndBuilder.Build();
        actDeadEnd.Should().Throw<InvalidOperationException>();
    }
}
