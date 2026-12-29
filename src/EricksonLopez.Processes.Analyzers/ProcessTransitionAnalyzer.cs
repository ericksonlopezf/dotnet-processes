// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace EricksonLopez.Processes.Analyzers;

/// <summary>
/// Provides a Roslyn diagnostic analyzer that validates process manager definitions and state machine consistency.
/// </summary>
/// <remarks>
/// Inspects concrete non-abstract classes decorated with <c>ProcessDefinitionAttribute</c> or
/// <c>SagaDefinitionAttribute</c> and reports <c>PROC001</c> (missing handler), <c>PROC002</c> (missing saga
/// compensation logic), and <c>PROC003</c> (non-terminal transitions without a reachable terminal transition).
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ProcessTransitionAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// Gets the diagnostic identifier for missing initial state configuration.
    /// </summary>
    public const string DiagnosticIdMissingInitialState = "PROC001";

    /// <summary>
    /// Gets the diagnostic identifier for unhandled process transition compensation.
    /// </summary>
    public const string DiagnosticIdMissingCompensation = "PROC002";

    /// <summary>
    /// Gets the diagnostic identifier for dead-end non-terminal states or unreachable terminal state transitions.
    /// </summary>
    public const string DiagnosticIdDeadEndState = "PROC003";

    private static readonly DiagnosticDescriptor MissingInitialStateRule = new(
        DiagnosticIdMissingInitialState,
        "Process definition missing initial state handler",
        "Process '{0}' does not configure an initial state transition handler",
        "Design",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Every process manager definition must define an initial state handler to initiate the saga lifecycle.",
        helpLinkUri: "https://github.com/ericksonlopezf/dotnet-processes/blob/main/docs/analyzers.md#proc001");

    private static readonly DiagnosticDescriptor MissingCompensationRule = new(
        DiagnosticIdMissingCompensation,
        "Saga definition missing compensation logic",
        "Saga '{0}' does not implement ICompensationHandler or declare compensation logic",
        "Reliability",
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "Compensating actions are recommended for all saga definitions to ensure fault tolerance.",
        helpLinkUri: "https://github.com/ericksonlopezf/dotnet-processes/blob/main/docs/analyzers.md#proc002");

    private static readonly DiagnosticDescriptor DeadEndStateRule = new(
        DiagnosticIdDeadEndState,
        "Process definition contains dead-end or unreachable terminal state",
        "Process '{0}' defines non-terminal state transitions without a reachable terminal transition (Complete, Fail, or Compensated)",
        "Design",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Process state machines that transition into non-terminal states (Running, Suspended, Compensating) must provide at least one reachable path to a terminal state (Completed, Failed, or Compensated).",
        helpLinkUri: "https://github.com/ericksonlopezf/dotnet-processes/blob/main/docs/analyzers.md#proc003");

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(MissingInitialStateRule, MissingCompensationRule, DeadEndStateRule);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterSymbolAction(AnalyzeNamedType, SymbolKind.NamedType);
    }

    private static void AnalyzeNamedType(SymbolAnalysisContext context)
    {
        var namedType = (INamedTypeSymbol)context.Symbol;
        if (namedType.TypeKind != TypeKind.Class || namedType.IsAbstract)
        {
            return;
        }

        var isSaga = namedType.GetAttributes().Any(static a =>
            a.AttributeClass is
            {
                Name: "SagaDefinitionAttribute" or "SagaDefinition"
            });

        var isProcess = isSaga || namedType.GetAttributes().Any(static a =>
            a.AttributeClass is
            {
                Name: "ProcessDefinitionAttribute" or "ProcessDefinition"
            });

        if (!isProcess)
        {
            return;
        }

        var hasHandler = namedType.AllInterfaces.Any(static i => i.Name.StartsWith("IProcessHandler", StringComparison.Ordinal)) ||
            namedType.GetMembers()
            .OfType<IMethodSymbol>()
            .Any(static method => method.GetAttributes().Any(static attr =>
                attr.AttributeClass is { Name: "ProcessHandlerAttribute" or "ProcessHandler" }));

        if (!hasHandler)
        {
            var diagnostic = Diagnostic.Create(
                MissingInitialStateRule,
                namedType.Locations[0],
                namedType.Name);

            context.ReportDiagnostic(diagnostic);
            return;
        }

        if (isSaga)
        {
            var hasCompensation = namedType.AllInterfaces.Any(static i => i.Name.StartsWith("ICompensationHandler", StringComparison.Ordinal)) ||
                namedType.GetMembers().OfType<IMethodSymbol>().Any(static m =>
                    m.Name is "CompensateAsync" or "Compensate" ||
                    m.GetAttributes().Any(static a => a.AttributeClass?.Name is "CompensationHandlerAttribute" or "CompensationHandler" or "CompensateAttribute" or "Compensate"));

            if (!hasCompensation)
            {
                var diagnostic = Diagnostic.Create(
                    MissingCompensationRule,
                    namedType.Locations[0],
                    namedType.Name);

                context.ReportDiagnostic(diagnostic);
            }
        }

        AnalyzeReachabilityAndDeadEndStates(context, namedType);
    }

    private static void AnalyzeReachabilityAndDeadEndStates(SymbolAnalysisContext context, INamedTypeSymbol namedType)
    {
        var hasNonTerminalTransition = false;
        var hasTerminalTransition = false;

        foreach (var syntaxRef in namedType.DeclaringSyntaxReferences)
        {
            var syntaxNode = syntaxRef.GetSyntax(context.CancellationToken);

            foreach (var invocation in syntaxNode.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                ClassifyTransitionInvocation(
                    invocation,
                    ref hasNonTerminalTransition,
                    ref hasTerminalTransition);
            }

            foreach (var memberAccess in syntaxNode.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
            {
                var expressionText = memberAccess.Expression.ToString();
                if (!IsProcessStatusTypeReference(expressionText))
                {
                    continue;
                }

                ClassifyProcessStatusName(
                    memberAccess.Name.Identifier.ValueText,
                    ref hasNonTerminalTransition,
                    ref hasTerminalTransition);
            }
        }

        if (hasNonTerminalTransition && !hasTerminalTransition)
        {
            var diagnostic = Diagnostic.Create(
                DeadEndStateRule,
                namedType.Locations[0],
                namedType.Name);

            context.ReportDiagnostic(diagnostic);
        }
    }

    private static void ClassifyTransitionInvocation(
        InvocationExpressionSyntax invocation,
        ref bool hasNonTerminalTransition,
        ref bool hasTerminalTransition)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax memberAccess)
        {
            return;
        }

        var expressionText = memberAccess.Expression.ToString();
        if (!expressionText.Contains("ProcessTransitionResult", StringComparison.Ordinal))
        {
            return;
        }

        var methodName = memberAccess.Name.Identifier.ValueText;
        if (methodName == "Advance")
        {
            if (TryClassifyStatusArgument(invocation.ArgumentList, ref hasNonTerminalTransition, ref hasTerminalTransition))
            {
                return;
            }

            hasNonTerminalTransition = true;
        }
        else if (methodName is "Continue" or "Suspend" or "Compensate")
        {
            hasNonTerminalTransition = true;
        }
        else if (methodName is "Complete" or "Fail" or "Compensated")
        {
            hasTerminalTransition = true;
        }
    }

    private static bool TryClassifyStatusArgument(
        ArgumentListSyntax argumentList,
        ref bool hasNonTerminalTransition,
        ref bool hasTerminalTransition)
    {
        foreach (var arg in argumentList.Arguments)
        {
            string? candidateStatus = arg.Expression switch
            {
                MemberAccessExpressionSyntax ma when IsProcessStatusTypeReference(ma.Expression.ToString())
                    => ma.Name.Identifier.ValueText,
                IdentifierNameSyntax id => id.Identifier.ValueText,
                _ => null
            };

            if (candidateStatus is not null &&
                TryClassifyProcessStatus(candidateStatus, ref hasNonTerminalTransition, ref hasTerminalTransition))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsProcessStatusTypeReference(string expressionText) =>
        expressionText == "ProcessStatus" ||
        expressionText.EndsWith(".ProcessStatus", StringComparison.Ordinal);

    private static void ClassifyProcessStatusName(
        string statusName,
        ref bool hasNonTerminalTransition,
        ref bool hasTerminalTransition)
    {
        _ = TryClassifyProcessStatus(statusName, ref hasNonTerminalTransition, ref hasTerminalTransition);
    }

    private static bool TryClassifyProcessStatus(
        string statusName,
        ref bool hasNonTerminalTransition,
        ref bool hasTerminalTransition)
    {
        if (statusName is "Running" or "Suspended" or "Compensating" or "Initialized")
        {
            hasNonTerminalTransition = true;
            return true;
        }

        if (statusName is "Completed" or "Failed" or "Compensated")
        {
            hasTerminalTransition = true;
            return true;
        }

        return false;
    }
}
