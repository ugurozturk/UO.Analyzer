using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace UO.Analyzers.Rules.UO0001UnsupportedEfCoreTranslation;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class EfCultureDiagnosticSuppressor : DiagnosticSuppressor
{
    private const string Reason = "The operation depends on a row or document in a server-side EF Core or MongoDB query.";

    public override ImmutableArray<SuppressionDescriptor> SupportedSuppressions { get; } =
    [
        new("UOS0001", "MA0011", Reason),
        new("UOS0002", "CA1304", Reason),
        new("UOS0003", "CA1862", Reason),
        new("UOS0004", "CA1311", Reason),
    ];

    public override void ReportSuppressions(SuppressionAnalysisContext context)
    {
        var symbols = new QuerySymbols(context.Compilation);
        var blocks = new Dictionary<IOperation, QueryContextAnalysis>();
        var token = context.CancellationToken;
        foreach (var diagnostic in context.ReportedDiagnostics)
        {
            token.ThrowIfCancellationRequested();
            if (diagnostic.Location.SourceTree is not { } tree)
                continue;
            var config = ProviderConfiguration.Read(context.Options.AnalyzerConfigOptionsProvider.GetOptions(tree));
            if (config.Profiles == ProviderProfiles.None && symbols.MongoDriver is null)
                continue;

            var node = tree.GetRoot(token).FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            var operation = FindReportedOperation(context.GetSemanticModel(tree), node, token);
            if (operation is null)
                continue;

            var root = operation;
            while (root.Parent is { } parent)
                root = parent;
            if (!blocks.TryGetValue(root, out var queries))
            {
                var locals = LocalQuerySources.Collect([root], symbols, token);
                queries = new QueryContextAnalysis(symbols, new QuerySourceAnalysis(symbols, locals, config.AssumeEfQueryable));
                blocks.Add(root, queries);
            }

            var query = symbols.MongoDriver is null ? null : queries.Find(operation, QueryProvider.MongoDb, token);
            if (query is null && config.Profiles != ProviderProfiles.None)
                query = queries.Find(operation, QueryProvider.EfCore, token);
            if (query is null || !RowDependency.DependsOn(operation, query.Rows, token))
                continue;
            foreach (var descriptor in SupportedSuppressions)
            {
                if (diagnostic.Id == descriptor.SuppressedDiagnosticId)
                    context.ReportSuppression(Suppression.Create(descriptor, diagnostic));
            }
        }
    }

    private static IOperation? FindReportedOperation(SemanticModel model, SyntaxNode node, CancellationToken token)
    {
        // Some analyzers highlight only the method name, others the entire call or equality expression.
        if (node is SimpleNameSyntax name && name.Parent is MemberAccessExpressionSyntax member && member.Name == name)
            node = member;
        if (node.Parent is InvocationExpressionSyntax invocation && invocation.Expression == node)
            node = invocation;
        var operation = model.GetOperation(node, token);
        return operation is IInvocationOperation or IBinaryOperation ? operation : null;
    }
}
