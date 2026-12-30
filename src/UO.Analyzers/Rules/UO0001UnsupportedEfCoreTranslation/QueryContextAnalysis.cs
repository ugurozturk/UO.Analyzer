using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace UO.Analyzers.Rules.UO0001UnsupportedEfCoreTranslation;

internal sealed class QueryContextAnalysis(QuerySymbols symbols, QuerySourceAnalysis sources)
{
    public QueryContext? Find(IOperation operation, QueryProvider provider, CancellationToken cancellationToken)
    {
        var rows = ImmutableArray.CreateBuilder<IParameterSymbol>();
        string? contextName = null;
        for (var ancestor = operation.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ancestor is not IAnonymousFunctionOperation lambda)
                continue;

            var argument = FindArgument(lambda);
            if (argument?.Parent is not IInvocationOperation query
                || !IsQueryLambda(query, argument.Parameter, provider, cancellationToken))
                break;

            contextName ??= query.TargetMethod.ContainingType.Name + "." + query.TargetMethod.Name;
            rows.AddRange(lambda.Symbol.Parameters);
        }
        return contextName is null ? null : new QueryContext(contextName, rows.ToImmutable());
    }

    private bool IsQueryLambda(IInvocationOperation query, IParameterSymbol? parameter,
        QueryProvider provider, CancellationToken cancellationToken)
    {
        // Driver expression trees describe server operations. Delegate callbacks run locally.
        if (provider == QueryProvider.MongoDb && symbols.IsMongoMethod(query.TargetMethod)
            && parameter?.Type is INamedTypeSymbol expression
            && SymbolEqualityComparer.Default.Equals(expression.OriginalDefinition, symbols.Expression)
            && query.TargetMethod.ContainingType.Name is "IMongoCollectionExtensions" or "IFindFluentExtensions"
                or "IAggregateFluentExtensions" or "FilterDefinitionBuilder" or "ProjectionDefinitionBuilder")
            return true;

        if (QuerySymbols.SourceArgument(query) is not { } source || sources.GetProvider(source, cancellationToken) != provider)
            return false;

        var ordinal = parameter?.Ordinal;
        if (provider == QueryProvider.MongoDb && ordinal == 1
            && SymbolEqualityComparer.Default.Equals(query.TargetMethod.ContainingType, symbols.Queryable)
            && query.TargetMethod.Name is "Select" or "OrderBy" or "OrderByDescending" or "ThenBy" or "ThenByDescending")
            return true;

        // The predicate follows the source in Queryable and the local condition in ABP WhereIf.
        if (ordinal == query.TargetMethod.Parameters.Length - 1
            && symbols.Predicates.Contains(query.TargetMethod.OriginalDefinition))
            return true;

        // Join keys participate in the SQL condition. A final result selector may run on the client.
        return ordinal is 2 or 3 && query.TargetMethod.Name == "Join" && query.TargetMethod.Parameters.Length == 5
            && SymbolEqualityComparer.Default.Equals(query.TargetMethod.ContainingType, symbols.Queryable)
            && QuerySymbols.SourceArgument(query, 1) is { } inner && sources.GetProvider(inner, cancellationToken) == provider;
    }

    private static IArgumentOperation? FindArgument(IAnonymousFunctionOperation lambda)
    {
        IOperation current = lambda;
        while (current.Parent is IConversionOperation or IDelegateCreationOperation or IParenthesizedOperation)
            current = current.Parent;
        return current.Parent as IArgumentOperation;
    }
}

internal sealed class QueryContext(string name, ImmutableArray<IParameterSymbol> rows)
{
    public string Name { get; } = name;
    public ImmutableArray<IParameterSymbol> Rows { get; } = rows;
}
