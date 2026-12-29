// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace EricksonLopez.Processes.Generator;

/// <summary>
/// Generates compile-time static registration and metadata tables for discovered Process and Saga definitions.
/// </summary>
/// <remarks>
/// Discovers concrete, non-abstract, non-generic classes annotated with <c>ProcessDefinitionAttribute</c> or
/// <c>SagaDefinitionAttribute</c> and emits <c>GeneratedProcessRegistry</c> (plus
/// <c>GeneratedProcessRegistryExtensions</c> when <c>IServiceCollection</c> is referenced in the compilation).
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class ProcessSourceGenerator : IIncrementalGenerator
{
    private const string ProcessDefinitionMetadataName = "EricksonLopez.Processes.Abstractions.ProcessDefinitionAttribute";
    private const string SagaDefinitionMetadataName = "EricksonLopez.Processes.Abstractions.SagaDefinitionAttribute";
    private const string ServiceCollectionMetadataName = "Microsoft.Extensions.DependencyInjection.IServiceCollection";

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var processDefinitions = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                ProcessDefinitionMetadataName,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (attrContext, _) => ExtractProcessInfoFromAttribute(attrContext))
            .Where(static info => info is not null);

        var sagaDefinitions = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                SagaDefinitionMetadataName,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (attrContext, _) => ExtractProcessInfoFromAttribute(attrContext))
            .Where(static info => info is not null);

        var hasDiAbstractions = context.CompilationProvider
            .Select(static (compilation, _) => compilation.GetTypeByMetadataName(ServiceCollectionMetadataName) is not null);

        var combined = processDefinitions.Collect()
            .Combine(sagaDefinitions.Collect())
            .Combine(hasDiAbstractions);

        context.RegisterSourceOutput(combined, static (spc, payload) =>
        {
            var ((procs, sagas), emitDiExtensions) = payload;
            if (procs.IsEmpty && sagas.IsEmpty)
            {
                return;
            }

            var deduplicated = DeduplicateAndOrder(procs, sagas);
            if (deduplicated.Length == 0)
            {
                return;
            }

            GenerateRegistrationMetadata(spc, deduplicated);
            if (emitDiExtensions)
            {
                GenerateDependencyInjectionExtension(spc, deduplicated);
            }
        });
    }

    private static ProcessModel? ExtractProcessInfoFromAttribute(GeneratorAttributeSyntaxContext context)
    {
        if (context.TargetSymbol is not INamedTypeSymbol classSymbol ||
            classSymbol.TypeKind != TypeKind.Class ||
            classSymbol.IsAbstract ||
            classSymbol.IsGenericType)
        {
            return null;
        }

        if (context.Attributes.IsEmpty)
        {
            return null;
        }

        var symbolKey = classSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var location = context.TargetNode.GetLocation();
        var filePath = location.SourceTree?.FilePath ?? string.Empty;
        var spanStart = location.SourceSpan.Start;

        return CreateModelFromAttribute(symbolKey, filePath, spanStart, classSymbol.Name, context.Attributes[0]);
    }

    private static ProcessModel CreateModelFromAttribute(
        string symbolKey,
        string filePath,
        int spanStart,
        string defaultName,
        AttributeData attributeData)
    {
        var processType = defaultName;
        var version = 1;

        if (attributeData.ConstructorArguments.Length > 0 &&
            attributeData.ConstructorArguments[0].Value is string pt &&
            !string.IsNullOrWhiteSpace(pt))
        {
            processType = pt;
        }

        if (attributeData.ConstructorArguments.Length > 1 &&
            attributeData.ConstructorArguments[1].Value is int v)
        {
            version = v;
        }

        return new ProcessModel(symbolKey, filePath, spanStart, processType, version);
    }

    private static ImmutableArray<ProcessModel> DeduplicateAndOrder(
        ImmutableArray<ProcessModel?> procs,
        ImmutableArray<ProcessModel?> sagas)
    {
        var list = new List<ProcessModel>(procs.Length + sagas.Length);
        var seenSymbols = new HashSet<string>(StringComparer.Ordinal);

        foreach (var item in procs)
        {
            if (item is { } model && seenSymbols.Add(model.SymbolKey))
            {
                list.Add(model);
            }
        }

        foreach (var item in sagas)
        {
            if (item is { } model && seenSymbols.Add(model.SymbolKey))
            {
                list.Add(model);
            }
        }

        list.Sort(static (a, b) =>
        {
            var pathComparison = string.CompareOrdinal(a.FilePath, b.FilePath);
            if (pathComparison != 0)
            {
                return pathComparison;
            }

            var spanComparison = a.SpanStart.CompareTo(b.SpanStart);
            return spanComparison != 0 ? spanComparison : string.CompareOrdinal(a.SymbolKey, b.SymbolKey);
        });

        return list.ToImmutableArray();
    }

    private static void GenerateRegistrationMetadata(SourceProductionContext context, ImmutableArray<ProcessModel> processes)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine();
        sb.AppendLine("namespace EricksonLopez.Processes.Generated;");
        sb.AppendLine();
        sb.AppendLine("/// <summary>");
        sb.AppendLine("/// Provides generated compile-time registration metadata and helpers for discovered processes and sagas.");
        sb.AppendLine("/// </summary>");
        sb.AppendLine("public static class GeneratedProcessRegistry");
        sb.AppendLine("{");
        sb.AppendLine("    /// <summary>");
        sb.AppendLine("    /// Populates the process registry with all discovered process definitions at compile time.");
        sb.AppendLine("    /// </summary>");
        sb.AppendLine("    /// <param name=\"registry\">The <see cref=\"global::EricksonLopez.Processes.ProcessRegistry\"/> to populate.</param>");
        sb.AppendLine("    /// <exception cref=\"global::System.ArgumentNullException\"><paramref name=\"registry\"/> is <see langword=\"null\"/>.</exception>");
        sb.AppendLine("    public static void RegisterDiscoveredProcesses(global::EricksonLopez.Processes.ProcessRegistry registry)");
        sb.AppendLine("    {");
        sb.AppendLine("        if (registry is null) throw new global::System.ArgumentNullException(nameof(registry));");
        sb.AppendLine();

        foreach (var proc in processes)
        {
            var escapedLiteral = SymbolDisplay.FormatLiteral(proc.ProcessType, quote: true);
            sb.AppendLine("        registry.Register(");
            sb.AppendLine($"            global::EricksonLopez.Processes.Abstractions.ProcessType.From({escapedLiteral}),");
            sb.AppendLine($"            global::EricksonLopez.Processes.Abstractions.ProcessVersion.From({proc.Version}));");
        }

        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    /// <summary>");
        sb.AppendLine("    /// Creates and populates a new process registry with all discovered process definitions.");
        sb.AppendLine("    /// </summary>");
        sb.AppendLine("    /// <returns>A populated <see cref=\"global::EricksonLopez.Processes.ProcessRegistry\"/> instance.</returns>");
        sb.AppendLine("    public static global::EricksonLopez.Processes.ProcessRegistry CreateRegistry()");
        sb.AppendLine("    {");
        sb.AppendLine("        var registry = new global::EricksonLopez.Processes.ProcessRegistry();");
        sb.AppendLine("        RegisterDiscoveredProcesses(registry);");
        sb.AppendLine("        return registry;");
        sb.AppendLine("    }");
        sb.AppendLine("}");

        context.AddSource("GeneratedProcessRegistry.g.cs", SourceText.From(sb.ToString(), Encoding.UTF8));
    }

    private static void GenerateDependencyInjectionExtension(SourceProductionContext context, ImmutableArray<ProcessModel> processes)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine();
        sb.AppendLine("namespace EricksonLopez.Processes.Generated;");
        sb.AppendLine();
        sb.AppendLine("/// <summary>");
        sb.AppendLine("/// Provides generated compile-time dependency injection extension methods for <c>EricksonLopez.Processes</c>.");
        sb.AppendLine("/// </summary>");
        sb.AppendLine("/// <remarks>");
        sb.AppendLine("/// Enables zero-reflection, Native AOT-safe registration of all compile-time discovered process definitions.");
        sb.AppendLine("/// </remarks>");
        sb.AppendLine("public static class GeneratedProcessRegistryExtensions");
        sb.AppendLine("{");
        sb.AppendLine("    /// <summary>");
        sb.AppendLine("    /// Registers all compile-time discovered process and saga definitions into the process registry.");
        sb.AppendLine("    /// </summary>");
        sb.AppendLine("    /// <remarks>");
        sb.AppendLine("    /// <para>");
        sb.AppendLine("    /// Call this method during application startup to populate <see cref=\"global::EricksonLopez.Processes.IProcessRegistry\"/>");
        sb.AppendLine("    /// as a singleton without runtime reflection.");
        sb.AppendLine("    /// </para>");
        sb.AppendLine($"    /// <para>Registers {processes.Length} compile-time discovered process definition(s):</para>");
        sb.AppendLine("    /// <list type=\"bullet\">");
        foreach (var proc in processes)
        {
            sb.AppendLine($"    /// <item><description><c>{EscapeXml(proc.ProcessType)}</c> (v{proc.Version})</description></item>");
        }
        sb.AppendLine("    /// </list>");
        sb.AppendLine("    /// </remarks>");
        sb.AppendLine("    /// <param name=\"services\">The <see cref=\"global::Microsoft.Extensions.DependencyInjection.IServiceCollection\"/> to configure.</param>");
        sb.AppendLine("    /// <returns>The same <see cref=\"global::Microsoft.Extensions.DependencyInjection.IServiceCollection\"/> instance for method chaining.</returns>");
        sb.AppendLine("    /// <exception cref=\"global::System.ArgumentNullException\"><paramref name=\"services\"/> is <see langword=\"null\"/>.</exception>");
        sb.AppendLine("    public static global::Microsoft.Extensions.DependencyInjection.IServiceCollection AddGeneratedProcesses(");
        sb.AppendLine("        this global::Microsoft.Extensions.DependencyInjection.IServiceCollection services)");
        sb.AppendLine("    {");
        sb.AppendLine("        global::System.ArgumentNullException.ThrowIfNull(services);");
        sb.AppendLine();
        sb.AppendLine("        global::Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<global::EricksonLopez.Processes.ProcessRegistry>(services, static _ =>");
        sb.AppendLine("        {");
        sb.AppendLine("            var registry = new global::EricksonLopez.Processes.ProcessRegistry();");
        sb.AppendLine("            GeneratedProcessRegistry.RegisterDiscoveredProcesses(registry);");
        sb.AppendLine("            return registry;");
        sb.AppendLine("        });");
        sb.AppendLine();
        sb.AppendLine("        global::Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<global::EricksonLopez.Processes.IProcessRegistry>(");
        sb.AppendLine("            services,");
        sb.AppendLine("            static sp => global::Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<global::EricksonLopez.Processes.ProcessRegistry>(sp));");
        sb.AppendLine();
        sb.AppendLine("        return services;");
        sb.AppendLine("    }");
        sb.AppendLine("}");

        context.AddSource("GeneratedProcessRegistryExtensions.g.cs", SourceText.From(sb.ToString(), Encoding.UTF8));
    }

    private static string EscapeXml(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '&':
                    sb.Append("&amp;");
                    break;
                case '<':
                    sb.Append("&lt;");
                    break;
                case '>':
                    sb.Append("&gt;");
                    break;
                case '"':
                    sb.Append("&quot;");
                    break;
                case '\'':
                    sb.Append("&apos;");
                    break;
                case '\r':
                    sb.Append("&#13;");
                    break;
                case '\n':
                    sb.Append("&#10;");
                    break;
                default:
                    sb.Append(ch);
                    break;
            }
        }

        return sb.ToString();
    }

    private readonly record struct ProcessModel(
        string SymbolKey,
        string FilePath,
        int SpanStart,
        string ProcessType,
        int Version);
}
