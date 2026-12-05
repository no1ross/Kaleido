using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Kaleido.Analyzers.Source.Design;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ProjectBoundaryAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor DependencyRule = new(
        DiagnosticIds.ProjectDependency,
        "Respect project ownership boundaries",
        "Project '{0}' uses '{1}' from forbidden assembly '{2}'",
        "Kaleido.Architecture",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor WireContractRule = new(
        DiagnosticIds.FoundationHttpContract,
        "HTTP wire contracts belong to the HTTP adapter",
        "HTTP wire contract '{0}' must not be declared in Kaleido foundation",
        "Kaleido.Architecture",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DependencyRule, WireContractRule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var owner = start.Compilation.AssemblyName;
            if (owner is not ("Kaleido" or "Kaleido.Process" or "Kaleido.Queryable" or
                "Kaleido.Eventing" or "Kaleido.Registry" or "Kaleido.Server" or
                "Kaleido.Http" or "Kaleido.Http.Server"))
            {
                return;
            }

            start.RegisterSyntaxNodeAction(node => AnalyzeReference(node, owner),
                SyntaxKind.IdentifierName, SyntaxKind.GenericName);
            if (owner == "Kaleido")
            {
                start.RegisterSymbolAction(AnalyzeFoundationContract, SymbolKind.NamedType);
            }
        });
    }

    private static void AnalyzeReference(SyntaxNodeAnalysisContext context, string owner)
    {
        var name = (SimpleNameSyntax)context.Node;
        if (name.Ancestors().Any(ancestor => ancestor is UsingDirectiveSyntax))
        {
            return;
        }

        var symbol = context.SemanticModel.GetAliasInfo(name, context.CancellationToken)?.Target
            ?? context.SemanticModel.GetSymbolInfo(name, context.CancellationToken).Symbol;
        if (symbol is null or INamespaceSymbol)
        {
            return;
        }

        var dependency = symbol.ContainingAssembly?.Name;
        var ns = symbol.ContainingNamespace?.ToDisplayString() ?? string.Empty;
        if (dependency is null || !IsForbidden(owner, dependency, ns))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(DependencyRule, name.GetLocation(),
            owner, symbol.ToDisplayString(), dependency));
    }

    private static bool IsForbidden(string owner, string dependency, string ns)
    {
        if (owner == dependency)
        {
            return false;
        }

        if (owner == "Kaleido" && (InNamespace(ns, "Microsoft.AspNetCore") ||
            InNamespace(ns, "System.Net.Http") || InNamespace(ns, "Microsoft.EntityFrameworkCore") ||
            InNamespace(ns, "Microsoft.Data.Sqlite") || InNamespace(ns, "System.Data.SQLite")))
        {
            return true;
        }

        if (owner == "Kaleido.Process" && InNamespace(ns, "System.Text.Json"))
        {
            return true;
        }

        if (owner == "Kaleido.Http" && dependency == "Kaleido")
        {
            return true;
        }

        if (!dependency.StartsWith("Kaleido.", StringComparison.Ordinal))
        {
            return false;
        }

        return owner switch
        {
            "Kaleido" => true,
            "Kaleido.Eventing" or "Kaleido.Server" => dependency != "Kaleido",
            "Kaleido.Registry" => dependency is not ("Kaleido" or "Kaleido.Contracts"),
            "Kaleido.Process" or "Kaleido.Queryable" =>
                dependency is not ("Kaleido" or "Kaleido.Contracts" or "Kaleido.Eventing" or "Kaleido.Registry"),
            "Kaleido.Http" => true,
            "Kaleido.Http.Server" => dependency is not ("Kaleido" or "Kaleido.Server" or "Kaleido.Http"),
            _ => false
        };
    }

    private static bool InNamespace(string ns, string prefix) =>
        ns == prefix || ns.StartsWith(prefix + ".", StringComparison.Ordinal);

    private static void AnalyzeFoundationContract(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.IsImplicitlyDeclared || type.DeclaringSyntaxReferences.IsEmpty)
        {
            return;
        }

        var name = type.Name;
        var ns = type.ContainingNamespace.ToDisplayString();
        if (!InNamespace(ns, "Kaleido.Http") &&
            name is not ("KaleidoError" or "KaleidoErrorCodes" or "KaleidoErrorResponse") &&
            !(name.StartsWith("Http", StringComparison.Ordinal) && name.EndsWith("Response", StringComparison.Ordinal)))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(WireContractRule,
            type.Locations.First(location => location.IsInSource), name));
    }
}
