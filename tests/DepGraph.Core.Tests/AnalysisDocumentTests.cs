using System.Text;
using System.Text.Json;

namespace DepGraph.Core.Tests;

public sealed class AnalysisDocumentTests
{
    [Theory]
    [InlineData("""{"schemaVersion":2,"packages":[]}""", "Unsupported analysis report schema version")]
    [InlineData("""{"schemaVersion":null,"packages":[]}""", "schemaVersion must be an integer")]
    [InlineData("""{"schemaVersion":1}""", "packages")]
    [InlineData("""{"schemaVersion":1,"packages":null}""", "packages must be an array")]
    [InlineData("""{"schemaVersion":1,"projectReferences":[{}],"packages":[]}""", "SourceProject")]
    [InlineData("""{"schemaVersion":1,"packages":[{"PackageId":"Example"}]}""", "ResolvedVersion")]
    [InlineData("""{"schemaVersion":1,"projectCount":-1,"packages":[]}""", "counts cannot be negative")]
    [InlineData("""{"schemaVersion":1,"packages":[null]}""", "invalid package profile")]
    [InlineData("""{"schemaVersion":1,"packages":[{"PackageId":"A","ResolvedVersion":"1","DirectProjects":[],"TransitiveProjects":[],"UsageHits":[{"PackageId":"A","ProjectName":"P","File":"F","Line":0,"Symbol":"S","Confidence":"high","IsDirect":true}]}]}""", "invalid usage evidence")]
    [InlineData("""{"schemaVersion":1,"packages":[{"PackageId":"A","ResolvedVersion":"1","DirectProjects":[],"TransitiveProjects":[],"UsageHits":[{"PackageId":"A","ProjectName":"P","File":"F","Line":1,"Symbol":"S","Confidence":"high"}]}]}""", "IsDirect")]
    [InlineData("""{"packages":[],"analysisHealth":{"ProjectOutcomes":[{"Name":"P","Path":"P.csproj","Status":"skipped","Reason":null,"PackageAssetsPresent":null}],"RestoreWarnings":[]}}""", "invalid analysis health")]
    [InlineData("""{"packages":[],"analysisHealth":{"ProjectOutcomes":[{"Name":"P","Path":"P.csproj","Status":"analyzed","Reason":null}],"RestoreWarnings":[]}}""", "PackageAssetsPresent")]
    [InlineData("""{"packages":[],"analysisHealth":{"ProjectOutcomes":[],"RestoreWarnings":[null]}}""", "invalid analysis health")]
    [InlineData("""{"packages":[],"dependencyGraphs":[{"Project":"P","ProjectPath":"P.csproj","Target":"net10.0","Nodes":[],"Roots":["missing"],"Edges":[],"Warnings":[]}]}""", "invalid dependency graph references")]
    [InlineData("""{"packages":[],"vulnerabilityAudit":{"CheckedAt":"2026-01-01T00:00:00Z","SourceCount":-1,"Findings":[],"Error":null}}""", "invalid vulnerability audit")]
    [InlineData("""{"packages":[],"vulnerabilityAudit":{"CheckedAt":"2026-01-01T00:00:00Z","SourceCount":1,"Findings":[{"PackageId":"P","Version":"1","ProjectPath":"P.csproj","Framework":"net10.0","Severity":"High","Advisory":"javascript:alert(1)"}],"Error":null}}""", "invalid vulnerability audit")]
    [InlineData("""{"packages":[],"vulnerabilityAudit":{"CheckedAt":"2026-01-01T00:00:00Z","SourceCount":1,"Findings":[]}}""", "Error")]
    public void Parse_RejectsUnsupportedOrMalformedReports(string json, string expectedMessage)
    {
        var exception = Assert.Throws<JsonException>(() => AnalysisDocument.Parse(Encoding.UTF8.GetBytes(json)));
        Assert.Contains(expectedMessage, exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Parse_PreservesProjectOutcomesAndRestoreWarnings()
    {
        var json = """
            {"packages":[],"analysisHealth":{
              "ProjectOutcomes":[
                {"Name":"App","Path":"src/App.csproj","Status":"analyzed","Reason":null,"PackageAssetsPresent":false},
                {"Name":"Other","Path":null,"Status":"skipped","Reason":"No path","PackageAssetsPresent":null}
              ],
              "RestoreWarnings":["warning NU0000: example"]
            }}
            """;

        var report = AnalysisDocument.Parse(Encoding.UTF8.GetBytes(json));

        Assert.False(report.AnalysisHealth!.ProjectOutcomes[0].PackageAssetsPresent);
        Assert.Equal("No path", report.AnalysisHealth.ProjectOutcomes[1].Reason);
        Assert.Single(report.AnalysisHealth.RestoreWarnings);
    }

    [Fact]
    public void Parse_AcceptsLegacyReportWithoutVersionOrProjectReferences()
    {
        var report = AnalysisDocument.Parse(Encoding.UTF8.GetBytes("""{"solution":"Legacy.sln","packages":[]}"""));

        Assert.Null(report.SchemaVersion);
        Assert.Null(report.ProjectReferences);
        Assert.Empty(report.Packages);
    }

    [Fact]
    public void Validate_RejectsUsageEvidenceForAnotherPackage()
    {
        var report = new AnalysisDocument
        {
            SchemaVersion = 1,
            Packages =
            [
                new PackageProfile("Example", "1.0", [], [],
                    [new UsageHit("Other", "App", "File.cs", 1, "Symbol", "high", true)])
            ]
        };

        Assert.Throws<JsonException>(report.Validate);
    }
}
