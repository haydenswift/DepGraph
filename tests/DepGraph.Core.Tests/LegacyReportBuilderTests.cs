namespace DepGraph.Core.Tests;

public sealed class LegacyReportBuilderTests
{
    [Fact]
    public void Build_PreservesDuplicateProjectIdentityAndOmitsAmbiguousUsage()
    {
        var evidence = new AnalysisEvidence(
            1, new(DateTimeOffset.UtcNow, "Example.sln", [new("test", "test", null)]),
            new("complete",
            [
                new("src/One/App.csproj", "App", "src/One/App.csproj", "csharp", "test"),
                new("src/Two/App.csproj", "App", "src/Two/App.csproj", "csharp", "test")
            ]),
            new("complete", []),
            new("complete",
            [
                new("nuget:example", "nuget", "Example",
                    new("complete",
                    [
                        new("src/One/App.csproj", "net9.0", "1.0", "direct", "test"),
                        new("src/One/App.csproj", "net10.0", "2.0", "transitive", "test")
                    ]),
                    new("partial",
                    [
                        new("src/One/App.csproj", null, "src/One/Code.cs", 1, "Example.Symbol",
                            "resolved-symbol", "observed", "high", "test")
                    ]))
            ]),
            new("unavailable", []), []);

        var report = LegacyReportBuilder.Build(evidence, Path.GetFullPath("."));

        Assert.Contains("src/One/App.csproj", report.Projects!);
        Assert.Contains("src/Two/App.csproj", report.Projects!);
        Assert.Empty(Assert.Single(report.Packages).UsageHits);
        Assert.Contains(report.WorkspaceWarnings!, warning => warning.Contains("varies by target"));
    }
}
