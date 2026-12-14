using Kaleido.Testing;
using Microsoft.CodeAnalysis;
using static Kaleido.Analyzers.Source.UnitTests.AnalyzerTest<
    Kaleido.Analyzers.Source.Design.ProjectBoundaryAnalyzer>;

namespace Kaleido.Analyzers.Source.Design.UnitTests;

public sealed class ProjectBoundaryAnalyzerTests
    : global::Kaleido.UnitTests.SutFixture<Kaleido.Analyzers.Source.Design.ProjectBoundaryAnalyzer>
{
    protected override global::Kaleido.Analyzers.Source.Design.ProjectBoundaryAnalyzer CreateSut() => new();

    [Theory]
    [InlineData("Kaleido", "System.Net.Http.HttpClient", "KAL0023")]
    [InlineData("Kaleido.Process", "System.Text.Json.JsonDocument", "KAL0023")]
    [InlineData("Kaleido.Transport.Contracts", "System.Net.Http.HttpClient", "KAL0023")]
    public async Task FrameworkAssembly_RejectsForbiddenBclType(string assembly, string type, string diagnostic)
    {
        var prefix = type[..(type.LastIndexOf('.') + 1)];
        var name = type[(type.LastIndexOf('.') + 1)..];
        var test = Create($"public class Example {{ public {prefix}{{|#0:{name}|}}? Value {{ get; set; }} }}",
            new DiagnosticResult(diagnostic, DiagnosticSeverity.Error).WithLocation(0));
        test.AssemblyName = assembly;

        await test.RunAsync();
    }

    [Theory]
    [InlineData("Kaleido", "Microsoft.AspNetCore.Http", "HttpContext")]
    [InlineData("Kaleido", "Microsoft.EntityFrameworkCore", "DbContext")]
    [InlineData("Kaleido", "Microsoft.Data.Sqlite", "SqliteConnection")]
    [InlineData("Kaleido", "System.Data.SQLite", "SQLiteConnection")]
    [InlineData("Kaleido.Transport.Contracts", "Microsoft.EntityFrameworkCore", "DbContext")]
    [InlineData("Kaleido.Transport.Contracts", "Microsoft.Data.Sqlite", "SqliteConnection")]
    public async Task FoundationAndContracts_RejectExternalInfrastructure(string assembly, string ns, string type)
    {
        var test = Create($"public class Example {{ public {ns}.{{|#0:{type}|}}? Value {{ get; set; }} }}",
            new DiagnosticResult("KAL0023", DiagnosticSeverity.Error).WithLocation(0));
        test.AssemblyName = assembly;
        test.TestState.ReferenceSources.Add((ns, $"namespace {ns} {{ public class {type} {{ }} }}"));

        await test.RunAsync();
    }

    [Fact]
    public async Task OutboundClient_AllowsHttpClient()
    {
        var test = Create("public class Owner { public System.Net.Http.HttpClient? Value { get; set; } }");
        test.AssemblyName = "Kaleido.Transport.Client";

        await test.RunAsync();
    }

    [Theory]
    [InlineData("Kaleido.Transport.Client")]
    [InlineData("Kaleido.Transport.Contracts")]
    public async Task OutboundAndContractAssemblies_RejectAspNet(string assembly)
    {
        var test = Create("public class Owner { public Microsoft.AspNetCore.Http.{|#0:HttpContext|}? Value { get; set; } }",
            new DiagnosticResult("KAL0023", DiagnosticSeverity.Error).WithLocation(0));
        test.AssemblyName = assembly;
        test.TestState.ReferenceSources.Add(("Microsoft.AspNetCore.Http", "namespace Microsoft.AspNetCore.Http { public class HttpContext { } }"));

        await test.RunAsync();
    }

    [Theory]
    [InlineData("Kaleido", "Kaleido.Transport.Contracts", "ContractType")]
    [InlineData("Kaleido.Process", "Kaleido.Queryable", "QueryShape")]
    [InlineData("Kaleido.Queryable", "Kaleido.Process", "StepShape")]
    [InlineData("Kaleido.Eventing", "Kaleido.Process", "StepShape")]
    [InlineData("Kaleido.Registry", "Kaleido.Transport.Contracts", "ContractType")]
    [InlineData("Kaleido.Server", "Kaleido.Transport.Contracts", "ContractType")]
    [InlineData("Kaleido.Transport.Contracts", "Kaleido", "CoreType")]
    [InlineData("Kaleido.Transport.Client", "Kaleido.Process", "StepShape")]
    [InlineData("Kaleido.Transport.AspNet", "Kaleido.Process", "StepShape")]
    public async Task Owner_RejectsHigherLevelType(string assembly, string reference, string type)
    {
        var test = Create($"namespace Example {{ public class Owner {{ public {reference}.{{|#0:{type}|}}? Value {{ get; set; }} }} }}",
            new DiagnosticResult("KAL0023", DiagnosticSeverity.Error).WithLocation(0));
        test.AssemblyName = assembly;
        test.TestState.ReferenceSources.Add((reference, $"namespace {reference} {{ public class {type} {{ }} }}"));

        await test.RunAsync();
    }

    [Fact]
    public async Task Alias_StillReportsTypeFromForbiddenAssembly()
    {
        var test = Create("using Alias = Kaleido.Transport.Contracts.ContractType; public class Owner { public {|#0:Alias|}? Value { get; set; } }",
            new DiagnosticResult("KAL0023", DiagnosticSeverity.Error).WithLocation(0));
        test.AssemblyName = "Kaleido";
        test.TestState.ReferenceSources.Add(("Kaleido.Transport.Contracts", "namespace Kaleido.Transport.Contracts { public class ContractType { } }"));

        await test.RunAsync();
    }

    [Theory]
    [InlineData("Kaleido.Registry", "Kaleido.Contracts")]
    [InlineData("Kaleido.Process", "Kaleido.Contracts")]
    [InlineData("Kaleido.Queryable", "Kaleido.Contracts")]
    [InlineData("Kaleido.Process", "Kaleido.Eventing")]
    [InlineData("Kaleido.Queryable", "Kaleido.Registry")]
    [InlineData("Kaleido.Transport.Client", "Kaleido.Transport.Contracts")]
    [InlineData("Kaleido.Transport.AspNet", "Kaleido.Transport.Contracts")]
    [InlineData("Kaleido.Transport.AspNet", "Kaleido.Server")]
    public async Task Owner_AllowsApprovedDependency(string assembly, string reference)
    {
        var test = Create($"public class Owner {{ public {reference}.Contract? Value {{ get; set; }} }}");
        test.AssemblyName = assembly;
        test.TestState.ReferenceSources.Add((reference, $"namespace {reference} {{ public class Contract {{ }} }}"));

        await test.RunAsync();
    }

    [Fact]
    public async Task Foundation_AllowsItsOwnRegistryAuthorizationDeclarations()
    {
        var test = Create("namespace Kaleido.Registry { public class AuthorizationMetadata { } public class Owner { public AuthorizationMetadata? Value { get; set; } } }");
        test.AssemblyName = "Kaleido";

        await test.RunAsync();
    }

    [Fact]
    public async Task Eventing_AllowsItsOwnJsonSerialization()
    {
        var test = Create("public class Owner { public System.Text.Json.JsonDocument? Value { get; set; } }");
        test.AssemblyName = "Kaleido.Eventing";

        await test.RunAsync();
    }

    [Fact]
    public async Task OtherCompilation_DoesNotEnforceCoreRules()
    {
        var test = Create("public class Owner { public System.Net.Http.HttpClient? Value { get; set; } }");
        test.AssemblyName = "Kaleido.Process.Http.Client";

        await test.RunAsync();
    }

    [Theory]
    [InlineData("KaleidoError")]
    [InlineData("KaleidoErrorCodes")]
    [InlineData("KaleidoErrorResponse")]
    [InlineData("HttpErrorResponse")]
    public async Task Foundation_RejectsHttpWireContractDeclaration(string name)
    {
        var test = Create($"namespace Kaleido {{ public class {{|#0:{name}|}} {{ }} }}",
            new DiagnosticResult("KAL0024", DiagnosticSeverity.Error).WithLocation(0));
        test.AssemblyName = "Kaleido";

        await test.RunAsync();
    }

    [Fact]
    public async Task Foundation_RejectsWireNamespaceEvenWithoutResponseSuffix()
    {
        var test = Create("namespace Kaleido.Http { public class {|#0:WireContract|} { } }",
            new DiagnosticResult("KAL0024", DiagnosticSeverity.Error).WithLocation(0));
        test.AssemblyName = "Kaleido";

        await test.RunAsync();
    }

    [Fact]
    public async Task Foundation_AllowsDomainResultNamedResponse()
    {
        var test = Create("namespace Kaleido { public class ProcessResponse { } }");
        test.AssemblyName = "Kaleido";

        await test.RunAsync();
    }
}
