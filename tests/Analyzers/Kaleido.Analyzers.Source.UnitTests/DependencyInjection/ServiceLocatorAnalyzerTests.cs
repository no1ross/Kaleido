using Kaleido.Testing;
using Microsoft.CodeAnalysis;
using static Kaleido.Analyzers.Source.UnitTests.AnalyzerTest<
    Kaleido.Analyzers.Source.DependencyInjection.ServiceLocatorAnalyzer>;

namespace Kaleido.Analyzers.Source.DependencyInjection.UnitTests;

public sealed class ServiceLocatorAnalyzerTests
    : global::Kaleido.UnitTests.SutFixture<Kaleido.Analyzers.Source.DependencyInjection.ServiceLocatorAnalyzer>
{
    protected override global::Kaleido.Analyzers.Source.DependencyInjection.ServiceLocatorAnalyzer CreateSut() =>
        new();

    private static readonly DiagnosticResult Expected =
        new("KAL0006", DiagnosticSeverity.Error);

    private const string References = @"
using Microsoft.Extensions.DependencyInjection;
public interface IFoo { }
namespace Microsoft.Extensions.DependencyInjection
{
    public static class ServiceProviderServiceExtensions
    {
        public static T GetRequiredService<T>(this System.IServiceProvider provider) => default;
        public static object GetRequiredService(this System.IServiceProvider provider, System.Type type) => null;
    }
    public static class ServiceProviderKeyedServiceExtensions
    {
        public static T GetRequiredKeyedService<T>(this System.IServiceProvider provider, object serviceKey) => default;
    }
    public interface IServiceScope : System.IDisposable
    {
        System.IServiceProvider ServiceProvider { get; }
    }
    public interface IServiceScopeFactory
    {
        IServiceScope CreateScope();
    }
}
";

    [Fact]
    public async Task GetRequiredService_OnClosedType_Reports()
    {
        await RunAsync(References + @"
public sealed class Consumer
{
    private readonly System.IServiceProvider provider;
    public Consumer(System.IServiceProvider provider) => this.provider = provider;
    public void M() { var x = {|#0:provider.GetRequiredService<IFoo>()|}; }
}",
            Expected.WithLocation(0).WithArguments("GetRequiredService"));
    }

    [Fact]
    public async Task GetService_OnConstantType_ReportsForInstanceAndExtensionCalls()
    {
        await RunAsync(References + @"
public sealed class Consumer
{
    private readonly System.IServiceProvider provider;
    public Consumer(System.IServiceProvider provider) => this.provider = provider;
    public void M()
    {
        var first = {|#0:provider.GetService(typeof(IFoo))|};
        var second = {|#1:provider.GetRequiredService(typeof(IFoo))|};
        var third = {|#2:ServiceProviderServiceExtensions.GetRequiredService(provider, typeof(IFoo))|};
    }
}",
            Expected.WithLocation(0).WithArguments("GetService"),
            Expected.WithLocation(1).WithArguments("GetRequiredService"),
            Expected.WithLocation(2).WithArguments("GetRequiredService"));
    }

    [Fact]
    public async Task GetRequiredService_OnRuntimeType_NoDiagnostic()
    {
        await RunAsync(References + @"
public sealed class Consumer
{
    private readonly System.IServiceProvider provider;
    public Consumer(System.IServiceProvider provider) => this.provider = provider;
    public void M(System.Type handlerType)
    {
        var first = provider.GetRequiredService(handlerType);
        var second = provider.GetService(handlerType);
        var third = ServiceProviderServiceExtensions.GetRequiredService(provider, handlerType);
    }
}");
    }

    // #498: a client chosen by name at runtime is the container's dispatch seam, like a runtime Type.
    [Fact]
    public async Task GetRequiredKeyedService_WithARuntimeKey_NoDiagnostic()
    {
        await RunAsync(References + @"
public sealed class Factory
{
    private readonly System.IServiceProvider provider;
    public Factory(System.IServiceProvider provider) => this.provider = provider;
    public IFoo Get(string name) => provider.GetRequiredKeyedService<IFoo>(name);
    public IFoo GetStatic(string name) => ServiceProviderKeyedServiceExtensions.GetRequiredKeyedService<IFoo>(provider, serviceKey: name);
}");
    }

    // A constant key could be injected with [FromKeyedServices]: still a service locator call.
    [Fact]
    public async Task GetRequiredKeyedService_WithAConstantKey_Reports()
    {
        await RunAsync(References + @"
public sealed class Consumer
{
    private const string Name = ""orders"";
    private readonly System.IServiceProvider provider;
    public Consumer(System.IServiceProvider provider) => this.provider = provider;
    public IFoo Get() => {|#0:provider.GetRequiredKeyedService<IFoo>(Name)|};
    public IFoo GetStatic() => {|#1:ServiceProviderKeyedServiceExtensions.GetRequiredKeyedService<IFoo>(provider, ""orders"")|};
}",
            Expected.WithLocation(0).WithArguments("GetRequiredKeyedService"),
            Expected.WithLocation(1).WithArguments("GetRequiredKeyedService"));
    }

    [Fact]
    public async Task GetRequiredService_FromScopeCreatedInSameMethod_NoDiagnostic()
    {
        await RunAsync(References + @"
public sealed class Invoker
{
    private readonly IServiceScopeFactory scopeFactory;
    public Invoker(IServiceScopeFactory scopeFactory) => this.scopeFactory = scopeFactory;
    public void M()
    {
        using var scope = scopeFactory.CreateScope();
        var x = scope.ServiceProvider.GetRequiredService<IFoo>();
    }
}");
    }

    [Fact]
    public async Task GetRequiredService_FromInjectedScope_Reports()
    {
        await RunAsync(References + @"
public sealed class Consumer
{
    private readonly IServiceScope scope;
    public Consumer(IServiceScope scope) => this.scope = scope;
    public void M() { var x = {|#0:scope.ServiceProvider.GetRequiredService<IFoo>()|}; }
}",
            Expected.WithLocation(0).WithArguments("GetRequiredService"));
    }

    [Fact]
    public async Task GetRequiredService_InsideServiceCollectionExtensions_NoDiagnostic()
    {
        await RunAsync(References + @"
public static class AppServiceCollectionExtensions
{
    public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddApp(this Microsoft.Extensions.DependencyInjection.IServiceCollection services) => services;
    public static object Build(System.IServiceProvider provider) =>
        provider.GetRequiredService<IFoo>();
}");
    }
}
