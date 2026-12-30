using System.IO.Compression;
using System.Text;
using System.Text.Json;
using DepGraph.Core;

namespace DepGraph.Core.Tests;

public sealed class OsvAuditCollectorTests
{
    public static IEnumerable<object[]> MatchingCases()
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Osv", "matching.json")));
        return json.RootElement.EnumerateArray().Select(item => new object[]
        {
            item.GetProperty("version").GetString()!,
            item.GetProperty("affected").GetRawText(),
            item.GetProperty("expected").GetString()!
        }).ToArray();
    }

    [Theory]
    [MemberData(nameof(MatchingCases))]
    public void Match_HandlesBoundariesAndUncertainty(string version, string json, string expected)
    {
        using var entry = JsonDocument.Parse(json);
        var result = OsvAuditCollector.Match(OsvAuditCollector.ParseVersion(version)!, [entry.RootElement]);
        var actual = result switch
        {
            OsvAuditCollector.MatchResult.Affected => "affected",
            OsvAuditCollector.MatchResult.NotMatched => "not_matched",
            _ => "unknown"
        };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task Analysis_RecordsLocalOsvFindingsInTheGraph()
    {
        var root = Directory.CreateTempSubdirectory("depgraph-osv-graph-");
        try
        {
            WriteArchive(root.FullName,
                """
                {"id":"GHSA-test","database_specific":{"severity":"HIGH"},"affected":[
                  {"package":{"ecosystem":"NuGet","name":"Example.Package"},
                   "ranges":[{"type":"ECOSYSTEM","events":[{"introduced":"0"},{"fixed":"2.0.0"}]}]}]}
                """,
                """
                {"id":"GHSA-withdrawn","withdrawn":"2025-01-01T00:00:00Z","affected":[
                  {"package":{"ecosystem":"NuGet","name":"Example.Package"},
                   "ranges":[{"type":"ECOSYSTEM","events":[{"introduced":"0"}]}]}]}
                """);
            var evidence = Evidence();
            await new RepositoryAnalyzer(new FakeAnalyzer(evidence)).AnalyzeAsync(root.FullName, null, false);
            var report = AnalysisDocument.Parse(await File.ReadAllBytesAsync(
                Path.Combine(root.FullName, ".depgraph", "reports", "analysis.json")));
            var audit = Assert.IsType<NuGetVulnerabilityAudit>(report.VulnerabilityAudit);
            Assert.Equal("Local OSV NuGet dataset", audit.Source);
            Assert.NotNull(audit.DatasetUpdatedAt);
            Assert.Null(audit.Error);
            var finding = Assert.Single(audit.Findings);
            Assert.Equal("Example.Package", finding.PackageId);
            Assert.Equal("1.0.0", finding.Version);
            Assert.Equal("App.csproj", finding.ProjectPath);
            Assert.Equal("net10.0", finding.Framework);
            Assert.Equal("https://osv.dev/vulnerability/GHSA-test", finding.Advisory.ToString());
            using var graph = JsonDocument.Parse(new RepositoryReporter().GenerateGraphData(report));
            Assert.Single(graph.RootElement.GetProperty("vulnerabilityAudit").GetProperty("findings").EnumerateArray());
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task MissingDisabledAndMalformedDatasetAreReportedAsIncomplete()
    {
        var root = Directory.CreateTempSubdirectory("depgraph-osv-incomplete-");
        try
        {
            var missing = await OsvAuditCollector.CheckAsync(root.FullName, Evidence());
            Assert.Contains("No local OSV", missing.Error);
            WriteArchive(root.FullName, """{"id":"GHSA-test","affected":[]}""");
            var settings = Path.Combine(root.FullName, ".depgraph", "privacy.json");
            await File.WriteAllTextAsync(settings, """{"osvLookupEnabled":false,"osvDownloadEnabled":false}""");
            var disabled = await OsvAuditCollector.CheckAsync(root.FullName, Evidence());
            Assert.Contains("disabled", disabled.Error);
            await File.WriteAllTextAsync(settings, "null");
            var invalid = await OsvAuditCollector.CheckAsync(root.FullName, Evidence());
            Assert.Contains("invalid", invalid.Error);
            File.Delete(settings);
            WriteArchive(root.FullName, """{"id":"GHSA-test","affected":[null]}""");
            var malformed = await OsvAuditCollector.CheckAsync(root.FullName, Evidence());
            Assert.Contains("invalid", malformed.Error);
            Assert.Empty(malformed.Findings);
        }
        finally { root.Delete(recursive: true); }
    }

    private static AnalysisEvidence Evidence() => new(
        1, new(DateTimeOffset.UtcNow, "Example.sln", [new("test", "test", null)]),
        new("complete", [new("app", "App", "App.csproj", "csharp", "test")]),
        new("complete", []),
        new("complete", [new("nuget:example.package", "nuget", "Example.Package",
            new("complete", [new("app", "net10.0", "1.0.0", "direct", "test"),
                new("app", "net9.0", "2.0.0", "direct", "test")]), new("complete", []))]),
        new("unavailable", []), []);

    private static void WriteArchive(string root, params string[] records)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, ".depgraph", "osv"));
        using var stream = File.Create(Path.Combine(directory.FullName, "nuget.zip"));
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        for (var index = 0; index < records.Length; index++)
        {
            using var writer = new StreamWriter(archive.CreateEntry($"{index}.json").Open(), new UTF8Encoding(false));
            writer.Write(records[index]);
        }
    }

    private sealed class FakeAnalyzer(AnalysisEvidence evidence) : ISourceAnalyzer
    {
        public Task<AnalysisEvidence> AnalyzeAsync(string rootDirectory, string? entryPoint, Action<string>? progress) =>
            Task.FromResult(evidence);
    }
}
