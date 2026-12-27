using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DepGraph.Api;

namespace DepGraph.Core.Tests;

public sealed class OllamaIntegrationTests
{
    private static readonly Uri DefaultEndpoint = new("http://127.0.0.1:11434/v1/chat/completions");
    private static readonly AnalysisDocument Analysis = new()
    {
        Packages = [new PackageProfile("Example.Package", "1.0", ["App"], [], [])]
    };

    [Fact]
    public async Task Settings_PersistRestartInvalidatePreviewsAndDisable()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-integration-");
        try
        {
            Directory.CreateDirectory(Path.Combine(repository.FullName, ".depgraph"));
            string previewId;
            await using (var server = await DashboardServer.StartAsync(repository.FullName, Analysis, null, DefaultEndpoint, 0))
            using (var client = await AuthorizedClientAsync(server))
            {
                using var noToken = new HttpClient { BaseAddress = new Uri(server.Address) };
                using var unauthorized = await noToken.GetAsync("/api/integrations/ollama");
                Assert.Equal(HttpStatusCode.Forbidden, unauthorized.StatusCode);
                using var badOrigin = new HttpRequestMessage(HttpMethod.Put, "/api/integrations/ollama")
                {
                    Content = JsonContent.Create(new { enabled = true, model = "one", endpoint = DefaultEndpoint.ToString() })
                };
                badOrigin.Headers.Add("Origin", "http://example.invalid");
                using var rejectedOrigin = await client.SendAsync(badOrigin);
                Assert.Equal(HttpStatusCode.Forbidden, rejectedOrigin.StatusCode);

                using var invalid = await client.PutAsJsonAsync("/api/integrations/ollama",
                    new { enabled = true, model = "one", endpoint = "http://example.com" });
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
                using var missingEnabled = await client.PutAsJsonAsync("/api/integrations/ollama",
                    new { model = "one", endpoint = "http://127.0.0.1:11434" });
                Assert.Equal(HttpStatusCode.BadRequest, missingEnabled.StatusCode);
                Assert.False(File.Exists(Path.Combine(repository.FullName, ".depgraph", "integrations.db")));

                using var saved = await client.PutAsJsonAsync("/api/integrations/ollama",
                    new { enabled = true, model = "one", endpoint = "http://127.0.0.1:11434" });
                Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
                using var savedJson = JsonDocument.Parse(await saved.Content.ReadAsStringAsync());
                Assert.Equal("one", savedJson.RootElement.GetProperty("active").GetProperty("model").GetString());
                Assert.Equal(DefaultEndpoint.ToString(), savedJson.RootElement.GetProperty("active").GetProperty("endpoint").GetString());

                using var preview = await client.PostAsJsonAsync("/api/upgrade-context",
                    new { packageId = "Example.Package", targetVersion = "2.0" });
                Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
                using var previewJson = JsonDocument.Parse(await preview.Content.ReadAsStringAsync());
                previewId = previewJson.RootElement.GetProperty("previewId").GetString()!;

                using var changed = await client.PutAsJsonAsync("/api/integrations/ollama",
                    new { enabled = true, model = "two", endpoint = DefaultEndpoint.ToString() });
                Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
                using var stale = await client.PostAsJsonAsync("/api/upgrade-plan", new { previewId });
                Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
            }

            await using (var server = await DashboardServer.StartAsync(repository.FullName, Analysis, null, DefaultEndpoint, 0))
            using (var client = await AuthorizedClientAsync(server))
            {
                using var loaded = JsonDocument.Parse(await client.GetStringAsync("/api/integrations/ollama"));
                Assert.Equal("two", loaded.RootElement.GetProperty("active").GetProperty("model").GetString());
                using var disabled = await client.PutAsJsonAsync("/api/integrations/ollama",
                    new { enabled = false, model = "two", endpoint = DefaultEndpoint.ToString() });
                Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
                using var context = await client.PostAsJsonAsync("/api/upgrade-context",
                    new { packageId = "Example.Package", targetVersion = "2.0" });
                Assert.Equal(HttpStatusCode.ServiceUnavailable, context.StatusCode);
            }

            await using (var server = await DashboardServer.StartAsync(repository.FullName, Analysis, null, DefaultEndpoint, 0))
            using (var client = await AuthorizedClientAsync(server))
            {
                using var loaded = JsonDocument.Parse(await client.GetStringAsync("/api/integrations/ollama"));
                Assert.Equal(JsonValueKind.Null, loaded.RootElement.GetProperty("active").ValueKind);
                Assert.False(loaded.RootElement.GetProperty("saved").GetProperty("enabled").GetBoolean());
            }
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ConnectionTest_ReportsUnreachableServer()
    {
        var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        var port = ((IPEndPoint)socket.LocalEndpoint).Port;
        socket.Stop();
        var repository = Directory.CreateTempSubdirectory("depgraph-integration-offline-");
        try
        {
            await using var server = await DashboardServer.StartAsync(repository.FullName, null, null, DefaultEndpoint, 0);
            using var client = await AuthorizedClientAsync(server);
            using var response = await client.PostAsJsonAsync("/api/integrations/ollama/test",
                new { enabled = true, model = "example", endpoint = $"http://127.0.0.1:{port}" });
            Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Contains("Could not connect", json.RootElement.GetProperty("detail").GetString());
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CommandLineOverride_RemainsActiveWhileSavingAndDoesNotPersist()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-integration-override-");
        try
        {
            Directory.CreateDirectory(Path.Combine(repository.FullName, ".depgraph"));
            await using (var server = await DashboardServer.StartAsync(repository.FullName, Analysis, "cli-model", DefaultEndpoint, 0))
            using (var client = await AuthorizedClientAsync(server))
            {
                using var result = await client.PutAsJsonAsync("/api/integrations/ollama",
                    new { enabled = true, model = "saved-model", endpoint = DefaultEndpoint.ToString() });
                Assert.Equal(HttpStatusCode.OK, result.StatusCode);
                using var json = JsonDocument.Parse(await result.Content.ReadAsStringAsync());
                Assert.True(json.RootElement.GetProperty("commandLineOverride").GetBoolean());
                Assert.Equal("cli-model", json.RootElement.GetProperty("active").GetProperty("model").GetString());
                Assert.Equal("saved-model", json.RootElement.GetProperty("saved").GetProperty("model").GetString());
            }
            await using (var server = await DashboardServer.StartAsync(repository.FullName, Analysis, null, DefaultEndpoint, 0))
            using (var client = await AuthorizedClientAsync(server))
            using (var json = JsonDocument.Parse(await client.GetStringAsync("/api/integrations/ollama")))
                Assert.Equal("saved-model", json.RootElement.GetProperty("active").GetProperty("model").GetString());
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task EndpointOnlyOverride_UsesSavedModelAndEnabledState()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-endpoint-override-");
        try
        {
            Directory.CreateDirectory(Path.Combine(repository.FullName, ".depgraph"));
            var overrideEndpoint = new Uri("http://127.0.0.1:12345/v1/chat/completions");
            await using var server = await DashboardServer.StartAsync(repository.FullName, Analysis, null,
                overrideEndpoint, 0, endpointOverride: true);
            using var client = await AuthorizedClientAsync(server);
            using var initial = JsonDocument.Parse(await client.GetStringAsync("/api/integrations/ollama"));
            Assert.True(initial.RootElement.GetProperty("commandLineOverride").GetBoolean());
            Assert.Equal(JsonValueKind.Null, initial.RootElement.GetProperty("active").ValueKind);
            using var saved = await client.PutAsJsonAsync("/api/integrations/ollama",
                new { enabled = true, model = "saved-model", endpoint = DefaultEndpoint.ToString() });
            using var savedJson = JsonDocument.Parse(await saved.Content.ReadAsStringAsync());
            Assert.Equal("saved-model", savedJson.RootElement.GetProperty("active").GetProperty("model").GetString());
            Assert.Equal(overrideEndpoint.ToString(), savedJson.RootElement.GetProperty("active").GetProperty("endpoint").GetString());
            using var preview = await client.PostAsJsonAsync("/api/upgrade-context",
                new { packageId = "Example.Package", targetVersion = "2.0" });
            Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
            using var disabled = await client.PutAsJsonAsync("/api/integrations/ollama",
                new { enabled = false, model = "saved-model", endpoint = DefaultEndpoint.ToString() });
            using var disabledJson = JsonDocument.Parse(await disabled.Content.ReadAsStringAsync());
            Assert.Equal(JsonValueKind.Null, disabledJson.RootElement.GetProperty("active").ValueKind);
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("example", true)]
    [InlineData("missing", false)]
    public async Task ConnectionTest_OnlyReadsModelInventory(string model, bool available)
    {
        var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        var port = ((IPEndPoint)socket.LocalEndpoint).Port;
        socket.Stop();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var mock = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync().WaitAsync(timeout.Token);
            Assert.Equal("GET", context.Request.HttpMethod);
            Assert.Equal("/api/tags", context.Request.Url?.AbsolutePath);
            var bytes = Encoding.UTF8.GetBytes("""{"models":[{"name":"example:latest"}]}""");
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes, timeout.Token);
            context.Response.Close();
        }, timeout.Token);
        var repository = Directory.CreateTempSubdirectory("depgraph-integration-test-");
        try
        {
            await using var server = await DashboardServer.StartAsync(repository.FullName, null, null, DefaultEndpoint, 0);
            using var client = await AuthorizedClientAsync(server);
            using var response = await client.PostAsJsonAsync("/api/integrations/ollama/test",
                new { enabled = true, model, endpoint = $"http://127.0.0.1:{port}" }, timeout.Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            Assert.True(json.RootElement.GetProperty("serverReachable").GetBoolean());
            Assert.Equal(available, json.RootElement.GetProperty("modelAvailable").GetBoolean());
            Assert.False(json.RootElement.GetProperty("inferenceTested").GetBoolean());
            await mock;
            Assert.False(Directory.Exists(Path.Combine(repository.FullName, ".depgraph")));
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    private static async Task<HttpClient> AuthorizedClientAsync(DashboardServer server)
    {
        var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(server.Address) };
        var html = await client.GetStringAsync("/");
        var match = Regex.Match(html, "<meta name=\"depgraph-token\" content=\"([^\"]+)\">");
        Assert.True(match.Success);
        client.DefaultRequestHeaders.Add("Origin", server.Address);
        client.DefaultRequestHeaders.Add("X-DepGraph-Token", match.Groups[1].Value);
        return client;
    }
}
