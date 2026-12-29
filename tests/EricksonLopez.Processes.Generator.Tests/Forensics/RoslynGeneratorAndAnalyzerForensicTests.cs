// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Processes.Abstractions;
using EricksonLopez.Processes.Analyzers;
using EricksonLopez.Processes.Generator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

#pragma warning disable IL3000
namespace EricksonLopez.Processes.Generator.Tests.Forensics;

public sealed class RoslynGeneratorAndAnalyzerForensicTests
{
    private static List<MetadataReference> GetFullMetadataReferences()
    {
        var refs = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrWhiteSpace(a.Location))
            .Select(a => (MetadataReference)MetadataReference.CreateFromFile(a.Location))
            .ToList();

        var componentModelPath = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .First(p => Path.GetFileName(p) == "System.ComponentModel.dll");
        refs.Add(MetadataReference.CreateFromFile(componentModelPath));
        refs.Add(MetadataReference.CreateFromFile(typeof(IProcessState).Assembly.Location));
        refs.Add(MetadataReference.CreateFromFile(typeof(ProcessRegistry).Assembly.Location));
        refs.Add(MetadataReference.CreateFromFile(typeof(IServiceCollection).Assembly.Location));
        return refs.Distinct().ToList();
    }

    [Fact]
    public void SourceGenerator_WhenConsumerDoesNotReferenceDependencyInjectionAbstractions_CompilesWithoutCs0234()
    {
        const string domainOnlySource = """
            using System.Threading.Tasks;
            using EricksonLopez.Processes.Abstractions;

            namespace Sample.PureDomain;

            public sealed record PureState(int Step) : IProcessState;
            public sealed record StartCommand(int Initial);

            [ProcessDefinition("pure.domain.workflow", 1)]
            public sealed class PureDomainWorkflow :
                IProcess<PureState>,
                IProcessHandler<PureState, StartCommand>
            {
                public ProcessType Type => ProcessType.From("pure.domain.workflow");
                public ProcessVersion Version => ProcessVersion.Initial;

                public ValueTask<ProcessTransitionResult<PureState>> HandleAsync(
                    PureState state,
                    StartCommand message,
                    ProcessContext context) =>
                    ValueTask.FromResult(ProcessTransitionResult<PureState>.Complete(
                        state with { Step = message.Initial }));
            }
            """;

        var trustedAssemblies = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(p =>
            {
                var file = Path.GetFileName(p);
                return file is "System.Runtime.dll"
                    or "System.Private.CoreLib.dll"
                    or "System.Collections.dll"
                    or "System.ComponentModel.dll"
                    or "netstandard.dll";
            })
            .Select(p => MetadataReference.CreateFromFile(p))
            .ToList<MetadataReference>();

        trustedAssemblies.Add(MetadataReference.CreateFromFile(typeof(IProcessState).Assembly.Location));
        trustedAssemblies.Add(MetadataReference.CreateFromFile(typeof(ProcessRegistry).Assembly.Location));

        var compilation = CSharpCompilation.Create(
            assemblyName: "PureDomainConsumer",
            syntaxTrees: [CSharpSyntaxTree.ParseText(domainOnlySource)],
            references: trustedAssemblies,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new ProcessSourceGenerator());
        _ = driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out var outputCompilation,
            out var generatorDiagnostics);

        generatorDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Should().BeEmpty();
        outputCompilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Should()
            .BeEmpty("pure domain assemblies without M.E.DI.Abstractions must compile with zero CS0234 errors");
    }

    [Fact]
    public void SourceGenerator_WithDiAbstractionsAndImplicitUsingsDisabled_CompilesWithoutCs1061()
    {
        const string diConsumerSource = """
            using System.Threading.Tasks;
            using EricksonLopez.Processes.Abstractions;

            namespace Sample.DiConsumer;

            public sealed record DiState(int Step) : IProcessState;
            public sealed record DiStart(int Initial);

            [ProcessDefinition("di.consumer.workflow", 1)]
            public sealed class DiConsumerWorkflow :
                IProcess<DiState>,
                IProcessHandler<DiState, DiStart>
            {
                public ProcessType Type => ProcessType.From("di.consumer.workflow");
                public ProcessVersion Version => ProcessVersion.Initial;

                public ValueTask<ProcessTransitionResult<DiState>> HandleAsync(
                    DiState state,
                    DiStart message,
                    ProcessContext context) =>
                    ValueTask.FromResult(ProcessTransitionResult<DiState>.Complete(
                        state with { Step = message.Initial }));
            }
            """;

        var trustedAssemblies = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(p =>
            {
                var file = Path.GetFileName(p);
                return file is "System.Runtime.dll"
                    or "System.Private.CoreLib.dll"
                    or "System.Collections.dll"
                    or "System.ComponentModel.dll"
                    or "netstandard.dll";
            })
            .Select(p => MetadataReference.CreateFromFile(p))
            .ToList<MetadataReference>();

        trustedAssemblies.Add(MetadataReference.CreateFromFile(typeof(IProcessState).Assembly.Location));
        trustedAssemblies.Add(MetadataReference.CreateFromFile(typeof(ProcessRegistry).Assembly.Location));
        trustedAssemblies.Add(MetadataReference.CreateFromFile(typeof(IServiceCollection).Assembly.Location));

        var compilation = CSharpCompilation.Create(
            assemblyName: "DiConsumer",
            syntaxTrees: [CSharpSyntaxTree.ParseText(diConsumerSource)],
            references: trustedAssemblies,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new ProcessSourceGenerator());
        _ = driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out var outputCompilation,
            out var generatorDiagnostics);

        generatorDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Should().BeEmpty();
        outputCompilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Should()
            .BeEmpty("generated AddGeneratedProcesses extension must compile cleanly with ImplicitUsings=disable");
    }

    [Fact]
    public void SourceGenerator_PartialClassAcrossTwoSyntaxTrees_EmitsSingleNonDuplicateRegistration()
    {
        const string partA = """
            using EricksonLopez.Processes.Abstractions;
            namespace Sample;
            public sealed record S(int V) : IProcessState;
            [SagaDefinition("orders.partial_saga", 2)]
            public sealed partial class PartialOrderSaga : ISaga<S>
            {
                public ProcessType Type => ProcessType.From("orders.partial_saga");
                public ProcessVersion Version => ProcessVersion.From(2);
            }
            """;

        const string partB = """
            using System.Threading.Tasks;
            using EricksonLopez.Processes.Abstractions;
            namespace Sample;
            public sealed record Evt(int V);
            public sealed partial class PartialOrderSaga : IProcessHandler<S, Evt>
            {
                public ValueTask<ProcessTransitionResult<S>> HandleAsync(S s, Evt e, ProcessContext c) =>
                    ValueTask.FromResult(ProcessTransitionResult<S>.Complete(s));
            }
            """;

        var trees = new[] { CSharpSyntaxTree.ParseText(partA), CSharpSyntaxTree.ParseText(partB) };
        var compilation = CSharpCompilation.Create("PartialConsumer", trees, GetFullMetadataReferences());
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new ProcessSourceGenerator());
        driver = driver.RunGenerators(compilation);

        var runResult = driver.GetRunResult();
        var generatedRegistry = runResult.GeneratedTrees
            .Single(t => t.FilePath.EndsWith("GeneratedProcessRegistry.g.cs", StringComparison.Ordinal))
            .GetText()
            .ToString();

        var occurrences = generatedRegistry.Split("orders.partial_saga", StringSplitOptions.None).Length - 1;
        occurrences.Should().Be(1, "partial classes must never duplicate registry.Register calls");
    }

    [Fact]
    public void SourceGenerator_WhenAttributeContainsQuotesBackslashesAndXmlSpecialChars_EscapesSafelyAndCompiles()
    {
        const string adversarialLiteralSource = """
            using System.Threading.Tasks;
            using EricksonLopez.Processes.Abstractions;
            using Microsoft.Extensions.DependencyInjection;

            namespace Sample;

            public sealed record AdvState(int V) : IProcessState;
            public sealed record AdvEvt(int V);

            [ProcessDefinition("billing\\invoice\"<v1>&prod", 1)]
            public sealed class AdversarialNameWorkflow :
                IProcess<AdvState>,
                IProcessHandler<AdvState, AdvEvt>
            {
                public ProcessType Type => ProcessType.From("billing\\invoice\"<v1>&prod");
                public ProcessVersion Version => ProcessVersion.Initial;

                public ValueTask<ProcessTransitionResult<AdvState>> HandleAsync(AdvState s, AdvEvt e, ProcessContext c) =>
                    ValueTask.FromResult(ProcessTransitionResult<AdvState>.Complete(s));
            }
            """;

        var compilation = CSharpCompilation.Create(
            "AdversarialLiteralConsumer",
            [CSharpSyntaxTree.ParseText(adversarialLiteralSource)],
            GetFullMetadataReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new ProcessSourceGenerator());
        _ = driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out var outputCompilation,
            out var generatorDiagnostics);

        generatorDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Should().BeEmpty();
        outputCompilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Should()
            .BeEmpty("special characters in ProcessDefinitionAttribute must be C#-literal and XML-comment escaped");
    }

    [Fact]
    public async Task Analyzer_WhenProcessUsesOnlyAdvanceWithoutTerminalPath_ReportsProc003()
    {
        const string deadEndAdvanceSource = """
            using System.Threading.Tasks;
            using EricksonLopez.Processes.Abstractions;

            namespace Sample;

            public sealed record DeadState(int Step) : IProcessState;
            public sealed record StepEvent(int Next);

            [ProcessDefinition("dead.end.advance", 1)]
            public sealed class DeadEndAdvanceWorkflow :
                IProcess<DeadState>,
                IProcessHandler<DeadState, StepEvent>
            {
                public ProcessType Type => ProcessType.From("dead.end.advance");
                public ProcessVersion Version => ProcessVersion.Initial;

                public ValueTask<ProcessTransitionResult<DeadState>> HandleAsync(
                    DeadState state,
                    StepEvent message,
                    ProcessContext context) =>
                    ValueTask.FromResult(ProcessTransitionResult<DeadState>.Advance(
                        state with { Step = message.Next }));
            }
            """;

        var compilation = CSharpCompilation.Create(
            "AnalyzerAdvanceTarget",
            [CSharpSyntaxTree.ParseText(deadEndAdvanceSource)],
            GetFullMetadataReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var withAnalyzers = compilation.WithAnalyzers(
            ImmutableArray.Create<DiagnosticAnalyzer>(new ProcessTransitionAnalyzer()));

        var diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync();
        diagnostics.Should().Contain(d => d.Id == ProcessTransitionAnalyzer.DiagnosticIdDeadEndState);
    }

    [Fact]
    public async Task Analyzer_WhenProcessUsesProcessStatusSuspendedWithoutTerminalPath_ReportsProc003()
    {
        const string deadEndSuspendedSource = """
            using System.Threading.Tasks;
            using EricksonLopez.Processes.Abstractions;

            namespace Sample;

            public sealed record DeadState(int Step) : IProcessState;
            public sealed record StepEvent(int Next);

            [ProcessDefinition("dead.end.suspended", 1)]
            public sealed class DeadEndSuspendedWorkflow :
                IProcess<DeadState>,
                IProcessHandler<DeadState, StepEvent>
            {
                public ProcessType Type => ProcessType.From("dead.end.suspended");
                public ProcessVersion Version => ProcessVersion.Initial;

                public ValueTask<ProcessTransitionResult<DeadState>> HandleAsync(
                    DeadState state,
                    StepEvent message,
                    ProcessContext context) =>
                    ValueTask.FromResult(new ProcessTransitionResult<DeadState>(
                        state with { Step = message.Next },
                        ProcessStatus.Suspended));
            }
            """;

        var compilation = CSharpCompilation.Create(
            "AnalyzerSuspendedTarget",
            [CSharpSyntaxTree.ParseText(deadEndSuspendedSource)],
            GetFullMetadataReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var withAnalyzers = compilation.WithAnalyzers(
            ImmutableArray.Create<DiagnosticAnalyzer>(new ProcessTransitionAnalyzer()));

        var diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync();
        diagnostics.Should().Contain(d => d.Id == ProcessTransitionAnalyzer.DiagnosticIdDeadEndState);
    }
}
