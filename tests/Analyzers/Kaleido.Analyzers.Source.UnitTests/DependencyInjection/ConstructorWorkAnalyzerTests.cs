using Kaleido.Testing;
using Microsoft.CodeAnalysis;
using static Kaleido.Analyzers.Source.UnitTests.AnalyzerTest<
    Kaleido.Analyzers.Source.DependencyInjection.ConstructorWorkAnalyzer>;

namespace Kaleido.Analyzers.Source.DependencyInjection.UnitTests;

public sealed class ConstructorWorkAnalyzerTests
    : global::Kaleido.UnitTests.SutFixture<Kaleido.Analyzers.Source.DependencyInjection.ConstructorWorkAnalyzer>
{
    protected override global::Kaleido.Analyzers.Source.DependencyInjection.ConstructorWorkAnalyzer CreateSut() =>
        new();

    private static readonly DiagnosticResult Expected =
        new("KAL0010", DiagnosticSeverity.Error);

    private const string Registrations = @"
public static class AppServiceCollectionExtensions
{
    public static void Add(this Microsoft.Extensions.DependencyInjection.IServiceCollection s)
    {
        s.Add<IFoo, Foo>();
        s.Add<Impl>();
    }
}
public interface IFoo
{
    void Initialize();
}
public class Foo : IFoo
{
    public void Initialize() { }
}
public static class ServiceCollectionExtensionsForObject
{
    public static void Add<TService, TImpl>(this Microsoft.Extensions.DependencyInjection.IServiceCollection s) { }
    public static void Add<TService>(this Microsoft.Extensions.DependencyInjection.IServiceCollection s) { }
}
";

    [Fact]
    public async Task CallOnInjectedParameter_Reports()
    {
        await RunAsync(Registrations + @"
public class Impl
{
    public Impl(IFoo foo)
    {
        {|#0:foo.Initialize()|};
    }
}",
            Expected.WithLocation(0).WithArguments("Initialize", "Impl"));
    }

    [Fact]
    public async Task ConditionalCallsOnInjectedParameterAndField_Report()
    {
        await RunAsync(Registrations + @"
public class Impl
{
    private readonly IFoo _foo;
    public Impl(IFoo foo)
    {
        _foo = foo;
        foo?{|#0:.Initialize()|};
        _foo?{|#1:.Initialize()|};
    }
}",
            Expected.WithLocation(0).WithArguments("Initialize", "Impl"),
            Expected.WithLocation(1).WithArguments("Initialize", "Impl"));
    }

    [Fact]
    public async Task ConditionalCallOnLocalVariable_NoDiagnostic()
    {
        await RunAsync(Registrations + @"
public class Impl
{
    public Impl(IFoo foo)
    {
        IFoo local = null;
        local?.Initialize();
    }
}");
    }

    [Fact]
    public async Task AssignmentAndThrowIfNull_NoDiagnostic()
    {
        await RunAsync(Registrations + @"
public class Impl
{
    private readonly IFoo _foo;
    public Impl(IFoo foo)
    {
        System.ArgumentNullException.ThrowIfNull(foo);
        _foo = foo;
    }
}");
    }

    [Fact]
    public async Task LinqShaping_NoDiagnostic()
    {
        await RunAsync(Registrations + @"
public class Impl
{
    private readonly string[] _names;
    public Impl(IFoo foo, System.Collections.Generic.IEnumerable<string> names)
    {
        _foo = foo;
        _names = System.Linq.Enumerable.ToArray(names);
    }
    private readonly IFoo _foo;
}");
    }
}
