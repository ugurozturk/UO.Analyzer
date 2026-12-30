using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace UO.Analyzers.Rules.UO0001UnsupportedEfCoreTranslation;

internal sealed class QuerySymbols
{
    public QuerySymbols(Compilation compilation)
    {
        Queryable = compilation.GetTypeByMetadataName("System.Linq.Queryable");
        Enumerable = compilation.GetTypeByMetadataName("System.Linq.Enumerable");
        IQueryable = compilation.GetTypeByMetadataName("System.Linq.IQueryable`1");
        DbSet = GetEfType(compilation, "Microsoft.EntityFrameworkCore.DbSet`1");
        DbSetAsQueryable = DbSet?.GetMembers("AsQueryable").OfType<IMethodSymbol>().SingleOrDefault(method =>
            !method.IsStatic && method.Arity == 0 && method.Parameters.IsEmpty
            && method.ReturnType is INamedTypeSymbol result
            && SymbolEqualityComparer.Default.Equals(result.OriginalDefinition, IQueryable));
        EfExtensions = GetEfType(compilation, "Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions");
        var abp = compilation.GetTypeByMetadataName("System.Linq.AbpQueryableExtensions");
        if (abp?.ContainingAssembly.Identity.Name == "Volo.Abp.Core"
            && !SymbolEqualityComparer.Default.Equals(abp.ContainingAssembly, compilation.Assembly))
            AbpQueryableExtensions = abp;
        var collection = compilation.GetTypeByMetadataName("MongoDB.Driver.IMongoCollection`1");
        if (collection?.ContainingAssembly.Identity.Name == "MongoDB.Driver"
            && !SymbolEqualityComparer.Default.Equals(collection.ContainingAssembly, compilation.Assembly))
            MongoDriver = collection.ContainingAssembly;
        Expression = compilation.GetTypeByMetadataName("System.Linq.Expressions.Expression`1");
        var func = compilation.GetTypeByMetadataName("System.Func`2");
        var predicates = ImmutableHashSet.CreateBuilder<IMethodSymbol>(SymbolEqualityComparer.Default);
        void AddNonIndexedPredicate(IMethodSymbol method)
        {
            if (method.Parameters[method.Parameters.Length - 1].Type is INamedTypeSymbol predicate
                && SymbolEqualityComparer.Default.Equals(predicate.OriginalDefinition, Expression)
                && predicate.TypeArguments[0] is INamedTypeSymbol signature
                && SymbolEqualityComparer.Default.Equals(signature.OriginalDefinition, func)
                && SymbolEqualityComparer.Default.Equals(signature.TypeArguments[0], method.TypeParameters[0])
                && signature.TypeArguments[1].SpecialType == SpecialType.System_Boolean)
                predicates.Add(method);
        }

        string[] names = ["Where", "Any", "All", "Count", "LongCount", "First", "FirstOrDefault",
            "Single", "SingleOrDefault", "Last", "LastOrDefault"];
        foreach (var name in names)
        {
            foreach (var method in Queryable?.GetMembers(name).OfType<IMethodSymbol>() ?? [])
            {
                if (method.Arity == 1 && method.Parameters.Length == 2
                    && method.Parameters[0].Type is INamedTypeSymbol source
                    && SymbolEqualityComparer.Default.Equals(source.OriginalDefinition, IQueryable))
                    AddNonIndexedPredicate(method);
            }
        }
        foreach (var method in AbpQueryableExtensions?.GetMembers("WhereIf").OfType<IMethodSymbol>() ?? [])
        {
            if (IsAbpWhereIf(method))
                AddNonIndexedPredicate(method);
        }
        Predicates = predicates.ToImmutable();
    }

    public IAssemblySymbol? MongoDriver { get; }
    public INamedTypeSymbol? Expression { get; }

    public bool IsMongoMethod(IMethodSymbol method) => MongoDriver is not null
        && SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, MongoDriver);

    public INamedTypeSymbol? Queryable { get; }
    public INamedTypeSymbol? Enumerable { get; }
    public INamedTypeSymbol? IQueryable { get; }
    public INamedTypeSymbol? DbSet { get; }
    public IMethodSymbol? DbSetAsQueryable { get; }
    public INamedTypeSymbol? EfExtensions { get; }
    private INamedTypeSymbol? AbpQueryableExtensions { get; }
    public ImmutableHashSet<IMethodSymbol> Predicates { get; }

    private bool IsAbpWhereIf(IMethodSymbol method) => method.Name == "WhereIf" && method.Arity is 1 or 2
        && SymbolEqualityComparer.Default.Equals(method.ContainingType, AbpQueryableExtensions)
        && method.Parameters.Length == 3 && method.Parameters[1].Type.SpecialType == SpecialType.System_Boolean;

    public bool IsQueryChainMethod(IMethodSymbol method) =>
        SymbolEqualityComparer.Default.Equals(method.ContainingType, Queryable)
        || SymbolEqualityComparer.Default.Equals(method.ContainingType, EfExtensions)
        || IsAbpWhereIf(method);

    public static IOperation? SourceArgument(IInvocationOperation invocation, int ordinal = 0)
    {
        foreach (var argument in invocation.Arguments)
        {
            if (argument.Parameter?.Ordinal == ordinal)
                return argument.Value;
        }
        return null;
    }

    public bool IsQueryable(ITypeSymbol? type) => type is INamedTypeSymbol named
        && (SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, IQueryable)
            || named.AllInterfaces.Any(item => SymbolEqualityComparer.Default.Equals(item.OriginalDefinition, IQueryable)));

    public bool IsDbSet(ITypeSymbol? type)
    {
        for (var current = type as INamedTypeSymbol; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, DbSet))
                return true;
        }
        return false;
    }

    private static INamedTypeSymbol? GetEfType(Compilation compilation, string metadataName)
    {
        var type = compilation.GetTypeByMetadataName(metadataName);
        // A source-defined lookalike is not evidence of an EF query provider.
        return type?.ContainingAssembly.Identity.Name == "Microsoft.EntityFrameworkCore"
            && !SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly) ? type : null;
    }
}
