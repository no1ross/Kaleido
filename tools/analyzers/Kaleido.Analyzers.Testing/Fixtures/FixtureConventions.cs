using System.Linq;
using Kaleido.Analyzers.Shared;
using Microsoft.CodeAnalysis;

namespace Kaleido.Analyzers.Testing.Fixtures;

internal static class FixtureConventions
{
    public const string TestsSuffix = "Tests";

    /// <summary>
    /// True when the assembly being compiled ends with ".UnitTests".
    /// Functional, integration, and analyzer-harness test projects are excluded
    /// from SUT-naming rules — they are scenario-scoped, not SUT-scoped.
    /// </summary>
    public static bool IsUnitTestAssembly(Compilation compilation) =>
        compilation.AssemblyName?.EndsWith(".UnitTests", System.StringComparison.Ordinal) == true;

    /// <summary>
    /// A top-level class containing at least one [Fact]/[Theory] method.
    /// </summary>
    public static bool IsFixture(INamedTypeSymbol type) =>
        type.TypeKind == TypeKind.Class &&
        type.ContainingType is null &&
        type.GetMembers()
            .OfType<IMethodSymbol>()
            .Any(m =>
                m.MethodKind == MethodKind.Ordinary &&
                m.GetAttributes().Any(a =>
                    a.AttributeClass?.ToDisplayString() is
                        "Xunit.FactAttribute" or "Xunit.TheoryAttribute"));

    /// <summary>
    /// Resolves a fixture's name prefix ({Sut}Tests → {Sut}) to a type in the
    /// compilation or its references. References are searched with the
    /// source assembly the unit-test assembly is named after first, and only
    /// types accessible to the fixture's assembly match. Returns null when the
    /// fixture isn't named with the Tests suffix or no type matches the prefix.
    /// Generic twins follow the arity convention (#404): XOfTTests is X with
    /// one type parameter, XOfT2Tests with two, and a plain XTests is the
    /// lowest-arity X.
    /// </summary>
    public static INamedTypeSymbol? ResolveSut(
        Compilation compilation,
        string fixtureName,
        System.Threading.CancellationToken cancellationToken)
    {
        if (!fixtureName.EndsWith(TestsSuffix, System.StringComparison.Ordinal))
        {
            return null;
        }

        var prefix = fixtureName.Substring(0, fixtureName.Length - TestsSuffix.Length);

        if (prefix.Length == 0)
        {
            return null;
        }

        return Resolve(compilation, prefix, arity: null, cancellationToken) ??
            (TypeBehavior.ParseConventionName(prefix) is (var name, { } arity) && name != prefix
                ? Resolve(compilation, name, arity, cancellationToken)
                : null);
    }

    private static INamedTypeSymbol? Resolve(
        Compilation compilation,
        string name,
        int? arity,
        System.Threading.CancellationToken cancellationToken)
    {
        var sourceHit =
            compilation
                .GetSymbolsWithName(name, SymbolFilter.Type, cancellationToken)
                .OfType<INamedTypeSymbol>()
                .Where(s => s.TypeKind != TypeKind.Error && (arity is null || s.Arity == arity))
                .OrderBy(s => s.Arity)
                .FirstOrDefault();

        if (sourceHit is not null)
        {
            return sourceHit;
        }

        var sourceAssemblyName = SourceAssemblyName(compilation);

        var assemblies =
            compilation.References
                .Select(compilation.GetAssemblyOrModuleSymbol)
                .OfType<IAssemblySymbol>()
                .OrderBy(a => a.Name == sourceAssemblyName ? 0 : 1);

        foreach (var assembly in assemblies)
        {
            var hit = FindType(compilation, assembly.GlobalNamespace, name, arity);

            if (hit is not null)
            {
                return hit;
            }
        }

        return null;
    }

    /// <summary>
    /// The source assembly a unit-test assembly is named after
    /// (Kaleido.Transport.Contracts.UnitTests → Kaleido.Transport.Contracts); null for any other assembly.
    /// </summary>
    private static string? SourceAssemblyName(Compilation compilation) =>
        IsUnitTestAssembly(compilation)
            ? compilation.AssemblyName!.Substring(0, compilation.AssemblyName.Length - ".UnitTests".Length)
            : null;

