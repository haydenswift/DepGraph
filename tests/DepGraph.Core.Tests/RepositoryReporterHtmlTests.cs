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

            var result = await new RepositoryReporter()
                .GenerateAsync(repository.FullName, null, "html");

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

            var path = await new RepositoryReporter().GenerateAsync(repository.FullName, null, "html");
            var html = await File.ReadAllTextAsync(path);
            Assert.DoesNotContain("</script><img src=x>", html);

            const string dataStart = "<script type=\"application/json\" id=\"depgraph-data\">";
            var start = html.IndexOf(dataStart, StringComparison.Ordinal) + dataStart.Length;
            var end = html.IndexOf("</script>", start, StringComparison.Ordinal);
            using var graph = JsonDocument.Parse(html[start..end]);
            Assert.Equal("</script><img src=x>", graph.RootElement.GetProperty("solution").GetString());
            Assert.False(graph.RootElement.GetProperty("architectureAvailable").GetBoolean());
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
}
