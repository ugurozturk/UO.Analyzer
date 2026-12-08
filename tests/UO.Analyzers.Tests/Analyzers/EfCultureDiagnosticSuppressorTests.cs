using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Microsoft.EntityFrameworkCore;
using UO.Analyzers.Rules.UO0001UnsupportedEfCoreTranslation;
using UO.Analyzers.Tests.Infrastructure;
using Xunit;

namespace UO.Analyzers.Tests.Analyzers;

public sealed class EfCultureDiagnosticSuppressorTests
{
    [Fact]
    public async Task SuppressesOnlyRowOperationsInConfiguredSqlContexts()
    {
        string[] ids = ["MA0011", "CA1304", "CA1311", "CA1862"];
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("Consumer", LanguageNames.CSharp)
            .WithMetadataReferences(LoggingTestHost.MetadataReferences.Add(MetadataReference.CreateFromFile(typeof(DbContext).Assembly.Location)))
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                specificDiagnosticOptions: ids.ToDictionary(id => id, _ => ReportDiagnostic.Warn)));
        project = project.AddAnalyzerConfigDocument(".editorconfig", SourceText.From("""
            root = true
            [*.cs]
            dotnet_code_quality.UO0001.ef_core_providers = sqlite-8.0.0
            """), filePath: "/.editorconfig").Project;
        var document = project.AddDocument("Consumer.cs", SourceText.From("""
            using System.Linq;
            using Microsoft.EntityFrameworkCore;
            class Entity { public decimal Price { get; set; } public string Name { get; set; } }
            class Service
            {
                void Run(DbSet<Entity> rows, string term)
                {
                    var query = rows.Where(r => true);
                    _ = query.Where(r => r.Name.ToLower() == term); // SQL
                    _ = query.Where(r => r.Price.ToString() == term); // SQL
                    _ = query.Join(rows, r => r.Name.ToUpper(), s => s.Name.ToLower(), (r,s) => r); // SQL
                    _ = query.Where(r => r.Name == term.ToLower()); // captured
                    _ = query.AsEnumerable().Where(r => r.Name.ToLower() == term);
                    _ = query.Select(r => r.Price.ToString());
                    _ = term.ToUpper();
                }
            }
            """), filePath: "/Consumer.cs");
        var compilation = (await document.Project.GetCompilationAsync())!;
        Assert.DoesNotContain(compilation.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        var analyzers = new[] { "Microsoft.CodeAnalysis.NetAnalyzers", "Microsoft.CodeAnalysis.CSharp.NetAnalyzers", "Meziantou.Analyzer" }
            .SelectMany(name => Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "TestAssets", name + ".dll")).GetTypes())
            .Where(t => typeof(DiagnosticAnalyzer).IsAssignableFrom(t) && !t.IsAbstract && t.GetConstructor(Type.EmptyTypes) != null)
            .Select(t => (DiagnosticAnalyzer)Activator.CreateInstance(t)!)
            .Where(a => a.SupportedDiagnostics.Any(d => ids.Contains(d.Id))).ToImmutableArray();
        var options = document.Project.AnalyzerOptions;
        var baseline = await compilation.WithAnalyzers(analyzers, options).GetAnalyzerDiagnosticsAsync();
        var actual = await compilation.WithAnalyzers(analyzers.Add(new EfCultureDiagnosticSuppressor()), options).GetAnalyzerDiagnosticsAsync();
        Assert.DoesNotContain(baseline.Concat(actual), d => d.Id == "AD0001");
        var text = await document.GetTextAsync();
        bool IsSql(Diagnostic d)
        {
            var line = text.Lines.GetLineFromPosition(d.Location.SourceSpan.Start).ToString();
            // CA1862 targets the entire comparison, while the casing warnings target the captured term.
            return line.Contains("// SQL", StringComparison.Ordinal) ||
                (d.Id == "CA1862" && line.Contains("// captured", StringComparison.Ordinal));
        }
        foreach (var id in ids)
        {
            var reported = baseline.Where(d => d.Id == id).ToArray();
            Assert.Contains(reported, IsSql);
            Assert.Contains(reported, d => !IsSql(d));
            Assert.Equal(reported.Where(d => !IsSql(d)).Select(d => d.Location.SourceSpan.Start).Order(),
                actual.Where(d => d.Id == id).Select(d => d.Location.SourceSpan.Start).Order());
        }
    }
}
