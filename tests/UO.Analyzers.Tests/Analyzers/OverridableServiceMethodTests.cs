using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using DiagnosticResult = Microsoft.CodeAnalysis.Testing.DiagnosticResult;
using UO.Analyzers.Rules.UO0002OverridableServiceMethod;
using UO.Analyzers.Tests.Infrastructure;
using Xunit;

namespace UO.Analyzers.Tests.Analyzers;

public sealed class OverridableServiceMethodTests
{
    [Fact]
    public async Task ChecksDeclaredPublicInstanceMethodsThroughoutConfiguredHierarchies()
    {
        var test = new AnalyzerTest<OverridableServiceMethodAnalyzer>
        {
            TestCode = """
                namespace Framework
                {
                    public class ApplicationService { public void FrameworkMethod() {} }
                    public class GenericService<T> {}
                }

                interface IService { void Execute(); }
                abstract class Middle : Framework.ApplicationService
                {
                    public void {|#0:Save|}() {}
                    public virtual void Update() {}
                    public abstract void Read();
                }
                sealed class Service : Middle, IService
                {
                    public sealed override void {|#1:Update|}() {}
                    public override void {|#2:Read|}() {}
                    public void {|#3:Write|}() {}
                    void IService.Execute() {}
                }
                class Books : Framework.GenericService<int>, IService
                {
                    public void {|#4:Execute|}() {}
                    public Books() {}
                    public static void Register() {}
                    internal void Helper() {}
                    public int Count => 0;
                }
                namespace Other
                {
                    class ApplicationService {}
                    class OtherAppService : ApplicationService { public void Save() {} }
                }
                """
        };
        test.TestState.AnalyzerConfigFiles.Add(("/.editorconfig", """
            root = true
            [*.cs]
            dotnet_code_quality.UO0002.base_types = Framework.ApplicationService, Framework.GenericService`1
            """));
        test.TestState.Sources.Add(("Generated.g.cs",
            "class GeneratedService : Framework.ApplicationService { public void Save() {} }"));
        test.ExpectedDiagnostics.AddRange([
            Expected(0, "Save", "mark the method 'virtual'"),
            Expected(1, "Update", "unseal the service class and remove 'sealed' from the override"),
            Expected(2, "Read", "unseal the service class"),
            Expected(3, "Write", "unseal the service class and mark the method 'virtual'"),
            Expected(4, "Execute", "mark the method 'virtual'")
        ]);
        await test.RunAsync();
    }

    [Fact]
    public async Task RequiresProjectOptIn()
    {
        await new AnalyzerTest<OverridableServiceMethodAnalyzer>
        {
            TestCode = """
                namespace Volo.Abp.Application.Services;
                class ApplicationService {}
                class BookAppService : ApplicationService { public void Save() {} }
                """
        }.RunAsync();
    }

    private static DiagnosticResult Expected(int location, string method, string remedy) =>
        new DiagnosticResult("UO0002", DiagnosticSeverity.Warning).WithLocation(location).WithArguments(method, remedy);
}
