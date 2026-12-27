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
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var preview = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("test-model", preview.RootElement.GetProperty("model").GetString());
        Assert.Equal("http://127.0.0.1:11434/v1/chat/completions",
            preview.RootElement.GetProperty("endpoint").GetString());
        Assert.False(string.IsNullOrEmpty(preview.RootElement.GetProperty("previewId").GetString()));
    }

    [Fact]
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
                Assert.Contains("## NuGet why analysis", await File.ReadAllTextAsync(skill));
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
