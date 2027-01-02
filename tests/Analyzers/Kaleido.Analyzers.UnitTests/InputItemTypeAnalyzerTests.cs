using Kaleido.Testing;
using Microsoft.CodeAnalysis;
using static Kaleido.Analyzers.UnitTests.AnalyzerTest<
    Kaleido.Analyzers.InputItemTypeAnalyzer>;

namespace Kaleido.Analyzers.UnitTests;

public sealed class InputItemTypeAnalyzerTests
    : global::Kaleido.UnitTests.SutFixture<Kaleido.Analyzers.InputItemTypeAnalyzer>
{
    protected override global::Kaleido.Analyzers.InputItemTypeAnalyzer CreateSut() => new();

    private const string Stubs = @"
namespace Kaleido.Registry
{
    public enum InputItemType
    {
        Text, LongText, Boolean, WholeNumber, Number, Date, DateTime, Choice, Display, Group
    }

    [System.AttributeUsage(System.AttributeTargets.Property | System.AttributeTargets.Field)]
    public sealed class InputItemAttribute : System.Attribute
    {
        public InputItemAttribute(InputItemType type) { }
    }
}

namespace Kaleido.Process
{
    public interface IProcessStep { }
    public interface IInformationStep : IProcessStep { }
    [System.AttributeUsage(System.AttributeTargets.Property)]
    public sealed class LookupAttribute : System.Attribute { }
}

namespace Kaleido.Queryable
{
    public interface IQueryContext { }
    public interface IQueryParameters { }
}

public enum Status { Open, Closed }
";

    private static readonly DiagnosticResult Expected = new("KAL2023", DiagnosticSeverity.Error);

    [Theory]
    [InlineData("Text", "string")]
    [InlineData("LongText", "string?")]
    [InlineData("Boolean", "bool?")]
    [InlineData("WholeNumber", "byte")]
    [InlineData("WholeNumber", "short?")]
    [InlineData("WholeNumber", "long")]
    [InlineData("WholeNumber", "ulong")]
    [InlineData("Number", "float")]
    [InlineData("Number", "double?")]
    [InlineData("Number", "decimal")]
    [InlineData("Date", "System.DateOnly?")]
    [InlineData("DateTime", "System.DateTime")]
    [InlineData("DateTime", "System.DateTimeOffset?")]
    public async Task MatchingKindsOnOrdinaryStep_NoDiagnostic(string kind, string type)
    {
        await RunAsync(@"
#nullable enable
public sealed class CaptureStep : Kaleido.Process.IProcessStep
{
    [Kaleido.Registry.InputItem(Kaleido.Registry.InputItemType." + kind + @")]
    public " + type + @" Value { get; init; } = default!;
}
" + Stubs);
    }

    [Theory]
    [InlineData("Text", "int")]
    [InlineData("LongText", "char")]
    [InlineData("Boolean", "string")]
    [InlineData("WholeNumber", "decimal")]
    [InlineData("WholeNumber", "Status")]
    [InlineData("Number", "int?")]
    [InlineData("Number", "bool?")]
    [InlineData("Number", "Status")]
    [InlineData("Date", "System.DateTime")]
    [InlineData("DateTime", "System.DateOnly?")]
    [InlineData("DateTime", "string")]
    public async Task MismatchingKinds_Report(string kind, string type)
    {
        await RunAsync(@"
#nullable enable
public sealed class CaptureStep : Kaleido.Process.IProcessStep
{
    [{|#0:Kaleido.Registry.InputItem(Kaleido.Registry.InputItemType." + kind + @")|}]
    public " + type + @" Value { get; init; } = default!;
}
" + Stubs,
            Expected.WithLocation(0).WithArguments("Value", $"{kind} does not apply to type '{type}'"));
    }

    [Theory]
    [InlineData("Display")]
    [InlineData("Group")]
    [InlineData("(Kaleido.Registry.InputItemType)123")]
    public async Task UnsupportedKinds_Report(string kind)
    {
        var expression = kind.StartsWith('(')
            ? kind
            : "Kaleido.Registry.InputItemType." + kind;
        await RunAsync(@"
public sealed class CaptureStep : Kaleido.Process.IProcessStep
{
    [{|#0:Kaleido.Registry.InputItem(" + expression + @")|}]
    public string Value { get; init; } = """";
}
" + Stubs,
            Expected.WithLocation(0).WithArguments("Value", "the input item kind is not supported"));
    }

    [Theory]
    [InlineData("Kaleido.Process.IInformationStep")]
    [InlineData("")]
    public async Task UnsupportedPlacement_Reports(string interfaceName)
    {
        var inheritance = interfaceName.Length == 0 ? "" : " : " + interfaceName;
        var name = "Value";
        await RunAsync(@"
public sealed class Capture" + inheritance + @"
{
    [{|#0:Kaleido.Registry.InputItem(Kaleido.Registry.InputItemType.Text)|}]
    public string " + name + @" { get; init; } = """";
}
" + Stubs,
            Expected.WithLocation(0).WithArguments(name, "it must be a public instance input property of an ordinary IProcessStep, IQueryContext or IQueryParameters"));
    }

    [Theory]
    [InlineData("private string Value")]
    [InlineData("public static string Value")]
    [InlineData("public string this[int index]")]
    [InlineData("public string Value;")]
    public async Task NonInputMembers_Report(string declaration)
    {
        var body = declaration.EndsWith(';') ? "" : " => \"\";";
        var name = declaration.Contains("this[", StringComparison.Ordinal) ? "this[]" : "Value";
        await RunAsync(@"
public sealed class CaptureStep : Kaleido.Process.IProcessStep
{
    [{|#0:Kaleido.Registry.InputItem(Kaleido.Registry.InputItemType.Text)|}]
    " + declaration + body + @"
}
" + Stubs,
            Expected.WithLocation(0).WithArguments(name, "it must be a public instance input property of an ordinary IProcessStep, IQueryContext or IQueryParameters"));
    }

    [Fact]
    public async Task ChoiceRequiresLookupOnStep_ReportsWhenAbsentOrQueryable()
    {
        await RunAsync(@"
public sealed class CaptureStep : Kaleido.Process.IProcessStep
{
    [{|#0:Kaleido.Registry.InputItem(Kaleido.Registry.InputItemType.Choice)|}]
    public System.Guid Id { get; init; }

    [Kaleido.Registry.InputItem(Kaleido.Registry.InputItemType.Choice)]
    [Kaleido.Process.Lookup]
    public System.Guid SelectedId { get; init; }
}
public sealed class Search : Kaleido.Queryable.IQueryParameters
{
    [{|#1:Kaleido.Registry.InputItem(Kaleido.Registry.InputItemType.Choice)|}]
    [Kaleido.Process.Lookup]
    public string Code { get; init; } = """";
}
" + Stubs,
            Expected.WithLocation(0).WithArguments("Id", "Choice requires a Process step input with [Kaleido.Process.Lookup] on the same property"),
            Expected.WithLocation(1).WithArguments("Code", "Choice requires a Process step input with [Kaleido.Process.Lookup] on the same property"));
    }

    [Fact]
    public async Task ChoiceWithLookupOnStructuredValue_Reports()
    {
        await RunAsync(@"
public sealed class CaptureStep : Kaleido.Process.IProcessStep
{
    [{|#0:Kaleido.Registry.InputItem(Kaleido.Registry.InputItemType.Choice)|}]
    [Kaleido.Process.Lookup]
    public object Value { get; init; } = new();
}
" + Stubs,
            Expected.WithLocation(0).WithArguments("Value", "Choice does not apply to type 'object'"));
    }

    [Fact]
    public async Task ResultPropertyAndMismatchedQueryParameter_Report()
    {
        await RunAsync(@"
public sealed class Result
{
    [{|#0:Kaleido.Registry.InputItem(Kaleido.Registry.InputItemType.Text)|}]
    public string Name { get; init; } = """";
}
public sealed class Parameters : Kaleido.Queryable.IQueryParameters
{
    [{|#1:Kaleido.Registry.InputItem(Kaleido.Registry.InputItemType.Boolean)|}]
    public string Filter { get; init; } = """";
}
" + Stubs,
            Expected.WithLocation(0).WithArguments("Name", "it must be a public instance input property of an ordinary IProcessStep, IQueryContext or IQueryParameters"),
            Expected.WithLocation(1).WithArguments("Filter", "Boolean does not apply to type 'string'"));
    }

    [Fact]
    public async Task QueryContextAndParametersAcceptMatchingTypes_UnannotatedMembersIgnored()
    {
        await RunAsync(@"
public sealed class Search : Kaleido.Queryable.IQueryContext
{
    [Kaleido.Registry.InputItem(Kaleido.Registry.InputItemType.Text)]
    public string Code { get; init; } = """";
    public object Output { get; init; } = new();
}
public sealed class Parameters : Kaleido.Queryable.IQueryParameters
{
    [Kaleido.Registry.InputItem(Kaleido.Registry.InputItemType.Date)]
    public System.DateOnly? Start { get; init; }
}
public sealed class Result
{
    public string Name { get; init; } = """";
}
" + Stubs);
    }
}
