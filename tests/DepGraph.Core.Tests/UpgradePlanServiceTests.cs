using System.Net;
using System.Text;
using System.Text.Json;
using DepGraph.AI;
using DepGraph.AI.Upgrade;

namespace DepGraph.Core.Tests;

public sealed class UpgradePlanServiceTests
{
    [Fact]
    public async Task CreatePlan_SendsExactlyReviewedRequestAndChecksEvidence()
    {
        var handler = new ModelHandler("""
            {"summary":"Review the upgrade","findings":[{"text":"Inspect usage","evidenceIds":["E1"]}],
             "steps":[{"text":"Run tests","evidenceIds":[]}],"unknowns":["Target API changes are unknown"]}
            """);
        using var client = new HttpClient(handler);
        var service = CreateService(client);
        var preview = service.CreateContext(new("child", "2.0.0"));

        Assert.Equal(0, handler.RequestCount);
        Assert.Contains("Child", preview.RequestJson);
        Assert.Contains("2.0.0", preview.RequestJson);
        Assert.Contains(preview.Evidence, item => item.Id == "E1" && item.Kind == "resolved-dependency-graph");
        using (var request = JsonDocument.Parse(preview.RequestJson))
        {
            var messages = request.RootElement.GetProperty("messages");
            Assert.Equal(preview.Instructions, messages[0].GetProperty("content").GetString());
            Assert.Equal(preview.ContextJson, messages[1].GetProperty("content").GetString());
            Assert.Equal(preview.Model, request.RootElement.GetProperty("model").GetString());
        }
        var plan = await service.CreatePlanAsync(new(preview.PreviewId), CancellationToken.None);

        Assert.Equal(preview.RequestJson, handler.RequestBody);
        Assert.Equal(preview.Endpoint, handler.RequestUri);
        Assert.Equal("E1", Assert.Single(Assert.Single(plan.Findings).EvidenceIds));
        Assert.Single(plan.Unknowns);
    }

    [Fact]
    public void CreateContext_IncludesOnlySelectedPackageAdvisoriesAndAuditStatus()
    {
        var handler = new ModelHandler("{}");
        using var client = new HttpClient(handler);
        var analysis = new AnalysisDocument
        {
            Packages = [new PackageProfile("Child", "1.0", [], ["App"], [])],
            VulnerabilityAudit = new NuGetVulnerabilityAudit(DateTimeOffset.UnixEpoch, 1,
                [new("Child", "1.0", "App.csproj", "net10.0", "High", new Uri("https://example.test/child")),
                 new("Other", "2.0", "Other.csproj", "net10.0", "Low", new Uri("https://example.test/other"))],
                "A source was unavailable")
        };
        var service = new UpgradePlanService(analysis, new OllamaProvider(
            new Uri("http://127.0.0.1:11434/v1/chat/completions"), "test", client));
        var preview = service.CreateContext(new("child", "2.0"));

        Assert.Equal(0, handler.RequestCount);
        var status = Assert.Single(preview.Evidence, item => item.Kind == "vulnerability-audit-status");
        Assert.Equal("A source was unavailable", status.Content.GetProperty("error").GetString());
        var finding = Assert.Single(preview.Evidence, item => item.Kind == "vulnerability-advisory");
        Assert.Equal("Child", finding.Content.GetProperty("packageId").GetString());
        Assert.Contains("https://example.test/child", preview.ContextJson);
        Assert.DoesNotContain("https://example.test/other", preview.ContextJson);
        Assert.Contains("fixed versions", preview.Instructions);
    }

    [Fact]
    public async Task CreatePlan_RejectsStalePreviewAndUnknownEvidence()
    {
        var handler = new ModelHandler("""
            {"summary":"Review","findings":[{"text":"Claim","evidenceIds":["invented"]}],
             "steps":[],"unknowns":["Unknown"]}
            """);
        using var client = new HttpClient(handler);
        var service = CreateService(client);
        var old = service.CreateContext(new("Child", "2.0"));
        var current = service.CreateContext(new("Child", "3.0"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.CreatePlanAsync(new(old.PreviewId), CancellationToken.None));
        Assert.Equal(0, handler.RequestCount);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.CreatePlanAsync(new(current.PreviewId), CancellationToken.None));
    }

