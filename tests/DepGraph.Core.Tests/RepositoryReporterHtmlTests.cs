using System.Text.Json;

namespace DepGraph.Core.Tests;

public sealed class RepositoryReporterHtmlTests
{
    [Fact]
    public async Task GenerateAsync_HtmlWritesStandaloneGraphInsideRepository()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-html-test");
        try
        {
            var reportDirectory = Path.Combine(repository.FullName, ".depgraph", "reports");
            Directory.CreateDirectory(reportDirectory);
            File.WriteAllText(
                Path.Combine(reportDirectory, "analysis.json"),
                """
                {
                  "schemaVersion": 1,
                  "solution": "Test.sln",
                  "analyzedAt": "2026-12-26T00:00:00Z",
                  "projectCount": 1,
                  "packageCount": 1,
                  "projects": ["Api", "Independent"],
                  "projectReferences": [{"SourceProject":"Api","TargetProject":"Independent"}],
                  "packages": [
                    {
                      "PackageId": "Newtonsoft.Json",
                      "ResolvedVersion": "13.0.3",
                      "DirectProjects": ["Api"],
                      "TransitiveProjects": [],
                      "UsageHits": [
                        {
                          "PackageId": "Newtonsoft.Json",
                          "ProjectName": "Api",
                          "File": "Program.cs",
                          "Line": 12,
                          "Symbol": "JsonConvert",
                          "Confidence": "high-symbol-resolved",
                          "IsDirect": true
                        }
                      ]
                    }
                  ],
                  "workspaceWarnings": []
                }
                """);

            var reporter = new RepositoryReporter();
            var reportPath = Path.Combine(reportDirectory, "dependency-graph.html");
            await File.WriteAllTextAsync(reportPath, "existing report");
            var previewGraph = reporter.GenerateGraphData(repository.FullName);
            Assert.Equal("existing report", await File.ReadAllTextAsync(reportPath));

            var result = await reporter.GenerateAsync(repository.FullName, null, "html");

            Assert.Equal(
                Path.Combine(reportDirectory, "dependency-graph.html"),
                result);
            Assert.True(File.Exists(result));

            var html = await File.ReadAllTextAsync(result);
            Assert.Contains("<title>DepGraph Dependency Report</title>", html);
            Assert.Contains("Newtonsoft.Json", html);
            Assert.Contains("Api", html);
            Assert.Contains("project:Api", html);
            Assert.Contains("package:Newtonsoft.Json", html);
            Assert.DoesNotContain("<script src=", html);
            const string dataStart = "<script type=\"application/json\" id=\"depgraph-data\">";
            var start = html.IndexOf(dataStart, StringComparison.Ordinal) + dataStart.Length;
            var end = html.IndexOf("</script>", start, StringComparison.Ordinal);
            Assert.Equal(previewGraph, html[start..end]);
            using var graph = JsonDocument.Parse(html[start..end]);
            Assert.Contains(graph.RootElement.GetProperty("nodes").EnumerateArray(),
                node => node.GetProperty("id").GetString() == "project:Independent");
            Assert.Contains(graph.RootElement.GetProperty("architectureEdges").EnumerateArray(),
                edge => edge.GetProperty("source").GetString() == "project:Api" &&
                        edge.GetProperty("target").GetString() == "project:Independent");
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task GenerateAsync_HtmlSafelyEmbedsReportDataAndFlagsOlderReports()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-html-data-test");
        try
        {
            var reportDirectory = Path.Combine(repository.FullName, ".depgraph", "reports");
            Directory.CreateDirectory(reportDirectory);
            File.WriteAllText(
                Path.Combine(reportDirectory, "analysis.json"),
                JsonSerializer.Serialize(new
                {
                    solution = "</script><img src=x>",
                    packages = Array.Empty<PackageProfile>()
                }));

            var reporter = new RepositoryReporter();
            var previewGraph = reporter.GenerateGraphData(repository.FullName);
            Assert.False(File.Exists(Path.Combine(reportDirectory, "dependency-graph.html")));
            var path = await reporter.GenerateAsync(repository.FullName, null, "html");
            var html = await File.ReadAllTextAsync(path);
            Assert.DoesNotContain("</script><img src=x>", html);

            const string dataStart = "<script type=\"application/json\" id=\"depgraph-data\">";
            var start = html.IndexOf(dataStart, StringComparison.Ordinal) + dataStart.Length;
            var end = html.IndexOf("</script>", start, StringComparison.Ordinal);
            Assert.Equal(previewGraph, html[start..end]);
            using var graph = JsonDocument.Parse(html[start..end]);
            Assert.Equal("</script><img src=x>", graph.RootElement.GetProperty("solution").GetString());
            Assert.False(graph.RootElement.GetProperty("architectureAvailable").GetBoolean());
            Assert.False(graph.RootElement.GetProperty("workspaceWarningsAvailable").GetBoolean());
            Assert.Equal(JsonValueKind.Null, graph.RootElement.GetProperty("analysisHealth").ValueKind);
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    [Fact]
    public void GenerateGraphData_RejectsMissingOrInvalidAnalysis()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-preview-invalid-test");
        try
        {
            var reporter = new RepositoryReporter();
            Assert.Throws<FileNotFoundException>(() => reporter.GenerateGraphData(repository.FullName));
            var reportDirectory = Path.Combine(repository.FullName, ".depgraph", "reports");
            Directory.CreateDirectory(reportDirectory);
            File.WriteAllText(Path.Combine(reportDirectory, "analysis.json"), """{"schemaVersion":2,"packages":[]}""");
            Assert.Throws<JsonException>(() => reporter.GenerateGraphData(repository.FullName));
            Assert.False(File.Exists(Path.Combine(reportDirectory, "dependency-graph.html")));
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task GenerateAsync_PackageFilterKeepsOnlyRelevantDependencyPaths()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-path-filter-test");
        try
        {
            var reportDirectory = Path.Combine(repository.FullName, ".depgraph", "reports");
            Directory.CreateDirectory(reportDirectory);
            var data = new
            {
                packages = new[] { new PackageProfile("Child", "2", ["App"], [], []) },
                vulnerabilityAudit = new NuGetVulnerabilityAudit(DateTimeOffset.UnixEpoch, 1,
                    [new("Child", "2", "App.csproj", "net10.0", "High", new Uri("https://example.test/a")),
                     new("Other", "1", "App.csproj", "net10.0", "Low", new Uri("https://example.test/b"))], null),
                dependencyGraphs = new[]
                {
                    new DependencyGraph("App", "App.csproj", "net10.0",
                        [new("Parent/1", "Parent", "1", "package"),
                         new("Child/2", "Child", "2", "package"),
                         new("Other/1", "Other", "1", "package")],
                        ["Parent/1", "Other/1"],
                        [new("Parent/1", "Child/2")], [])
                }
            };
            await File.WriteAllTextAsync(Path.Combine(reportDirectory, "analysis.json"), JsonSerializer.Serialize(data));
            var reporter = new RepositoryReporter();
            var json = await reporter.GenerateAsync(repository.FullName, "child", "json");
            using var document = JsonDocument.Parse(json);
            var advisories = document.RootElement.GetProperty("vulnerabilityAudit").GetProperty("Findings");
            Assert.Single(advisories.EnumerateArray());
            Assert.Equal("Child", advisories[0].GetProperty("PackageId").GetString());
            var nodes = document.RootElement.GetProperty("dependencyGraphs")[0].GetProperty("Nodes").EnumerateArray()
                .Select(node => node.GetProperty("Name").GetString() ?? throw new JsonException("Missing node name.")).ToArray();
            Assert.Equal(["Parent", "Child"], nodes);

            var path = await reporter.GenerateAsync(repository.FullName, "child", "html");
            var html = await File.ReadAllTextAsync(path);
            const string dataStart = "<script type=\"application/json\" id=\"depgraph-data\">";
            var start = html.IndexOf(dataStart, StringComparison.Ordinal) + dataStart.Length;
            var end = html.IndexOf("</script>", start, StringComparison.Ordinal);
            using var graph = JsonDocument.Parse(html[start..end]);
            var htmlAdvisories = graph.RootElement.GetProperty("vulnerabilityAudit").GetProperty("findings");
            Assert.Single(htmlAdvisories.EnumerateArray());
            Assert.Equal("Child", htmlAdvisories[0].GetProperty("packageId").GetString());
            var htmlNodes = graph.RootElement.GetProperty("dependencyGraphs")[0].GetProperty("nodes").EnumerateArray()
                .Select(node => node.GetProperty("name").GetString() ?? throw new JsonException("Missing node name.")).ToArray();
            Assert.Equal(nodes, htmlNodes);
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task GenerateAsync_HtmlSupportsPackageFilter()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-html-filter-test");
        try
        {
            var reportDirectory = Path.Combine(repository.FullName, ".depgraph", "reports");
            Directory.CreateDirectory(reportDirectory);
            File.WriteAllText(
                Path.Combine(reportDirectory, "analysis.json"),
                JsonSerializer.Serialize(new
                {
                    schemaVersion = 1,
                    solution = "Test.sln",
                    analyzedAt = "2026-12-26T00:00:00Z",
                    projectCount = 2,
                    packageCount = 2,
                    packages = new[]
                    {
                        new
                        {
                            PackageId = "Newtonsoft.Json",
                            ResolvedVersion = "13.0.3",
                            DirectProjects = new[] { "Api" },
                            TransitiveProjects = Array.Empty<string>(),
                            UsageHits = Array.Empty<UsageHit>()
                        },
                        new
                        {
                            PackageId = "xunit",
                            ResolvedVersion = "2.9.3",
                            DirectProjects = new[] { "Tests" },
                            TransitiveProjects = Array.Empty<string>(),
                            UsageHits = Array.Empty<UsageHit>()
                        }
                    },
                    workspaceWarnings = Array.Empty<string>()
                }));

            var result = await new RepositoryReporter()
                .GenerateAsync(repository.FullName, "Newtonsoft.Json", "html");
            var html = await File.ReadAllTextAsync(result);

            Assert.Contains("Newtonsoft.Json", html);
            Assert.DoesNotContain("package:xunit", html);
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task GenerateAsync_HtmlKeepsHealthDataWhenFilteringPackages()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-html-health-test");
        try
        {
            var reportDirectory = Path.Combine(repository.FullName, ".depgraph", "reports");
            Directory.CreateDirectory(reportDirectory);
            File.WriteAllText(Path.Combine(reportDirectory, "analysis.json"),
                """
                {"packages":[],"workspaceWarnings":["Workspace problem"],"analysisHealth":{
                  "ProjectOutcomes":[
                    {"Name":"App","Path":"src/App.csproj","Status":"analyzed","Reason":null,"PackageAssetsPresent":true},
                    {"Name":"Skipped","Path":null,"Status":"skipped","Reason":"Missing path","PackageAssetsPresent":null}
                  ],
                  "RestoreWarnings":["warning NU0000: restore problem"]
                }}
                """);

            var reporter = new RepositoryReporter();
            var path = await reporter.GenerateAsync(repository.FullName, "Missing", "html");
            var html = await File.ReadAllTextAsync(path);
            const string dataStart = "<script type=\"application/json\" id=\"depgraph-data\">";
            var start = html.IndexOf(dataStart, StringComparison.Ordinal) + dataStart.Length;
            var end = html.IndexOf("</script>", start, StringComparison.Ordinal);
            using var graph = JsonDocument.Parse(html[start..end]);
            var health = graph.RootElement.GetProperty("analysisHealth");
            Assert.Equal(2, health.GetProperty("projectOutcomes").GetArrayLength());
            Assert.Equal("Missing path", health.GetProperty("projectOutcomes")[1].GetProperty("reason").GetString());
            Assert.Contains("restore problem", health.GetProperty("restoreWarnings")[0].GetString());
            Assert.True(graph.RootElement.GetProperty("workspaceWarningsAvailable").GetBoolean());
            var json = await reporter.GenerateAsync(repository.FullName, null, "json");
            var parsed = AnalysisDocument.Parse(System.Text.Encoding.UTF8.GetBytes(json));
            Assert.Equal(2, parsed.AnalysisHealth!.ProjectOutcomes.Count);
            Assert.Contains("Restore warning:", await reporter.GenerateAsync(repository.FullName, null, "text"));
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }
}
