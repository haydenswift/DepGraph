namespace DepGraph.Core.Tests;

public sealed class PackageKnowledgeWriterTests
{
    [Fact]
    public async Task WritesBoundedSummaryAndCompleteLinkedEvidence()
    {
        var root = Directory.CreateTempSubdirectory("depgraph-knowledge-");
        try
        {
            var usage = Enumerable.Range(1, 12).Select(index =>
                new UsageHit("Sample", "App", $"File{index:00}.cs", index, $"Symbol{index}",
                    "high-symbol-resolved", true)).Append(
                new UsageHit("Sample", "App", "Config.cs", 15,
                    "string literal: \"Sample secret-value\"", "low-string-literal", true)).ToArray();
            var profile = new PackageProfile("Sample", "old-single-version", ["App"], ["Other"], usage);
            var graphs = new[]
            {
                new DependencyGraph("App", "src/App.csproj", "net8.0",
                    [new("Parent/1", "Parent", "1", "package"), new("Sample/2", "Sample", "2", "package")],
                    ["Parent/1"], [new("Parent/1", "Sample/2"), new("Sample/2", "Parent/1")], []),
                new DependencyGraph("App", "src/App.csproj", "net10.0",
                    [new("Sample/3", "Sample", "3", "package")], ["Sample/3"], [], ["Unresolved dependency"])
            };
            var analysis = new AnalysisDocument
            {
                SchemaVersion = 1,
                Solution = "App.sln",
                AnalyzedAt = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero),
                Packages = [profile],
                DependencyGraphs = graphs,
                WorkspaceWarnings = ["Workspace incomplete"],
                AnalysisHealth = new AnalysisHealth(
                    [new("Skipped", null, "skipped", "Compilation unavailable", null),
                     new("App", "src/App.csproj", "analyzed", null, false)],
                    ["Restore warning"])
            };
            analysis.Validate();
            var paths = DepGraphPaths.FromRepository(root.FullName);
            var why = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Sample"] = "App:\n  Parent -> \u001b[31mSample\u001b[0m\n"
            };
            await PackageKnowledgeWriter.WriteAsync(paths, analysis, why);
            var directory = Path.Combine(paths.KnowledgeDirectory, "Sample");
            var skill = await File.ReadAllTextAsync(Path.Combine(directory, "SKILL.md"));
            var details = await File.ReadAllTextAsync(Path.Combine(directory, "references", "usage.md"));
            var dependencyPaths = await File.ReadAllTextAsync(Path.Combine(directory, "references", "dependency-paths.md"));

            Assert.Contains("App.sln", skill);
            Assert.Contains("2026-01-02", skill);
            Assert.Contains("`src/App.csproj` | `net8.0` | `2`", skill);
            Assert.Contains("`src/App.csproj` | `net10.0` | `3`", skill);
            Assert.DoesNotContain("old-single-version", skill);
            Assert.Contains("`Parent` `1` (package) -> `Sample` `2` (package)", skill);
            Assert.Contains("Showing 10 of 13 evidence item(s)", skill);
            Assert.Contains("3 additional evidence item(s)", skill);
            Assert.Contains("Symbol12", details);
            Assert.Contains("low-string-literal", details);
            Assert.Contains("value omitted", details);
            Assert.DoesNotContain("secret-value", skill);
            Assert.DoesNotContain("secret-value", details);
            Assert.Contains("Workspace incomplete", skill);
            Assert.Contains("Skipped project", skill);
            Assert.Contains("Package assets missing", skill);
            Assert.Contains("not checked", skill, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("`dotnet nuget why`", dependencyPaths);
            Assert.Contains("Parent -> Sample", dependencyPaths);
            Assert.DoesNotContain("\u001b[", dependencyPaths);

            var reordered = new AnalysisDocument
            {
                SchemaVersion = analysis.SchemaVersion,
                Solution = analysis.Solution,
                AnalyzedAt = analysis.AnalyzedAt,
                Packages = [profile with { UsageHits = usage.Reverse().ToArray() }],
                DependencyGraphs = graphs.Reverse().ToArray(),
                WorkspaceWarnings = analysis.WorkspaceWarnings,
                AnalysisHealth = analysis.AnalysisHealth
            };
            await PackageKnowledgeWriter.WriteAsync(paths, reordered, why);
            Assert.Equal(skill, await File.ReadAllTextAsync(Path.Combine(directory, "SKILL.md")));
            Assert.Equal(details, await File.ReadAllTextAsync(Path.Combine(directory, "references", "usage.md")));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void LongPathsAndOmittedGraphsAreBounded()
    {
        var profile = new PackageProfile("Sample", "1", [], [], []);
        var longNodes = Enumerable.Range(0, 12)
            .Select(index => new DependencyNode($"P{index}/1", $"P{index}", "1", "package"))
            .Append(new DependencyNode("Sample/1", "Sample", "1", "package")).ToArray();
        var longGraph = new DependencyGraph("App", "App.csproj", "net00", longNodes,
            [longNodes[0].Key], longNodes.Zip(longNodes.Skip(1),
                (source, target) => new DependencyEdge(source.Key, target.Key)).ToArray(), []);
        var graphs = Enumerable.Range(1, 11).Select(index =>
            new DependencyGraph("App", "App.csproj", $"net{index:00}",
                [new("Sample/1", "Sample", "1", "package")], ["Sample/1"], [], []))
            .Prepend(longGraph)
            .Append(new DependencyGraph("App", "App.csproj", "net12",
                [new("Sample/1", "Sample", "1", "package")], [], [], []))
            .ToArray();
        var analysis = new AnalysisDocument
        {
            Packages = [profile], DependencyGraphs = graphs,
            WorkspaceWarnings = Enumerable.Range(1, 7).Select(index => $"Warning {index}").ToArray()
        };
        analysis.Validate();

        var skill = PackageKnowledgeWriter.RenderSkill(analysis, profile, []);
        Assert.Contains("1 intermediate nodes omitted", skill);
        Assert.Contains("`P0` `1`", skill);
        Assert.Contains("`Sample` `1`", skill);
        Assert.Contains("7 additional project/target paths omitted", skill);
        Assert.Contains("3 additional version entries omitted", skill);
        Assert.Contains("3 additional warnings omitted", skill);
        Assert.Contains("No root path was found in 1 matching project/target graph", skill);
        Assert.Contains("No source usage evidence was recorded", skill);
    }

    [Fact]
    public async Task MissingGraphsAndLiteralEvidenceAreClearlyMarked()
    {
        var root = Directory.CreateTempSubdirectory("depgraph-knowledge-missing-");
        try
        {
            var profile = new PackageProfile("Sample", "1", [], [],
                [new UsageHit("Sample", "App", "File.cs", 3, "string literal: \"Sample secret\"",
                    "low-string-literal", false)]);
            var analysis = new AnalysisDocument { Packages = [profile] };
            var paths = DepGraphPaths.FromRepository(root.FullName);
            await PackageKnowledgeWriter.WriteAsync(paths, analysis, new Dictionary<string, string> { ["Sample"] = "No path" });
            var skill = await File.ReadAllTextAsync(Path.Combine(paths.KnowledgeDirectory, "Sample", "SKILL.md"));
            Assert.Contains("Dependency graphs were not recorded", skill);
            Assert.Contains("Project outcomes and restore warnings were not recorded", skill);
            Assert.Contains("Workspace warnings were not recorded", skill);
            Assert.Contains("value omitted", skill);
            Assert.DoesNotContain("Sample secret", skill);
            Assert.Contains("transitive or indirect", skill);
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("usage.md")]
    [InlineData("dependency-paths.md")]
    [InlineData("vulnerabilities.md")]
    public async Task RefusesToOverwriteUnmarkedReferenceFiles(string referenceName)
    {
        var root = Directory.CreateTempSubdirectory("depgraph-knowledge-owned-");
        try
        {
            var paths = DepGraphPaths.FromRepository(root.FullName);
            var directory = Path.Combine(paths.KnowledgeDirectory, "Sample");
            Directory.CreateDirectory(Path.Combine(directory, "references"));
            var skill = Path.Combine(directory, "SKILL.md");
            var reference = Path.Combine(directory, "references", referenceName);
            await File.WriteAllTextAsync(skill, "Previous skill");
            await File.WriteAllTextAsync(reference, "User notes");
            var analysis = new AnalysisDocument { Packages = [new PackageProfile("Sample", "1", [], [], [])] };
            var error = await Assert.ThrowsAsync<IOException>(() =>
                PackageKnowledgeWriter.WriteAsync(paths, analysis, new Dictionary<string, string> { ["Sample"] = "path" }));
            Assert.Contains("Refusing to overwrite", error.Message);
            Assert.Equal("User notes", await File.ReadAllTextAsync(reference));
            Assert.Equal("Previous skill", await File.ReadAllTextAsync(skill));
        }
        finally { root.Delete(recursive: true); }
    }
}