    [Fact]
    public async Task CreatePlan_RejectsMissingUnknowns()
    {
        var handler = new ModelHandler("""{"summary":"Safe","findings":[],"steps":[],"unknowns":[]}""");
        using var client = new HttpClient(handler);
        var service = CreateService(client);
        var preview = service.CreateContext(new("Child", "2.0"));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.CreatePlanAsync(new(preview.PreviewId), CancellationToken.None));
    }

    [Fact]
    public async Task CreatePlan_RejectsMalformedModelResponse()
    {
        var handler = new ModelHandler("not JSON");
        using var client = new HttpClient(handler);
        var service = CreateService(client);
        var preview = service.CreateContext(new("Child", "2.0"));
        await Assert.ThrowsAsync<JsonException>(() =>
            service.CreatePlanAsync(new(preview.PreviewId), CancellationToken.None));
    }

    [Fact]
    public void CreateContext_ReportsTruncatedEvidence()
    {
        var hits = Enumerable.Range(1, 210)
            .Select(line => new UsageHit("Child", "App", "Program.cs", line, "Child.Method", "high", true))
            .ToArray();
        var analysis = new AnalysisDocument
        {
            Packages = [new PackageProfile("Child", "1.0", ["App"], [], hits)]
        };
        using var client = new HttpClient(new ModelHandler("{}"));
        var service = new UpgradePlanService(analysis, new OllamaProvider(
            new Uri("http://127.0.0.1:11434/v1/chat/completions"), "test", client));
        var preview = service.CreateContext(new("Child", "2"));
        using var context = JsonDocument.Parse(preview.ContextJson);
        Assert.Equal(200, preview.Evidence.Count);
        Assert.True(context.RootElement.GetProperty("omittedEvidenceItems").GetInt32() > 0);
        Assert.False(context.RootElement.GetProperty("dependencyGraphsAvailable").GetBoolean());
    }

    [Fact]
    public async Task CreatePlan_UsesProviderPreparedRequestOnlyAfterApproval()
    {
        var provider = new FakeProvider();
        var analysis = new AnalysisDocument
        {
            Packages = [new PackageProfile("Child", "1.0", [], ["App"], [])]
        };
        var service = new UpgradePlanService(analysis, provider);
        var preview = service.CreateContext(new("Child", "2.0"));

        Assert.Equal(0, provider.Calls);
        Assert.Equal(provider.Request.Endpoint, preview.Endpoint);
        Assert.Equal(provider.Request.Model, preview.Model);
        Assert.Equal(provider.Request.Body, preview.RequestJson);
        await service.CreatePlanAsync(new(preview.PreviewId), CancellationToken.None);
        Assert.Equal(1, provider.Calls);
        Assert.Same(provider.Request, provider.SentRequest);
    }

    [Theory]
    [InlineData("https://example.com/v1/chat/completions")]
    [InlineData("http://192.168.1.1:11434/v1/chat/completions")]
    [InlineData("http://127.0.0.1:11434/v1/chat/completions?key=secret")]
    public void OllamaProvider_RejectsNonLocalOrSensitiveEndpoints(string endpoint)
    {
        using var client = new HttpClient(new ModelHandler("{}"));
        Assert.Throws<ArgumentException>(() => new OllamaProvider(new Uri(endpoint), "test", client));
    }

    [Fact]
    public async Task OllamaProvider_RejectsChangedDestinationWithoutSending()
    {
        var handler = new ModelHandler("{}");
        using var client = new HttpClient(handler);
        var provider = new OllamaProvider(new Uri("http://127.0.0.1:11434/v1/chat/completions"), "test", client);
        var request = provider.PrepareRequest("instructions", "context");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            provider.GenerateAsync(request with { Endpoint = "http://127.0.0.1:1234/" }, CancellationToken.None));
        Assert.Equal(0, handler.RequestCount);
    }

    private static UpgradePlanService CreateService(HttpClient client)
    {
        var analysis = new AnalysisDocument
        {
            Solution = "Example.sln",
            Packages =
            [
                new PackageProfile("Child", "1.0", [], ["App"],
                    [new UsageHit("Child", "App", "Program.cs", 5, "Child.Method", "high", false)])
            ],
            DependencyGraphs =
            [
                new DependencyGraph("App", "App.csproj", "net10.0",
                    [new("Parent/1", "Parent", "1", "package"), new("Child/1", "Child", "1", "package")],
                    ["Parent/1"], [new("Parent/1", "Child/1")], [])
            ]
        };
        return new UpgradePlanService(analysis, new OllamaProvider(
            new Uri("http://127.0.0.1:11434/v1/chat/completions"), "test-model", client));
    }

    private sealed class FakeProvider : IAiProvider
    {
        public AiRequest Request { get; } = new("test-endpoint", "test-model", """{"request":"reviewed"}""");
        public AiRequest? SentRequest { get; private set; }
        public int Calls { get; private set; }

        public AiRequest PrepareRequest(string instructions, string context) => Request;

        public Task<string> GenerateAsync(AiRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            SentRequest = request;
            return Task.FromResult("""{"summary":"Review","findings":[],"steps":[],"unknowns":["Unknown"]}""");
        }
    }

    private sealed class ModelHandler(string plan) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }
        public string? RequestBody { get; private set; }
        public string? RequestUri { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            RequestUri = request.RequestUri?.ToString();
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            var envelope = JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = plan } } } });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(envelope, Encoding.UTF8, "application/json")
            };
        }
    }
}
