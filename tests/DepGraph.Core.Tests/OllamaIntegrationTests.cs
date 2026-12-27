using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DepGraph.Api;
using Microsoft.Data.Sqlite;

namespace DepGraph.Core.Tests;

public sealed class OllamaIntegrationTests
{
    private static readonly Uri DefaultEndpoint = new("http://127.0.0.1:11434/v1/chat/completions");
    private static readonly AnalysisDocument Analysis = new()
    {
        Packages = [new PackageProfile("Example.Package", "1.0", ["App"], [], [])]
    };

    [Fact]
    public async Task Connections_RejectInvalidSettingsAndUnknownIds()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-invalid-connection-");
        try
        {
            Directory.CreateDirectory(Path.Combine(repository.FullName, ".depgraph"));
            await using var server = await DashboardServer.StartAsync(repository.FullName, null, null, DefaultEndpoint, 0);
            using var client = await AuthorizedClientAsync(server);
            using var unsupported = await client.PostAsJsonAsync("/api/integrations",
                new { type = "unknown", model = "example", endpoint = "http://127.0.0.1:11434" });
            Assert.Equal(HttpStatusCode.BadRequest, unsupported.StatusCode);
            using var remote = await client.PostAsJsonAsync("/api/integrations",
                new { type = "ollama", model = "example", endpoint = "http://example.com" });
            Assert.Equal(HttpStatusCode.BadRequest, remote.StatusCode);
            using var missing = await client.PutAsJsonAsync("/api/integrations/missing",
                new { type = "ollama", model = "example", endpoint = "http://127.0.0.1:11434" });
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            Assert.False(File.Exists(Path.Combine(repository.FullName, ".depgraph", "integrations.db")));
        }
        finally { repository.Delete(recursive: true); }
    }

    [Fact]
    public async Task ConcurrentDashboards_RejectStaleWritesWithoutLosingConnections()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-concurrent-");
        try
        {
            Directory.CreateDirectory(Path.Combine(repository.FullName, ".depgraph"));
            await using var firstServer = await DashboardServer.StartAsync(repository.FullName, null, null, DefaultEndpoint, 0);
            await using var secondServer = await DashboardServer.StartAsync(repository.FullName, null, null, DefaultEndpoint, 0);
            using var first = await AuthorizedClientAsync(firstServer);
            using var second = await AuthorizedClientAsync(secondServer);
            using var created = await first.PostAsJsonAsync("/api/integrations",
                new { type = "ollama", name = "", model = "first", endpoint = "http://127.0.0.1:11434" });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var conflict = await second.PostAsJsonAsync("/api/integrations",
                new { type = "ollama", name = "", model = "second", endpoint = "http://127.0.0.1:11434" });
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            using var refreshed = JsonDocument.Parse(await second.GetStringAsync("/api/integrations"));
            Assert.Equal("first", refreshed.RootElement.GetProperty("connections")[0].GetProperty("model").GetString());
            using var retry = await second.PostAsJsonAsync("/api/integrations",
                new { type = "ollama", name = "", model = "second", endpoint = "http://127.0.0.1:11434" });
            Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        }
        finally { repository.Delete(recursive: true); }
    }

    [Fact]
    public async Task Connections_SwitchPersistAndOverrideCommandLine()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-connections-");
        try
        {
            Directory.CreateDirectory(Path.Combine(repository.FullName, ".depgraph"));
            string firstId;
            string secondId;
            await using (var server = await DashboardServer.StartAsync(repository.FullName, Analysis, "cli-model", DefaultEndpoint, 0))
            using (var client = await AuthorizedClientAsync(server))
            {
                using var first = await client.PostAsJsonAsync("/api/integrations",
                    new { type = "ollama", name = (string?)null, model = "first", endpoint = "http://127.0.0.1:11434" });
                Assert.Equal(HttpStatusCode.Created, first.StatusCode);
                using var firstJson = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
                firstId = firstJson.RootElement.GetProperty("id").GetString()!;
                Assert.EndsWith(firstId, first.Headers.Location!.ToString());

                using var second = await client.PostAsJsonAsync("/api/integrations",
                    new { type = "ollama", name = "Work model", model = "second", endpoint = "http://127.0.0.1:11434" });
                Assert.Equal(HttpStatusCode.Created, second.StatusCode);
                using var secondJson = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
                secondId = secondJson.RootElement.GetProperty("id").GetString()!;
                using var state = JsonDocument.Parse(await client.GetStringAsync("/api/integrations"));
                Assert.Equal(2, state.RootElement.GetProperty("connections").GetArrayLength());
                Assert.Equal(secondId, state.RootElement.GetProperty("activeId").GetString());
                Assert.Equal("second", state.RootElement.GetProperty("active").GetProperty("model").GetString());
                Assert.False(state.RootElement.GetProperty("commandLineOverride").GetBoolean());

                using var preview = await client.PostAsJsonAsync("/api/upgrade-context",
                    new { packageId = "Example.Package", targetVersion = "2.0" });
                using var previewJson = JsonDocument.Parse(await preview.Content.ReadAsStringAsync());
                var previewId = previewJson.RootElement.GetProperty("previewId").GetString();
                using var activated = await client.PutAsync($"/api/integrations/{firstId}/activation", null);
                Assert.Equal(HttpStatusCode.OK, activated.StatusCode);
                using var stale = await client.PostAsJsonAsync("/api/upgrade-plan", new { previewId });
                Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);

                using var updated = await client.PutAsJsonAsync($"/api/integrations/{firstId}",
                    new { type = "ollama", name = "Custom", model = "updated", endpoint = "http://127.0.0.1:11434" });
                Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            }

            await using (var server = await DashboardServer.StartAsync(repository.FullName, Analysis, "another-cli", DefaultEndpoint, 0))
            using (var client = await AuthorizedClientAsync(server))
            {
                using var overridden = JsonDocument.Parse(await client.GetStringAsync("/api/integrations"));
                Assert.True(overridden.RootElement.GetProperty("commandLineOverride").GetBoolean());
                Assert.Equal("another-cli", overridden.RootElement.GetProperty("active").GetProperty("model").GetString());
                using var selected = await client.PutAsync($"/api/integrations/{secondId}/activation", null);
                using var selectedJson = JsonDocument.Parse(await selected.Content.ReadAsStringAsync());
                Assert.False(selectedJson.RootElement.GetProperty("commandLineOverride").GetBoolean());
                Assert.Equal("second", selectedJson.RootElement.GetProperty("active").GetProperty("model").GetString());
            }

            await using (var server = await DashboardServer.StartAsync(repository.FullName, Analysis, null, DefaultEndpoint, 0))
            using (var client = await AuthorizedClientAsync(server))
            {
                using var loaded = JsonDocument.Parse(await client.GetStringAsync("/api/integrations"));
                Assert.Equal(secondId, loaded.RootElement.GetProperty("activeId").GetString());
                Assert.Equal(2, loaded.RootElement.GetProperty("connections").GetArrayLength());
                Assert.Contains(loaded.RootElement.GetProperty("connections").EnumerateArray(),
                    item => item.GetProperty("name").GetString() == "Custom" &&
                        item.GetProperty("model").GetString() == "updated");
                using var disabled = await client.DeleteAsync("/api/integrations/active");
                Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
                using var missing = await client.PutAsync("/api/integrations/missing/activation", null);
                Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            }
        }
        finally { repository.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LegacyDatabase_MigratesWithoutLosingSettings(bool enabled)
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-legacy-");
        try
        {
            var directory = Directory.CreateDirectory(Path.Combine(repository.FullName, ".depgraph"));
            await using (var connection = new SqliteConnection($"Data Source={Path.Combine(directory.FullName, "integrations.db")}"))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE ollama (id INTEGER PRIMARY KEY, enabled INTEGER NOT NULL, model TEXT NOT NULL, endpoint TEXT NOT NULL);
                    INSERT INTO ollama VALUES (1, $enabled, 'legacy', 'http://127.0.0.1:11434');
                    PRAGMA user_version = 1;
                    """;
                command.Parameters.AddWithValue("$enabled", enabled ? 1 : 0);
                await command.ExecuteNonQueryAsync();
            }
            await using (var server = await DashboardServer.StartAsync(repository.FullName, null, null, DefaultEndpoint, 0))
            using (var client = await AuthorizedClientAsync(server))
            {
                using var before = JsonDocument.Parse(await client.GetStringAsync("/api/integrations"));
                Assert.Equal(enabled, before.RootElement.GetProperty("activeId").ValueKind == JsonValueKind.String);
                Assert.Equal("legacy", before.RootElement.GetProperty("connections")[0].GetProperty("model").GetString());
                using var created = await client.PostAsJsonAsync("/api/integrations",
                    new { type = "ollama", name = "", model = "new", endpoint = "http://127.0.0.1:11434" });
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            }
            await using (var server = await DashboardServer.StartAsync(repository.FullName, null, null, DefaultEndpoint, 0))
            using (var client = await AuthorizedClientAsync(server))
            using (var loaded = JsonDocument.Parse(await client.GetStringAsync("/api/integrations")))
            {
                Assert.Equal(2, loaded.RootElement.GetProperty("connections").GetArrayLength());
                Assert.Equal("legacy", loaded.RootElement.GetProperty("connections")[0].GetProperty("model").GetString());
                Assert.Equal("new", loaded.RootElement.GetProperty("active").GetProperty("model").GetString());
            }
        }
        finally { repository.Delete(recursive: true); }
    }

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
