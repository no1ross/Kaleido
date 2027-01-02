using System.Collections.Immutable;
using System.Linq;
using Kaleido.Analyzers.Process;
using Kaleido.Analyzers.Queryable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Kaleido.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class InputItemTypeAnalyzer : DiagnosticAnalyzer
{
    private const string InputItemAttributeFullName = "Kaleido.Registry.InputItemAttribute";
    private const string InputItemTypeFullName = "Kaleido.Registry.InputItemType";
    private const string LookupAttributeFullName = "Kaleido.Process.LookupAttribute";
    private const string InformationStepInterfaceFullName = "Kaleido.Process.IInformationStep";
    private const string QueryParametersInterfaceFullName = "Kaleido.Queryable.IQueryParameters";

    private static readonly DiagnosticDescriptor Rule =
        new(
            DiagnosticIds.InputItemTypeMismatch,
            "Input item must describe a supported input",
            "[InputItem] on '{0}' is invalid: {1}",
            "Kaleido.Usage",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            helpLinkUri: HelpLinks.For(DiagnosticIds.InputItemTypeMismatch),
            description: "Input items belong on public Process step inputs or Queryable context and parameter properties. Their kind must match the property type; Choice requires a Process lookup. Display and Group cannot be selected as input kinds.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(Analyze, SymbolKind.Property, SymbolKind.Field);
    }

    private static void Analyze(SymbolAnalysisContext context)
    {
        var member = context.Symbol;
        var attribute = QueryableSymbols.FindAttribute(member, InputItemAttributeFullName);
        if (attribute is null)
        {
            return;
        }

        var location = attribute.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation()
            ?? (member.Locations.Length > 0 ? member.Locations[0] : Location.None);
        var property = member as IPropertySymbol;
        var type = member.ContainingType;
        var isProcessInput = type is not null &&
            ProcessStepSymbols.ImplementsProcessStep(type) &&
            !ProcessStepSymbols.ImplementsProcessStep(type, InformationStepInterfaceFullName);
        var isQueryableInput = type is not null &&
            (QueryableSymbols.IsQueryContext(type) ||
             ProcessStepSymbols.ImplementsProcessStep(type, QueryParametersInterfaceFullName));

        string? reason;
        if (property is null || property.IsStatic || property.IsIndexer ||
            property.DeclaredAccessibility != Accessibility.Public ||
            (!isProcessInput && !isQueryableInput))
        {
            reason = "it must be a public instance input property of an ordinary IProcessStep, IQueryContext or IQueryParameters";
        }
        else
        {
            reason = CheckKind(attribute, property, isProcessInput);
        }

        if (reason is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, location, member.Name, reason));
        }
    }

    private static string? CheckKind(AttributeData attribute, IPropertySymbol property, bool isProcessInput)
    {
        if (attribute.ConstructorArguments.Length != 1 ||
            attribute.ConstructorArguments[0] is not { Type: INamedTypeSymbol kindType } kind ||
            kindType.ToDisplayString() != InputItemTypeFullName || kind.Value is null)
        {
            return null;
        }

        var name = kindType.GetMembers().OfType<IFieldSymbol>()
            .FirstOrDefault(field => field.HasConstantValue && Equals(field.ConstantValue, kind.Value))?.Name;

        if (name is null or "Group" or "Display")
        {
            return "the input item kind is not supported";
        }

        var type = property.Type;
        if (type is ITypeParameterSymbol || type.TypeKind == TypeKind.Error)
        {
            return null;
        }

        if (type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            type = ((INamedTypeSymbol)type).TypeArguments[0];
        }

        if (name == "Choice")
        {
            if (!isProcessInput || QueryableSymbols.FindAttribute(property, LookupAttributeFullName) is null)
            {
                return "Choice requires a Process step input with [Kaleido.Process.Lookup] on the same property";
            }

            return type.SpecialType is SpecialType.System_String or SpecialType.System_Boolean or
                SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal ||
                IsIntegral(type) || type.TypeKind == TypeKind.Enum || type.ToDisplayString() == "System.Guid"
                ? null
                : $"Choice does not apply to type '{property.Type.ToDisplayString()}'";
        }

        var matches = name switch
        {
            "Text" or "LongText" => type.SpecialType == SpecialType.System_String,
            "Boolean" => type.SpecialType == SpecialType.System_Boolean,
            "WholeNumber" => IsIntegral(type),
            "Number" => type.SpecialType is SpecialType.System_Single or
                SpecialType.System_Double or SpecialType.System_Decimal,
            "Date" => type.ToDisplayString() == "System.DateOnly",
            "DateTime" => type.ToDisplayString() is "System.DateTime" or "System.DateTimeOffset",
            _ => false,
        };

        return matches ? null : $"{name} does not apply to type '{property.Type.ToDisplayString()}'";
    }

    private static bool IsIntegral(ITypeSymbol type) =>
        type.SpecialType is SpecialType.System_SByte or SpecialType.System_Byte or
            SpecialType.System_Int16 or SpecialType.System_UInt16 or
            SpecialType.System_Int32 or SpecialType.System_UInt32 or
            SpecialType.System_Int64 or SpecialType.System_UInt64 or
            SpecialType.System_IntPtr or SpecialType.System_UIntPtr;
}