    /// <summary>
    /// True when the type inherits SutFixture or SutFixture&lt;TSut&gt;
    /// anywhere in its base chain (matched by metadata name, any namespace).
    /// </summary>
    public static bool InheritsSutFixture(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.Name == "SutFixture")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns the TSut type argument when the type inherits SutFixture&lt;TSut&gt;
    /// anywhere in its base chain (matched by metadata name, any namespace).
    /// </summary>
    public static INamedTypeSymbol? GetSutFixtureSut(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.Name == "SutFixture" &&
                current.TypeArguments.Length == 1 &&
                current.TypeArguments[0] is INamedTypeSymbol sut)
            {
                return sut;
            }
        }

        return null;
    }

    /// <summary>
    /// KAL1011 only: true when constructing the type in a fixture would be using a real collaborator -
    /// a public or internal, non-static, non-abstract class with an ordinary method that implements a Kaleido
    /// interface (a service, by symbol - #465). DTOs, records,
    /// exceptions, attributes, and [ExcludeFromCodeCoverage] types are exempt: new-ing those in a
    /// fixture is arrangement (domain data the SUT consumes), not a collaborator violation. Which types
    /// need their own fixture is decided by behavior instead (TypeBehavior, KAL1009).
    /// </summary>
    public static bool IsCollaboratorCandidate(INamedTypeSymbol type)
    {
        // CanBeReferencedByName: compiler-generated types (e.g. <PrivateImplementationDetails>)
        // read from a compiled reference are not flagged IsImplicitlyDeclared.
        if (type.TypeKind != TypeKind.Class ||
            type.IsAbstract ||
            type.IsStatic ||
            type.IsImplicitlyDeclared ||
            !type.CanBeReferencedByName ||
            type.IsRecord ||
            type.ContainingType is not null ||
            type.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal))
        {
            return false;
        }

        if (InheritsFrom(type, "System.Exception") ||
            InheritsFrom(type, "System.Attribute"))
        {
            return false;
        }

        // A collaborator implements a Kaleido service interface (#465): data - options, requests,
        // responses, metadata - does not, whatever its name says.
        if (!type.AllInterfaces.Any(IsKaleidoInterface))
        {
            return false;
        }

        if (type.GetAttributes().Any(a =>
                a.AttributeClass?.ToDisplayString() ==
                "System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverageAttribute"))
        {
            return false;
        }

        return type.GetMembers()
            .OfType<IMethodSymbol>()
            .Any(m =>
                m.MethodKind == MethodKind.Ordinary &&
                !m.IsImplicitlyDeclared);
    }

    private static bool IsKaleidoInterface(INamedTypeSymbol type) =>
        type.ContainingNamespace.ToDisplayString() is { } ns &&
        (ns == "Kaleido" || ns.StartsWith("Kaleido.", System.StringComparison.Ordinal));

    private static bool InheritsFrom(INamedTypeSymbol type, string baseTypeName)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() == baseTypeName)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>All named types in a namespace, recursively.</summary>
    public static System.Collections.Generic.IEnumerable<INamedTypeSymbol> EnumerateTypes(
        INamespaceSymbol ns)
    {
        foreach (var member in ns.GetTypeMembers())
        {
            yield return member;
        }

        foreach (var child in ns.GetNamespaceMembers())
        {
            foreach (var member in EnumerateTypes(child))
            {
                yield return member;
            }
        }
    }

    /// <summary>
    /// The first type named <paramref name="name"/> the fixture's assembly can
    /// see: an internal type of a third-party reference (e.g. Castle's
    /// TypeExtensions, reached through Moq) cannot be a subject under test.
    /// </summary>
    private static INamedTypeSymbol? FindType(
        Compilation compilation,
        INamespaceSymbol ns,
        string name,
        int? arity)
    {
        var member =
            ns.GetTypeMembers(name)
                .Where(t => (arity is null || t.Arity == arity) && compilation.IsSymbolAccessibleWithin(t, compilation.Assembly))
                .OrderBy(t => t.Arity)
                .FirstOrDefault();

        if (member is not null)
        {
            return member;
        }

        foreach (var hit in ns.GetNamespaceMembers().Select(child => FindType(compilation, child, name, arity)))
        {
            if (hit is not null)
            {
                return hit;
            }
        }

        return null;
    }
}
