using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Kaleido.Analyzers.Shared;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Kaleido.Analyzers.Testing.Fixtures;

/// <summary>
/// KAL1003 — the fixture's file location mirrors the SUT's location:
/// src/{...}/{Project}/{path}/Sut.cs — tests/{...}/{TestProject}/{path}/SutTests.cs.
/// A project's folder is named after its assembly, with or without the assembly's first segment
/// (src/Transports/Transport.AspNet for Kaleido.Transport.AspNet, tests/Transports/Transport.AspNet.UnitTests for its tests), and may
/// sit in a family folder (#581).
/// Scoped to unit-test assemblies (*.UnitTests, FixtureConventions.IsUnitTestAssembly). A SUT in a referenced
/// assembly (every src/ project, for a unit-test project) has no syntax in the
/// compilation: its file is found among the src/ paths tests/Directory.Build.props
/// passes as AdditionalFiles, by its convention name (#405). Generic twins use the
/// arity convention (XOfT.cs / XOfTTests.cs, #404).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FixtureStructureMirrorAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor Rule =
        new(
            DiagnosticIds.FixtureStructureMirror,
            "Test fixture location must mirror the subject under test",
            "Test fixture '{0}' must live at '{1}' (mirroring SUT path '{2}')",
            "Kaleido.Tests",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(AnalyzeType, SymbolKind.NamedType);
    }

    private static void AnalyzeType(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;

        if (!FixtureConventions.IsUnitTestAssembly(context.Compilation) ||
            !FixtureConventions.IsFixture(type))
        {
            return;
        }

        var sut =
            FixtureConventions.ResolveSut(
                context.Compilation,
                type.Name,
                context.CancellationToken);

        if (sut is null)
        {
            return;
        }

        var fixturePath = type.Locations[0].SourceTree?.FilePath;

        var sutPath = SutPath(context, sut);

        if (fixturePath is null || sutPath is null)
        {
            return;
        }

        var fixtureRel = RelativeAfterRoot(fixturePath, "tests");
        var sutRel = RelativeAfterRoot(sutPath, "src");

        if (fixtureRel is null || sutRel is null)
        {
            return;
        }

        // Strip the path up to the project's folder, then compare directory + file name
        var fixtureDir = Path.GetDirectoryName(InProject(fixtureRel, context.Compilation.AssemblyName));
        var sutDir = Path.GetDirectoryName(InProject(sutRel, sut.ContainingAssembly.Name));
        var expectedFile = TypeBehavior.ConventionName(sut) + "Tests.cs";

        if (!string.Equals(fixtureDir, sutDir, System.StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(
                Path.GetFileName(fixturePath),
                expectedFile,
                System.StringComparison.OrdinalIgnoreCase))
        {
            context.ReportDiagnostic(
                Diagnostic.Create(
                    Rule,
                    type.Locations[0],
                    type.Name,
                    string.IsNullOrEmpty(sutDir) ? expectedFile : sutDir + Path.DirectorySeparatorChar + expectedFile,
                    sutRel));
        }
    }

    private static string? SutPath(SymbolAnalysisContext context, INamedTypeSymbol sut)
    {
        var declared = sut.DeclaringSyntaxReferences.FirstOrDefault()?.SyntaxTree.FilePath;

        if (declared is not null)
        {
            return declared;
        }

        var separator = Path.DirectorySeparatorChar;
        var assemblyName = sut.ContainingAssembly.Name;
        var fileName = TypeBehavior.ConventionName(sut) + ".cs";

        var candidates =
            context.Options.AdditionalFiles
                .Select(f => f.Path.Replace('/', separator))
                .Where(p =>
                    string.Equals(Path.GetFileName(p), fileName, System.StringComparison.OrdinalIgnoreCase) &&
                    RelativeAfterRoot(p, "src") is { } rel &&
                    ProjectFolderIndex(rel, assemblyName) >= 0)
                .ToList();

        if (candidates.Count <= 1)
        {
            return candidates.FirstOrDefault();
        }

        // The same file name in several folders: the one whose folder matches the namespace.
        var ns = sut.ContainingNamespace.ToDisplayString();
        var folder = ns.StartsWith(assemblyName + ".", System.StringComparison.Ordinal)
            ? ns.Substring(assemblyName.Length + 1).Replace('.', separator)
            : string.Empty;

        return candidates.FirstOrDefault(p =>
                string.Equals(
                    Path.GetDirectoryName(InProject(RelativeAfterRoot(p, "src") ?? p, assemblyName)),
                    folder,
                    System.StringComparison.OrdinalIgnoreCase))
            ?? candidates[0];
    }

    /// <summary>
    /// The path inside the project's folder: after the last folder named after the assembly (its full name,
    /// or without its first segment); after the first segment when no folder is (the flat layout).
    /// </summary>
    private static string InProject(string relativePath, string? assemblyName)
    {
        var index = ProjectFolderIndex(relativePath, assemblyName);
        var segments = relativePath.Split(Path.DirectorySeparatorChar);

        return index < 0
            ? DropFirstSegment(relativePath)
            : string.Join(Path.DirectorySeparatorChar.ToString(), segments.Skip(index + 1));
    }

    /// <summary>The index of the project folder, including a temporary .Next assembly name; -1 when none is.</summary>
    private static int ProjectFolderIndex(string relativePath, string? assemblyName)
    {
        if (assemblyName is not { Length: > 0 })
        {
            return -1;
        }

        var segments = relativePath.Split(Path.DirectorySeparatorChar);
        var index = FolderIndex(segments, assemblyName);
        if (index >= 0)
        {
            return index;
        }

        var finalFolder = FinalFolderName(assemblyName);
        if (finalFolder is not null)
        {
            index = FolderIndex(segments, finalFolder);
            if (index >= 0)
            {
                return index;
            }
        }

        var dot = assemblyName.IndexOf('.');
        var shortName = dot > 0 ? assemblyName.Substring(dot + 1) : null;
        return shortName is not null && !string.Equals(shortName, "UnitTests", System.StringComparison.Ordinal)
            ? FolderIndex(segments, shortName)
            : -1;
    }

    private static string? FinalFolderName(string assemblyName)
    {
        if (assemblyName.EndsWith(".Next.UnitTests", System.StringComparison.Ordinal))
        {
            return assemblyName.Substring(0, assemblyName.Length - ".Next.UnitTests".Length) + ".UnitTests";
        }

        return assemblyName.EndsWith(".Next", System.StringComparison.Ordinal)
            ? assemblyName.Substring(0, assemblyName.Length - ".Next".Length)
            : null;
    }

    private static int FolderIndex(string[] segments, string folder)
    {
        // Folders only: the last segment is the file.
        for (var i = segments.Length - 2; i >= 0; i--)
        {
            if (string.Equals(segments[i], folder, System.StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Returns the path after the first {root}/{anything}/ segment pair.</summary>
    private static string? RelativeAfterRoot(string path, string rootName)
    {
        var normalized = path.Replace('/', Path.DirectorySeparatorChar);
        var marker =
            Path.DirectorySeparatorChar + rootName + Path.DirectorySeparatorChar;
        var index =
            normalized.LastIndexOf(marker, System.StringComparison.OrdinalIgnoreCase);

        return index < 0 ? null : normalized.Substring(index + marker.Length);
    }

    private static string DropFirstSegment(string relativePath)
    {
        var index = relativePath.IndexOf(Path.DirectorySeparatorChar);
        return index < 0 ? relativePath : relativePath.Substring(index + 1);
    }
}
