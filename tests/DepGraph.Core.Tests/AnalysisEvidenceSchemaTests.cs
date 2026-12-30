using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;

namespace DepGraph.Core.Tests;

public sealed class AnalysisEvidenceSchemaTests
{
    private static readonly string FixtureDirectory = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Evidence");
    private static readonly string SchemaText = File.ReadAllText(Path.Combine(FixtureDirectory, "analysis-evidence.schema.json"));
    internal static readonly JsonSchema Schema = JsonSchema.FromText(SchemaText);
    private static readonly EvaluationOptions Options = new() { RequireFormatValidation = true };

    [Fact]
    public void Schema_IsValidDraft202012()
    {
        using var document = JsonDocument.Parse(SchemaText);
        Assert.True(MetaSchemas.Draft202012.Evaluate(document.RootElement).IsValid);
    }

    [Theory]
    [InlineData("csharp.json")]
    [InlineData("python.json")]
    public void Schema_AcceptsExamplesFromDifferentEcosystems(string fixture)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureDirectory, fixture)));
        Assert.True(Schema.Evaluate(document.RootElement, Options).IsValid);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("missing-projects")]
    [InlineData("invalid-time")]
    [InlineData("absolute-path")]
    [InlineData("windows-path")]
    [InlineData("parent-path")]
    [InlineData("invalid-line")]
    [InlineData("inference-as-observation")]
    [InlineData("string-literal")]
    [InlineData("invalid-project-reference")]
    [InlineData("missing-version")]
    [InlineData("unavailable-with-items")]
    [InlineData("invalid-node")]
    [InlineData("extra-property")]
    public void Schema_RejectsInvalidEvidence(string mutation)
    {
        var evidence = JsonNode.Parse(File.ReadAllText(Path.Combine(FixtureDirectory, "csharp.json")))!.AsObject();
        switch (mutation)
        {
            case "version":
                evidence["schemaVersion"] = 2;
                break;
            case "missing-projects":
                evidence.Remove("projects");
                break;
            case "invalid-time":
                evidence["analysis"]!["analyzedAt"] = "yesterday";
                break;
            case "absolute-path":
                evidence["projects"]!["items"]![0]!["path"] = "/outside/project.csproj";
                break;
            case "windows-path":
                evidence["projects"]!["items"]![0]!["path"] = "C:\\outside\\project.csproj";
                break;
            case "parent-path":
                evidence["packages"]!["items"]![0]!["usage"]!["items"]![0]!["file"] = "../secret.cs";
                break;
            case "invalid-line":
                evidence["packages"]!["items"]![0]!["usage"]!["items"]![0]!["line"] = 0;
                break;
            case "inference-as-observation":
                evidence["packages"]!["items"]![0]!["usage"]!["items"]![0]!["kind"] = "candidate-symbol";
                break;
            case "string-literal":
                evidence["packages"]!["items"]![0]!["usage"]!["items"]![0]!["kind"] = "string-match";
                evidence["packages"]!["items"]![0]!["usage"]!["items"]![0]!["interpretation"] = "inferred";
                break;
            case "invalid-project-reference":
                evidence["projectReferences"]!["items"]!.AsArray().Add(new JsonObject
                {
                    ["sourceProjectId"] = "src/App/App.csproj",
                    ["producerId"] = "roslyn"
                });
                break;
            case "missing-version":
                evidence["packages"]!["items"]![0]!["resolutions"]!["items"]![0]!.AsObject().Remove("version");
                break;
            case "unavailable-with-items":
                evidence["packages"]!["status"] = "unavailable";
                break;
            case "invalid-node":
                evidence["dependencyGraphs"]!["items"]![0]!["nodes"]![0]!["kind"] = "package";
                break;
            case "extra-property":
                evidence["packages"]!["items"]![0]!["unexpected"] = "value";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mutation));
        }

        using var document = JsonDocument.Parse(evidence.ToJsonString());
        Assert.False(Schema.Evaluate(document.RootElement, Options).IsValid);
    }
}
