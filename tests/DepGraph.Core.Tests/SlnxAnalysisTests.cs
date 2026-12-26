using System.Text.Json;

namespace DepGraph.Core.Tests;

public sealed class SlnxAnalysisTests
{
    [Fact]
    public async Task AnalyzeAsync_AnalyzesSlnxWithProjectReferencesAndPackageUsage()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-slnx-test");
        try
        {
            var core = Directory.CreateDirectory(Path.Combine(repository.FullName, "Core"));
            var app = Directory.CreateDirectory(Path.Combine(repository.FullName, "App"));
            File.WriteAllText(Path.Combine(repository.FullName, "Sample.slnx"),
                """
                <Solution>
                  <Project Path="Core/Core.csproj" />
                  <Project Path="App/App.csproj" />
                </Solution>
                """);
            File.WriteAllText(Path.Combine(core.FullName, "Core.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup><PackageReference Include="Newtonsoft.Json" Version="13.0.3" /></ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(core.FullName, "Serializer.cs"),
                """
                using Newtonsoft.Json;
                public static class Serializer
                {
                    public static string Serialize(object value) => JsonConvert.SerializeObject(value);
                }
                """);
            File.WriteAllText(Path.Combine(app.FullName, "App.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup><ProjectReference Include="../Core/Core.csproj" /></ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(app.FullName, "Caller.cs"),
                """public static class Caller { public static string Run() => Serializer.Serialize(1); }""");

            var result = await new RepositoryAnalyzer().AnalyzeAsync(repository.FullName, null, incremental: false);

            Assert.EndsWith("Sample.slnx", result.SolutionPath);
            Assert.Equal(2, result.ProjectCount);
            var package = Assert.Single(result.Packages, package => package.PackageId == "Newtonsoft.Json");
            Assert.Contains("Core", package.DirectProjects);
            Assert.Contains("App", package.TransitiveProjects);
            Assert.Contains(package.UsageHits, hit => hit.ProjectName == "Core" && hit.Symbol.Contains("SerializeObject"));
            Assert.Contains(package.UsageHits, hit =>
                hit.ProjectName == "App" && hit.Confidence == "medium-resolved-project-call-chain");

            using var report = JsonDocument.Parse(await File.ReadAllTextAsync(
                Path.Combine(repository.FullName, ".depgraph", "reports", "analysis.json")));
            Assert.Contains(report.RootElement.GetProperty("projectReferences").EnumerateArray(),
                reference => reference.GetProperty("SourceProject").GetString() == "App" &&
                             reference.GetProperty("TargetProject").GetString() == "Core");
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }
}
