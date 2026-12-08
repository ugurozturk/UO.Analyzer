using System;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using UO.Analyzers.Diagnostics;

namespace UO.Analyzers.Rules.UO0002OverridableServiceMethod;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class OverridableServiceMethodAnalyzer : DiagnosticAnalyzer
{
    private const string BaseTypesOption = "dotnet_code_quality.UO0002.base_types";

    internal static readonly DiagnosticDescriptor Rule = new(
        DiagnosticIds.OverridableServiceMethod,
        "Allow class proxies to override public service methods",
        "Allow class proxies to override '{0}': {1}",
        DiagnosticCategories.Design,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Public instance methods on descendants of configured service base classes must be overridable for class-based interception.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(start =>
        {
            var baseTypes = new ConcurrentDictionary<string, ImmutableHashSet<INamedTypeSymbol>>();
            start.RegisterSymbolAction(context =>
            {
                var method = (IMethodSymbol)context.Symbol;
                if (method.MethodKind != MethodKind.Ordinary || method.IsStatic || method.IsImplicitlyDeclared ||
                    method.DeclaredAccessibility != Accessibility.Public || method.ContainingType.TypeKind != TypeKind.Class)
                    return;

                bool overridable = !method.IsSealed && (method.IsVirtual || method.IsOverride || method.IsAbstract);
                if (overridable && !method.ContainingType.IsSealed)
                    return;

                var location = method.Locations[0];
                if (location.SourceTree is not { } tree ||
                    !context.Options.AnalyzerConfigOptionsProvider.GetOptions(tree).TryGetValue(BaseTypesOption, out var names))
                    return;

                var configured = baseTypes.GetOrAdd(names, value => ResolveBaseTypes(start.Compilation, value));
                for (var type = method.ContainingType.BaseType; type is not null; type = type.BaseType)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    if (!configured.Contains(type.OriginalDefinition))
                        continue;

                    var remedy = method.IsSealed ? "remove 'sealed' from the override" :
                        overridable ? "" : "mark the method 'virtual'";
                    if (method.ContainingType.IsSealed)
                        remedy = "unseal the service class" + (remedy.Length == 0 ? "" : " and " + remedy);
                    context.ReportDiagnostic(Diagnostic.Create(Rule, location, method.Name, remedy));
                    break;
                }
            }, SymbolKind.Method);
        });
    }

    private static ImmutableHashSet<INamedTypeSymbol> ResolveBaseTypes(Compilation compilation, string names)
    {
        var types = ImmutableHashSet.CreateBuilder<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var name in names.Split([','], StringSplitOptions.RemoveEmptyEntries))
        {
            if (compilation.GetTypeByMetadataName(name.Trim()) is { TypeKind: TypeKind.Class } type)
                types.Add(type);
        }
        return types.ToImmutable();
    }
}
