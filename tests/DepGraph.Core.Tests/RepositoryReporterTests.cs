using System.Text.Json;

namespace DepGraph.Core.Tests;

public sealed class RepositoryReporterTests
{
    [Fact]
    public async Task GenerateAsync_TextFiltersByPackage()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-report-test");
        try
        {
            WriteAnalysis(repository.FullName);

            var report = await new RepositoryReporter()
                .GenerateAsync(repository.FullName, "Newtonsoft.Json", "text");

            Assert.Contains("Newtonsoft.Json 13.0.3", report);
            Assert.DoesNotContain("xunit", report);
            Assert.Contains("Usage sites: 1", report);
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task GenerateAsync_JsonReturnsOneFilteredPackage()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-report-json-test");
        try
        {
            WriteAnalysis(repository.FullName);

            var report = await new RepositoryReporter()
                .GenerateAsync(repository.FullName, "Newtonsoft.Json", "json");

            using var document = JsonDocument.Parse(report);
            var packages = document.RootElement.GetProperty("packages");
            Assert.Equal(1, packages.GetArrayLength());
            Assert.Equal("Newtonsoft.Json", packages[0].GetProperty("PackageId").GetString());
            Assert.Equal(1, document.RootElement.GetProperty("packageCount").GetInt32());
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task GenerateAsync_RejectsUnsupportedFormat()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            new RepositoryReporter().GenerateAsync(
                Directory.GetCurrentDirectory(),
                null,
                "xml"));
    }

    [Fact]
    public async Task GenerateAsync_ReportsMissingPackageInTextAndJson()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-report-missing-test");
        try
        {
            WriteAnalysis(repository.FullName);
            var reporter = new RepositoryReporter();

            var text = await reporter.GenerateAsync(repository.FullName, "Missing.Package", "text");
            var json = await reporter.GenerateAsync(repository.FullName, "Missing.Package", "json");

            Assert.Contains("was not found", text);
            using var document = JsonDocument.Parse(json);
            Assert.Equal(0, document.RootElement.GetProperty("packageCount").GetInt32());
            Assert.Equal(0, document.RootElement.GetProperty("packages").GetArrayLength());
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    private static void WriteAnalysis(string repository)
    {
        var reportDirectory = Path.Combine(repository, ".depgraph", "reports");
        Directory.CreateDirectory(reportDirectory);

        File.WriteAllText(
            Path.Combine(reportDirectory, "analysis.json"),
            """
            {
              "schemaVersion": 1,
              "solution": "Test.sln",
              "analyzedAt": "2026-12-26T00:00:00Z",
              "projectCount": 2,
              "packageCount": 2,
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
                      "Symbol": "JsonConvert.DeserializeObject",
                      "Confidence": "high-symbol-resolved",
                      "IsDirect": true
                    }
                  ]
                },
                {
                  "PackageId": "xunit",
                  "ResolvedVersion": "2.9.3",
                  "DirectProjects": ["Tests"],
                  "TransitiveProjects": [],
                  "UsageHits": []
                }
              ],
              "workspaceWarnings": []
            }
            """);
    }
}
