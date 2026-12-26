using System.Net;
using System.Text;
using System.Text.Json;
using DepGraph.Cli.Upgrade;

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
        using var service = CreateService(handler);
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
        Assert.Equal("E1", Assert.Single(Assert.Single(plan.Findings).EvidenceIds));
        Assert.Single(plan.Unknowns);
    }

    [Fact]
    public async Task CreatePlan_RejectsStalePreviewAndUnknownEvidence()
    {
        var handler = new ModelHandler("""
            {"summary":"Review","findings":[{"text":"Claim","evidenceIds":["invented"]}],
             "steps":[],"unknowns":["Unknown"]}
            """);
        using var service = CreateService(handler);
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
        using var service = CreateService(handler);
        var preview = service.CreateContext(new("Child", "2.0"));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.CreatePlanAsync(new(preview.PreviewId), CancellationToken.None));
    }

    [Fact]
    public async Task CreatePlan_RejectsMalformedModelResponse()
    {
        var handler = new ModelHandler("not JSON");
        using var service = CreateService(handler);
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
        using var service = new UpgradePlanService(analysis, "test",
            new Uri("http://127.0.0.1:11434/v1/chat/completions"), new HttpClient(new ModelHandler("{}")));
        var preview = service.CreateContext(new("Child", "2"));
        using var context = JsonDocument.Parse(preview.ContextJson);
        Assert.Equal(200, preview.Evidence.Count);
        Assert.True(context.RootElement.GetProperty("omittedEvidenceItems").GetInt32() > 0);
        Assert.False(context.RootElement.GetProperty("dependencyGraphsAvailable").GetBoolean());
    }

    private static UpgradePlanService CreateService(ModelHandler handler)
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
        return new UpgradePlanService(analysis, "test-model",
            new Uri("http://127.0.0.1:11434/v1/chat/completions"), new HttpClient(handler));
    }

    private sealed class ModelHandler(string plan) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }
        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            var envelope = JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = plan } } } });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(envelope, Encoding.UTF8, "application/json")
            };
        }
    }
}
