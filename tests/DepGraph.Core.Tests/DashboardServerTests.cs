using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.IO.Compression;
using DepGraph.Api;

namespace DepGraph.Core.Tests;

public sealed class DashboardServerTests
{
    [Fact]
    public async Task Server_ProtectsPrivacySettingsAndBlocksUnapprovedRefresh()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-privacy-dashboard-");
        try
        {
            await using var server = await DashboardServer.StartAsync(
                repository.FullName, null, null, new Uri("http://127.0.0.1:11434"), 0);
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                BaseAddress = new Uri(server.Address)
            };
            var html = await client.GetStringAsync("/");
            var token = Regex.Match(html, "<meta name=\"depgraph-token\" content=\"([^\"]+)\">").Groups[1].Value;
            client.DefaultRequestHeaders.Add("Origin", server.Address);
            using var unauthorized = await client.GetAsync("/api/privacy");
            Assert.Equal(HttpStatusCode.Forbidden, unauthorized.StatusCode);
            client.DefaultRequestHeaders.Add("X-DepGraph-Token", token);
            using var blocked = await client.PostAsync("/api/privacy/osv/refresh", null);
            Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
            Assert.Contains("disabled", await blocked.Content.ReadAsStringAsync());
            using var saved = await client.PutAsJsonAsync("/api/privacy",
                new { osvLookupEnabled = false, osvDownloadEnabled = false, mcpRemediationEnabled = false });
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            using var status = JsonDocument.Parse(await client.GetStringAsync("/api/privacy"));
            Assert.False(status.RootElement.GetProperty("settings").GetProperty("osvLookupEnabled").GetBoolean());
            Assert.False(status.RootElement.GetProperty("settings").GetProperty("mcpRemediationEnabled").GetBoolean());
            Assert.True(status.RootElement.GetProperty("settings").GetProperty("externalNugetCacheEnabled").GetBoolean());
            Assert.False(status.RootElement.GetProperty("datasetAvailable").GetBoolean());
            using var legacySave = await client.PutAsJsonAsync("/api/privacy",
                new { osvLookupEnabled = true, osvDownloadEnabled = false });
            Assert.Equal(HttpStatusCode.OK, legacySave.StatusCode);
            using var afterLegacySave = JsonDocument.Parse(await client.GetStringAsync("/api/privacy"));
            Assert.False(afterLegacySave.RootElement.GetProperty("settings").GetProperty("mcpRemediationEnabled").GetBoolean());
        }
        finally { repository.Delete(recursive: true); }
    }

    [Fact]
    public async Task Server_ServesDashboardAndProtectsUpgradeEndpoints()
    {
        var analysis = new AnalysisDocument
        {
            Packages = [new PackageProfile("Example.Package", "1.0", ["App"], [], [])]
        };
        await using var server = await DashboardServer.StartAsync(
            Directory.GetCurrentDirectory(), analysis, "test-model", new Uri("http://127.0.0.1:11434/v1/chat/completions"), 0);
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            BaseAddress = new Uri(server.Address)
        };
        var html = await client.GetStringAsync("/");
        var match = Regex.Match(html, "<meta name=\"depgraph-token\" content=\"([^\"]+)\">");
        Assert.True(match.Success);

        using var openApi = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        Assert.True(openApi.RootElement.GetProperty("paths").TryGetProperty("/api/upgrade-context", out _));
        Assert.True(openApi.RootElement.GetProperty("paths").TryGetProperty("/api/upgrade-plan", out _));
        Assert.True(openApi.RootElement.GetProperty("paths").TryGetProperty("/api/upgrade-bundle", out _));

        var body = new { packageId = "Example.Package", targetVersion = "2.0" };
        client.DefaultRequestHeaders.Add("Origin", server.Address);
        using var missingToken = await client.PostAsJsonAsync("/api/upgrade-context", body);
        Assert.Equal(HttpStatusCode.Forbidden, missingToken.StatusCode);

        client.DefaultRequestHeaders.Add("X-DepGraph-Token", match.Groups[1].Value);
        using var badOrigin = new HttpRequestMessage(HttpMethod.Post, "/api/upgrade-context")
        {
            Content = JsonContent.Create(body)
        };
        badOrigin.Headers.Add("Origin", "http://example.invalid");
        using var rejectedOrigin = await client.SendAsync(badOrigin);
        Assert.Equal(HttpStatusCode.Forbidden, rejectedOrigin.StatusCode);

        using var badHost = new HttpRequestMessage(HttpMethod.Get, "/");
        badHost.Headers.Host = "example.invalid";
        using var rejectedHost = await client.SendAsync(badHost);
        Assert.Equal(HttpStatusCode.Forbidden, rejectedHost.StatusCode);

        using var response = await client.PostAsJsonAsync("/api/upgrade-context", body);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("AI upgrade planning is not currently available", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Server_DownloadsPackageContextBundleWithoutRequiringAi()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-bundle-");
        try
        {
            const string marker = "<!-- Generated by DepGraph; overwritten on analysis. -->";
            var packageDirectory = Path.Combine(repository.FullName, ".depgraph", "knowledge", "Example.Package");
            var references = Path.Combine(packageDirectory, "references");
            Directory.CreateDirectory(references);
            await File.WriteAllTextAsync(Path.Combine(packageDirectory, "SKILL.md"), $"{marker}\n# Example.Package");
            await File.WriteAllTextAsync(Path.Combine(references, "usage.md"), $"{marker}\nUsage details");
            await File.WriteAllTextAsync(Path.Combine(references, "dependency-paths.md"), $"{marker}\nDependency paths");
            await File.WriteAllTextAsync(Path.Combine(references, "vulnerabilities.md"), $"{marker}\nAdvisories");

            await using var server = await DashboardServer.StartAsync(repository.FullName,
                new AnalysisDocument
                {
                    Packages = [new PackageProfile("Example.Package", "1.0", [], [], [])]
                },
                null, new Uri("http://127.0.0.1:11434/v1/chat/completions"), 0);
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                BaseAddress = new Uri(server.Address)
            };
            var html = await client.GetStringAsync("/");
            var token = Regex.Match(html, "<meta name=\"depgraph-token\" content=\"([^\"]+)\">").Groups[1].Value;
            client.DefaultRequestHeaders.Add("Origin", server.Address);

            using var missingToken = await client.PostAsJsonAsync("/api/upgrade-bundle",
                new { packageId = "Example.Package" });
            Assert.Equal(HttpStatusCode.Forbidden, missingToken.StatusCode);

            client.DefaultRequestHeaders.Add("X-DepGraph-Token", token);
            using var response = await client.PostAsJsonAsync("/api/upgrade-bundle",
                new { packageId = "Example.Package" });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("Example.Package-ai-context.zip",
                response.Content.Headers.ContentDisposition?.FileName);

            await using var stream = await response.Content.ReadAsStreamAsync();
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var entries = archive.Entries.ToDictionary(entry => entry.FullName);
            Assert.Equal(["HANDOFF.md", "SKILL.md", "references/dependency-paths.md",
                    "references/usage.md", "references/vulnerabilities.md"],
                entries.Keys.OrderBy(name => name, StringComparer.Ordinal).ToArray());
            using var handoff = new StreamReader(entries["HANDOFF.md"].Open());
            var handoffText = await handoff.ReadToEndAsync();
            Assert.Contains("transitive package", handoffText);
            Assert.Contains("trusted current sources", handoffText);
            Assert.Contains("profile.json", handoffText);

            using var unknownPackage = await client.PostAsJsonAsync("/api/upgrade-bundle",
                new { packageId = "Unknown.Package" });
            Assert.Equal(HttpStatusCode.BadRequest, unknownPackage.StatusCode);

            await File.WriteAllTextAsync(Path.Combine(references, "usage.md"), "Unmarked user content");
            using var unmarkedFile = await client.PostAsJsonAsync("/api/upgrade-bundle",
                new { packageId = "Example.Package" });
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unmarkedFile.StatusCode);
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Server_AnalyzesAndRefreshesLimitedReport()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-dashboard-analysis-");
        try
        {
            var root = repository.FullName;
            await File.WriteAllTextAsync(Path.Combine(root, "NuGet.Config"),
                """<configuration><packageSources><clear /></packageSources></configuration>""");
            await File.WriteAllTextAsync(Path.Combine(root, "Example.csproj"),
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><NuGetAudit>false</NuGetAudit></PropertyGroup></Project>""");
            await File.WriteAllTextAsync(Path.Combine(root, "Example.slnx"),
                """<Solution><Project Path="Example.csproj" /></Solution>""");
            await File.WriteAllTextAsync(Path.Combine(root, "Example.cs"), "public class Example { }");
            await new RepositoryInitializer().InitializeAsync(root, null);
            await using var server = await DashboardServer.StartAsync(
                root, null, null, new Uri("http://127.0.0.1:11434/v1/chat/completions"), 0);
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                BaseAddress = new Uri(server.Address)
            };
            var html = await client.GetStringAsync("/");
            var token = Regex.Match(html, "<meta name=\"depgraph-token\" content=\"([^\"]+)\">").Groups[1].Value;
            client.DefaultRequestHeaders.Add("Origin", server.Address);
            client.DefaultRequestHeaders.Add("X-DepGraph-Token", token);
            using var start = await client.PostAsync("/api/analysis", null);
            Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            string? status;
            string? error;
            do
            {
                await Task.Delay(50, timeout.Token);
                using var response = await client.GetAsync("/api/analysis", timeout.Token);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
                status = json.RootElement.GetProperty("status").GetString();
                error = json.RootElement.GetProperty("error").GetString();
            } while (status == "running");

            Assert.True(status == "completed", error);
            Assert.Contains("name=\"depgraph-analyzed\" content=\"true\"", await client.GetStringAsync("/"));
            var report = AnalysisDocument.Parse(await File.ReadAllBytesAsync(
                Path.Combine(root, ".depgraph", "reports", "analysis.json")));
            Assert.False(report.PackageContextAvailable);
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Server_DoesNotBundleStaleContextForNewAnalysis()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-stale-bundle-");
        try
        {
            var packageDirectory = Path.Combine(repository.FullName, ".depgraph", "knowledge", "Example.Package");
            Directory.CreateDirectory(packageDirectory);
            await File.WriteAllTextAsync(Path.Combine(packageDirectory, "SKILL.md"),
                "<!-- Generated by DepGraph; overwritten on analysis. -->\nOld context");
            await using var server = await DashboardServer.StartAsync(repository.FullName,
                new AnalysisDocument
                {
                    Packages = [new PackageProfile("Example.Package", "1.0", [], [], [])],
                    PackageContextAvailable = false
                },
                null, new Uri("http://127.0.0.1:11434/v1/chat/completions"), 0);
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                BaseAddress = new Uri(server.Address)
            };
            var html = await client.GetStringAsync("/");
            var token = Regex.Match(html, "<meta name=\"depgraph-token\" content=\"([^\"]+)\">").Groups[1].Value;
            client.DefaultRequestHeaders.Add("Origin", server.Address);
            client.DefaultRequestHeaders.Add("X-DepGraph-Token", token);
            using var response = await client.PostAsJsonAsync("/api/upgrade-bundle", new { packageId = "Example.Package" });
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Contains("Package context was not generated", await response.Content.ReadAsStringAsync());
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    [Fact(Skip = "Repository analysis is being rebuilt.")]
    public async Task Server_AnalyzesInitializedRepositoryAndRefreshesDashboard()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-dashboard-");
        try
        {
            var root = repository.FullName;
            Directory.CreateDirectory(Path.Combine(root, "feed"));
            using (var package = ZipFile.Open(Path.Combine(root, "feed", "depgraph.dashboard.test.1.0.0.nupkg"), ZipArchiveMode.Create))
            using (var writer = new StreamWriter(package.CreateEntry("depgraph.dashboard.test.nuspec").Open()))
                writer.Write("""
                    <?xml version="1.0"?>
                    <package><metadata><id>depgraph.dashboard.test</id><version>1.0.0</version>
                    <authors>DepGraph</authors><description>Local test package</description></metadata></package>
                    """);
            await File.WriteAllTextAsync(Path.Combine(root, "NuGet.Config"),
                """<configuration><packageSources><clear /><add key="local" value="./feed" /></packageSources><config><add key="globalPackagesFolder" value="./cache" /></config></configuration>""");
            await File.WriteAllTextAsync(Path.Combine(root, "Example.csproj"),
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include="depgraph.dashboard.test" Version="1.0.0" /></ItemGroup></Project>""");
            await File.WriteAllTextAsync(Path.Combine(root, "Example.slnx"),
                """<Solution><Project Path="Example.csproj" /></Solution>""");
            await new RepositoryInitializer().InitializeAsync(root, Path.Combine(root, "Example.slnx"));
            await using var server = await DashboardServer.StartAsync(
                root, null, "test-model", new Uri("http://127.0.0.1:11434/v1/chat/completions"), 0);
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                BaseAddress = new Uri(server.Address)
            };
            var initialHtml = await client.GetStringAsync("/");
            Assert.Contains("name=\"depgraph-analyzed\" content=\"false\"", initialHtml);
            Assert.Contains("name=\"depgraph-ai-enabled\" content=\"true\"", initialHtml);
            var token = Regex.Match(initialHtml, "<meta name=\"depgraph-token\" content=\"([^\"]+)\">").Groups[1].Value;
            Assert.NotEmpty(token);
            client.DefaultRequestHeaders.Add("Origin", server.Address);
            client.DefaultRequestHeaders.Add("X-DepGraph-Token", token);
            using (var saved = await client.PutAsJsonAsync("/api/integrations/ollama",
                new { enabled = true, model = "saved-model", endpoint = "http://127.0.0.1:11434" }))
                Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            client.DefaultRequestHeaders.Remove("Origin");
            using (var statusWithoutOrigin = await client.GetAsync("/api/analysis"))
                Assert.Equal(HttpStatusCode.OK, statusWithoutOrigin.StatusCode);
            client.DefaultRequestHeaders.Add("Origin", server.Address);
            using var disabledAi = await client.PostAsJsonAsync("/api/upgrade-context",
                new { packageId = "depgraph.dashboard.test", targetVersion = "2.0" });
            Assert.Equal(HttpStatusCode.ServiceUnavailable, disabledAi.StatusCode);

            var skill = Path.Combine(root, ".depgraph", "knowledge", "depgraph.dashboard.test", "SKILL.md");
            string? oldPreviewId = null;
            for (var run = 0; run < 2; run++)
            {
                using var start = await client.PostAsync("/api/analysis", null);
                Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
                using var duplicate = await client.PostAsync("/api/analysis", null);
                Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                string? status;
                string? error;
                do
                {
                    await Task.Delay(200, timeout.Token);
                    using var response = await client.GetAsync("/api/analysis", timeout.Token);
                    response.EnsureSuccessStatusCode();
                    using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
                    status = json.RootElement.GetProperty("status").GetString();
                    error = json.RootElement.GetProperty("error").GetString();
                } while (status == "running");
                Assert.True(status == "completed", error);
                Assert.True(File.Exists(skill));
                Assert.Contains("[complete NuGet why output](references/dependency-paths.md)",
                    await File.ReadAllTextAsync(skill));
                Assert.True(File.Exists(Path.Combine(root, ".depgraph", "knowledge",
                    "depgraph.dashboard.test", "references", "dependency-paths.md")));
                Assert.True(File.Exists(Path.Combine(root, ".depgraph", "reports", "analysis.json")));
                Assert.True(File.Exists(Path.Combine(root, ".depgraph", "reports", "dependency-graph.html")));
                var updatedHtml = await client.GetStringAsync("/");
                Assert.Contains("name=\"depgraph-analyzed\" content=\"true\"", updatedHtml);
                Assert.Contains("depgraph.dashboard.test", updatedHtml);
                if (run == 0)
                {
                    using var previewResponse = await client.PostAsJsonAsync("/api/upgrade-context",
                        new { packageId = "depgraph.dashboard.test", targetVersion = "2.0" });
                    Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);
                    using var preview = JsonDocument.Parse(await previewResponse.Content.ReadAsStringAsync());
                    oldPreviewId = preview.RootElement.GetProperty("previewId").GetString();
                    await File.WriteAllTextAsync(skill, "Outdated knowledge");
                }
            }
            Assert.NotNull(oldPreviewId);
            using var stale = await client.PostAsJsonAsync("/api/upgrade-plan", new { previewId = oldPreviewId });
            Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
            using var integration = JsonDocument.Parse(await client.GetStringAsync("/api/integrations/ollama"));
            Assert.Equal("saved-model", integration.RootElement.GetProperty("saved").GetProperty("model").GetString());
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Server_ReportsAnalysisFailureAndKeepsExistingDashboard()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-dashboard-failure-");
        try
        {
            await new RepositoryInitializer().InitializeAsync(repository.FullName, null);
            var existing = new AnalysisDocument
            {
                Packages = [new PackageProfile("Previous.Package", "1.0", [], [], [])]
            };
            await using var server = await DashboardServer.StartAsync(repository.FullName, existing, null,
                new Uri("http://127.0.0.1:11434/v1/chat/completions"), 0);
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                BaseAddress = new Uri(server.Address)
            };
            var html = await client.GetStringAsync("/");
            Assert.Contains("name=\"depgraph-ai-enabled\" content=\"false\"", html);
            var token = Regex.Match(html, "<meta name=\"depgraph-token\" content=\"([^\"]+)\">").Groups[1].Value;
            client.DefaultRequestHeaders.Add("Origin", server.Address);
            client.DefaultRequestHeaders.Add("X-DepGraph-Token", token);
            using var disabledAi = await client.PostAsJsonAsync("/api/upgrade-context",
                new { packageId = "Previous.Package", targetVersion = "2.0" });
            Assert.Equal(HttpStatusCode.ServiceUnavailable, disabledAi.StatusCode);
            using var start = await client.PostAsync("/api/analysis", null);
            Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            string? status;
            string? error;
            do
            {
                await Task.Delay(50, timeout.Token);
                using var response = await client.GetAsync("/api/analysis", timeout.Token);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
                status = json.RootElement.GetProperty("status").GetString();
                error = json.RootElement.GetProperty("error").GetString();
            } while (status == "running");
            Assert.Equal("failed", status);
            Assert.Contains("No .sln or .slnx", error);
            Assert.Contains("Previous.Package", await client.GetStringAsync("/"));
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }
}
