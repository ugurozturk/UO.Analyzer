using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace UO.Analyzers.Rules.UO0001UnsupportedEfCoreTranslation;

internal enum QueryProvider { Unknown, EfCore, MongoDb }

internal sealed class QuerySourceAnalysis(QuerySymbols symbols,
    ImmutableDictionary<ILocalSymbol, IOperation> localSources, bool assumeEfQueryable)
{
    public QueryProvider GetProvider(IOperation source, CancellationToken cancellationToken) =>
        GetProvider(source, ImmutableHashSet.Create<ILocalSymbol>(SymbolEqualityComparer.Default), cancellationToken);

    private QueryProvider GetProvider(IOperation source, ImmutableHashSet<ILocalSymbol> visited,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source is IConversionOperation conversion)
            return conversion.OperatorMethod is null ? GetProvider(conversion.Operand, visited, cancellationToken) : QueryProvider.Unknown;
        if (source is IParenthesizedOperation parentheses)
            return GetProvider(parentheses.Operand, visited, cancellationToken);
        if (source is ITranslatedQueryOperation query)
            return GetProvider(query.Operation, visited, cancellationToken);
        if (symbols.IsDbSet(source.Type))
            return QueryProvider.EfCore;
        if (source.Type is INamedTypeSymbol { Name: "IMongoQueryable" } mongo
            && SymbolEqualityComparer.Default.Equals(mongo.ContainingAssembly, symbols.MongoDriver))
            return QueryProvider.MongoDb;
        if (source is ILocalReferenceOperation local)
        {
            // Missing/invalidated locals remain unknown even in opt-in files; they may hold a materialized query.
            return !visited.Contains(local.Local) && localSources.TryGetValue(local.Local, out var initializer)
                ? GetProvider(initializer, visited.Add(local.Local), cancellationToken) : QueryProvider.Unknown;
        }
        if (source is IInvocationOperation invocation)
        {
            if (SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.OriginalDefinition, symbols.DbSetAsQueryable))
                return invocation.Instance is null ? QueryProvider.Unknown : GetProvider(invocation.Instance, visited, cancellationToken);
            if (symbols.IsMongoMethod(invocation.TargetMethod) && invocation.TargetMethod.Name == "AsQueryable")
                return QueryProvider.MongoDb;
            var declaringType = invocation.TargetMethod.ContainingType;
            if (SymbolEqualityComparer.Default.Equals(declaringType, symbols.Enumerable))
                return QueryProvider.Unknown;
            if (SymbolEqualityComparer.Default.Equals(declaringType, symbols.Queryable)
                || SymbolEqualityComparer.Default.Equals(declaringType, symbols.EfExtensions))
                return symbols.IsQueryable(invocation.Type) && QuerySymbols.SourceArgument(invocation) is { } argument
                    ? GetProvider(argument, visited, cancellationToken) : QueryProvider.Unknown;
        }
        // Only explicit abstraction boundaries are eligible for opt-in. Do not guess at conditional,
        // newly constructed or otherwise opaque query objects, even if they implement IQueryable.
        return assumeEfQueryable && symbols.IsQueryable(source.Type)
            && source is IParameterReferenceOperation or IPropertyReferenceOperation
                or IFieldReferenceOperation or IInvocationOperation or IAwaitOperation
            ? QueryProvider.EfCore : QueryProvider.Unknown;
    }
}
