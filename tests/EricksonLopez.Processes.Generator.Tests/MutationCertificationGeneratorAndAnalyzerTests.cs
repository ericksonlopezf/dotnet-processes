// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Analyzers;
using EricksonLopez.Processes.Generator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

#pragma warning disable IL3000
namespace EricksonLopez.Processes.Generator.Tests;

public sealed class MutationCertificationGeneratorAndAnalyzerTests
{
    private static MetadataReference[] GetDefaultReferences() =>
        AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrWhiteSpace(a.Location))
            .Select(a => (MetadataReference)MetadataReference.CreateFromFile(a.Location))
            .Concat(
            [
                MetadataReference.CreateFromFile(typeof(ProcessDefinitionAttribute).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(ProcessRegistry).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(ProcessTransitionAnalyzer).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection).Assembly.Location)
            ])
            .Distinct()
            .ToArray();

    private static async Task<ImmutableArray<Diagnostic>> RunAnalyzerAsync(string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source, path: "TestAnalyzerInput.cs");
        var compilation = CSharpCompilation.Create(
            "MutationAnalyzerTestAssembly",
            [tree],
            GetDefaultReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var withAnalyzers = compilation.WithAnalyzers([new ProcessTransitionAnalyzer()]);
        return await withAnalyzers.GetAnalyzerDiagnosticsAsync();
    }

    [Fact]
    public void Generator_MultiFileOrderingAndXmlEscapingAndNonMatchingCandidates_AreDeterministic()
    {
        const string fileZ = """
            using EricksonLopez.Processes.Abstractions;
            namespace MultiFileTest;

            [ProcessDefinition("z.process", 1)]
            public sealed class ZProcess { }
            """;

        const string fileA = """
            using EricksonLopez.Processes.Abstractions;
            namespace MultiFileTest;

            [ProcessDefinition("a.first&<>\"'\r\nspecial", 2)]
            public sealed class AFirstProcess { }

            [SagaDefinition("a.second", 3)]
            public sealed class ASecondSaga { }
            """;

        const string fileNoPath = """
            using EricksonLopez.Processes.Abstractions;
            namespace MultiFileTest;

            [ProcessDefinition("nopath.proc", 1)]
            public sealed class NoPathProcess { }
            """;

        var trees = new[]
        {
            CSharpSyntaxTree.ParseText(fileZ, path: "z_file.cs"),
            CSharpSyntaxTree.ParseText(fileA, path: "a_file.cs"),
            CSharpSyntaxTree.ParseText(fileNoPath, path: string.Empty)
        };

        var compilation = CSharpCompilation.Create(
            "MultiFileGeneratorAssembly",
            trees,
            GetDefaultReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new ProcessSourceGenerator());
        driver = driver.RunGenerators(compilation);
        var runResult = driver.GetRunResult();

        runResult.Diagnostics.Should().BeEmpty();
        runResult.GeneratedTrees.Should().HaveCount(2);

        var registryCode = runResult.GeneratedTrees
            .Single(t => t.FilePath.EndsWith("GeneratedProcessRegistry.g.cs", StringComparison.Ordinal))
            .ToString();

        var idxNoPath = registryCode.IndexOf("nopath.proc", StringComparison.Ordinal);
        var idxFirst = registryCode.IndexOf("a.first", StringComparison.Ordinal);
        var idxSecond = registryCode.IndexOf("a.second", StringComparison.Ordinal);
        var idxZ = registryCode.IndexOf("z.process", StringComparison.Ordinal);

        idxNoPath.Should().BeGreaterThan(0);
        idxFirst.Should().BeGreaterThan(idxNoPath);
        idxSecond.Should().BeGreaterThan(idxFirst);
        idxZ.Should().BeGreaterThan(idxSecond);

        var diCode = runResult.GeneratedTrees
            .Single(t => t.FilePath.EndsWith("GeneratedProcessRegistryExtensions.g.cs", StringComparison.Ordinal))
            .ToString();

        diCode.Should().Contain("&amp;&lt;&gt;&quot;&apos;&#13;&#10;special");

        // Abstract/generic candidates only -> deduplicated.Length == 0 -> emits 0 sources
        const string onlyInvalidCandidates = """
            using EricksonLopez.Processes.Abstractions;
            namespace InvalidCandidatesTest;

            [ProcessDefinition("abstract.proc", 1)]
            public abstract class AbstractOnlyProcess { }

            [SagaDefinition("generic.saga", 1)]
            public sealed class GenericOnlySaga<T> { }
            """;

        var emptyComp = CSharpCompilation.Create(
            "InvalidOnlyGeneratorAssembly",
            [CSharpSyntaxTree.ParseText(onlyInvalidCandidates, path: "invalid.cs")],
            GetDefaultReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver emptyDriver = CSharpGeneratorDriver.Create(new ProcessSourceGenerator());
        var emptyResult = emptyDriver.RunGenerators(emptyComp).GetRunResult();
        emptyResult.GeneratedTrees.Should().BeEmpty();
    }

    [Theory]
    [InlineData("ProcessTransitionResult<S>.Suspend(s)")]
    [InlineData("ProcessTransitionResult<S>.Compensate(s)")]
    [InlineData("ProcessTransitionResult<S>.Continue(s)")]
    [InlineData("ProcessTransitionResult<S>.Advance(s)")]
    [InlineData("ProcessTransitionResult<S>.Advance(s, ProcessStatus.Running)")]
    [InlineData("ProcessTransitionResult<S>.Advance(s, ProcessStatus.Suspended)")]
    [InlineData("ProcessTransitionResult<S>.Advance(s, ProcessStatus.Compensating)")]
    [InlineData("ProcessTransitionResult<S>.Advance(s, ProcessStatus.Initialized)")]
    [InlineData("ProcessTransitionResult<S>.Advance(s, Running)")]
    [InlineData("new ProcessTransitionResult<S>(s, ProcessStatus.Running)")]
    [InlineData("new ProcessTransitionResult<S>(s, ProcessStatus.Suspended)")]
    [InlineData("new ProcessTransitionResult<S>(s, ProcessStatus.Compensating)")]
    [InlineData("new ProcessTransitionResult<S>(s, ProcessStatus.Initialized)")]
    public async Task Analyzer_EachIndividualNonTerminalConstructWithoutTerminalExit_ReportsProc003(string nonTerminalExpr)
    {
        var source = $$"""
            using System.Threading.Tasks;
            using EricksonLopez.Processes.Abstractions;
            using static EricksonLopez.Processes.Abstractions.ProcessStatus;

            namespace TestNs;

            public sealed record S(int V) : IProcessState;
            public sealed record E(int V);

            [ProcessDefinition("proc.nonterm", 1)]
            public sealed class NonTerminalProc
            {
                [ProcessHandler(IsInitial = true)]
                public ValueTask<ProcessTransitionResult<S>> HandleAsync(S s, E e, ProcessContext ctx) =>
                    ValueTask.FromResult({{nonTerminalExpr}});
            }
            """;

        var diags = await RunAnalyzerAsync(source);
        diags.Should().ContainSingle(d => d.Id == ProcessTransitionAnalyzer.DiagnosticIdDeadEndState);
    }

    [Theory]
    [InlineData("ProcessTransitionResult<S>.Complete(s)")]
    [InlineData("ProcessTransitionResult<S>.Fail(s, \"err\")")]
    [InlineData("ProcessTransitionResult<S>.Compensated(s)")]
    [InlineData("ProcessTransitionResult<S>.Advance(s, ProcessStatus.Completed)")]
    [InlineData("ProcessTransitionResult<S>.Advance(s, ProcessStatus.Failed)")]
    [InlineData("ProcessTransitionResult<S>.Advance(s, ProcessStatus.Compensated)")]
    [InlineData("ProcessTransitionResult<S>.Advance(s, Completed)")]
    [InlineData("ProcessTransitionResult<S>.Advance(s, Failed)")]
    [InlineData("ProcessTransitionResult<S>.Advance(s, Compensated)")]
    [InlineData("new ProcessTransitionResult<S>(s, ProcessStatus.Completed)")]
    [InlineData("new ProcessTransitionResult<S>(s, ProcessStatus.Failed)")]
    [InlineData("new ProcessTransitionResult<S>(s, ProcessStatus.Compensated)")]
    public async Task Analyzer_NonTerminalPairedWithEachIndividualTerminalConstruct_DoesNotReportProc003(string terminalExpr)
    {
        var source = $$"""
            using System.Threading.Tasks;
            using EricksonLopez.Processes.Abstractions;
            using static EricksonLopez.Processes.Abstractions.ProcessStatus;

            namespace TestNs;

            public sealed record S(int V) : IProcessState;
            public sealed record E1(int V);
            public sealed record E2(int V);

            [ProcessDefinition("proc.term", 1)]
            public sealed class TerminatingProc
            {
                [ProcessHandler(IsInitial = true)]
                public ValueTask<ProcessTransitionResult<S>> Handle1Async(S s, E1 e, ProcessContext ctx) =>
                    ValueTask.FromResult(ProcessTransitionResult<S>.Suspend(s));

                [ProcessHandler]
                public ValueTask<ProcessTransitionResult<S>> Handle2Async(S s, E2 e, ProcessContext ctx) =>
                    ValueTask.FromResult({{terminalExpr}});
            }
            """;

        var diags = await RunAnalyzerAsync(source);
        diags.Should().NotContain(d => d.Id == ProcessTransitionAnalyzer.DiagnosticIdDeadEndState);
    }

    [Fact]
    public void Analyzer_SupportedDiagnostics_ExposeExpectedMetadataAndHelpLinks()
    {
        var analyzer = new ProcessTransitionAnalyzer();
        var descriptors = analyzer.SupportedDiagnostics;

        descriptors.Should().HaveCount(3);

        var proc001 = descriptors.Single(d => d.Id == ProcessTransitionAnalyzer.DiagnosticIdMissingInitialState);
        proc001.Category.Should().Be("Design");
        proc001.DefaultSeverity.Should().Be(DiagnosticSeverity.Warning);
        proc001.IsEnabledByDefault.Should().BeTrue();
        proc001.Description.ToString(System.Globalization.CultureInfo.InvariantCulture)
            .Should().Be("Every process manager definition must define an initial state handler to initiate the saga lifecycle.");
        proc001.HelpLinkUri.Should().Be("https://github.com/ericksonlopezf/dotnet-processes/blob/main/docs/analyzers.md#proc001");

        var proc002 = descriptors.Single(d => d.Id == ProcessTransitionAnalyzer.DiagnosticIdMissingCompensation);
        proc002.Category.Should().Be("Reliability");
        proc002.DefaultSeverity.Should().Be(DiagnosticSeverity.Info);
        proc002.IsEnabledByDefault.Should().BeTrue();
        proc002.Description.ToString(System.Globalization.CultureInfo.InvariantCulture)
            .Should().Be("Compensating actions are recommended for all saga definitions to ensure fault tolerance.");
        proc002.HelpLinkUri.Should().Be("https://github.com/ericksonlopezf/dotnet-processes/blob/main/docs/analyzers.md#proc002");

        var proc003 = descriptors.Single(d => d.Id == ProcessTransitionAnalyzer.DiagnosticIdDeadEndState);
        proc003.Category.Should().Be("Design");
        proc003.DefaultSeverity.Should().Be(DiagnosticSeverity.Warning);
        proc003.IsEnabledByDefault.Should().BeTrue();
        proc003.Description.ToString(System.Globalization.CultureInfo.InvariantCulture)
            .Should().Be("Process state machines that transition into non-terminal states (Running, Suspended, Compensating) must provide at least one reachable path to a terminal state (Completed, Failed, or Compensated).");
        proc003.HelpLinkUri.Should().Be("https://github.com/ericksonlopezf/dotnet-processes/blob/main/docs/analyzers.md#proc003");
    }

    [Fact]
    public async Task Analyzer_UnrelatedInvocationAndUnknownStatusArgument_HandledSafely()
    {
        const string source = """
            using System.Threading.Tasks;
            using EricksonLopez.Processes.Abstractions;
            using static EricksonLopez.Processes.Abstractions.ProcessStatus;

            namespace TestNs;

            public enum FakeNotProcessStatus { Running = 1, Completed = 2 }

            public static class OtherHelper
            {
                public static int Complete(int x) => x;
            }

            public sealed record S(int V) : IProcessState;
            public sealed record E(int V);

            [ProcessDefinition("proc.edge", 1)]
            public sealed class EdgeCaseProc
            {
                [ProcessHandler(IsInitial = true)]
                public ValueTask<ProcessTransitionResult<S>> HandleAsync(S s, E e, ProcessContext ctx)
                {
                    _ = OtherHelper.Complete(1);
                    _ = FakeNotProcessStatus.Completed;
                    var dynamicStatus = (ProcessStatus)1;
                    return ValueTask.FromResult(ProcessTransitionResult<S>.Advance(s, dynamicStatus));
                }
            }

            [ProcessDefinition("proc.single.ident.term", 1)]
            public sealed class SingleIdentifierTerminalProc
            {
                [ProcessHandler(IsInitial = true)]
                public ValueTask<ProcessTransitionResult<S>> HandleAsync(S s, E e, ProcessContext ctx) =>
                    ValueTask.FromResult(ProcessTransitionResult<S>.Advance(s, Completed));
            }

            [ProcessDefinition("proc.unrelated.enum.arg", 1)]
            public sealed class UnrelatedEnumArgProc
            {
                public static ProcessTransitionResult<S> CustomAdvance(S s, FakeNotProcessStatus f) =>
                    ProcessTransitionResult<S>.Advance(s);

                [ProcessHandler(IsInitial = true)]
                public ValueTask<ProcessTransitionResult<S>> HandleAsync(S s, E e, ProcessContext ctx) =>
                    ValueTask.FromResult(ProcessTransitionResult<S>.Advance(s, effects: null));
            }
            """;

        var diags = await RunAnalyzerAsync(source);
        diags.Where(d => d.Id == ProcessTransitionAnalyzer.DiagnosticIdDeadEndState)
            .Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))
            .Should().Contain(m => m.Contains("EdgeCaseProc", StringComparison.Ordinal))
            .And.Contain(m => m.Contains("UnrelatedEnumArgProc", StringComparison.Ordinal))
            .And.NotContain(m => m.Contains("SingleIdentifierTerminalProc", StringComparison.Ordinal));
    }
}
