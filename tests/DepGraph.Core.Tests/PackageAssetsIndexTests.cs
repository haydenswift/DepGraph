namespace DepGraph.Core.Tests;

public sealed class PackageAssetsIndexTests
{
    [Fact]
    public void Load_CapturesResolvedVersionsFrameworksAndProjectRoots()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-assets");
        try
        {
            var assetsDirectory = Path.Combine(repository.FullName, "App", "obj");
            Directory.CreateDirectory(assetsDirectory);
            var assetsPath = Path.Combine(assetsDirectory, "project.assets.json");
            File.WriteAllText(assetsPath,
                """
                {
                  "targets": {
                    "net8.0": {
                      "Parent/1.0": {"type":"package","dependencies":{"Child":"[1.0]"}},
                      "Other/1.0": {"type":"package","dependencies":{"Child":"[1.0,)"}},
                      "Child/1.5": {"type":"package"},
                      "Lib/1.0": {"type":"project","dependencies":{"Child":"1.0"}},
                      "Indirect/1.0": {"type":"project","dependencies":{"Child":"1.0"}}
                    },
                    "net10.0/linux-x64": {
                      "Parent/2.0": {"type":"package","dependencies":{"Child":"[2.0,)","Missing":"1.0"}},
                      "Child/2.1": {"type":"package"}
                    }
                  },
                  "libraries": {
                    "Lib/1.0": {"type":"project","path":"../Lib/Lib.csproj"},
                    "Indirect/1.0": {"type":"project","path":"../Indirect/Indirect.csproj"}
                  },
                  "project": {
                    "frameworks": {
                      "net8.0": {"dependencies":{"Parent":{"target":"Package","version":"[1.0, )","versionCentrallyManaged":true},"Other":{"target":"Package","version":"[1.0, )"}}},
                      "net10.0": {"dependencies":{"Parent":{"target":"Package"}}}
                    },
                    "restore": {"frameworks": {
                      "net8.0": {"projectReferences":{"../Lib/Lib.csproj":{"projectPath":"../Lib/Lib.csproj"}}},
                      "net10.0": {"projectReferences":{}}
                    }}
                  }
                }
                """);

            var index = PackageAssetsIndex.Load(assetsPath, "App", "App/App.csproj");
            var net8 = Assert.Single(index.DependencyGraphs, graph => graph.Target == "net8.0");
            Assert.Contains("Parent/1.0", net8.Roots);
            Assert.Contains("Other/1.0", net8.Roots);
            Assert.Contains("Lib/1.0", net8.Roots);
            Assert.Equal(Path.Combine(repository.FullName, "Lib", "Lib.csproj"), index.ProjectPaths["Lib/1.0"]);
            Assert.DoesNotContain("Indirect/1.0", net8.Roots);
            Assert.Contains(net8.Edges, edge => edge.Source == "Parent/1.0" && edge.Target == "Child/1.5" &&
                                               edge.Constraint == "[1.0]");
            Assert.Equal("[1.0, )", net8.DirectConstraints["Parent/1.0"].Version);
            Assert.Equal("central", net8.DirectConstraints["Parent/1.0"].Management);
            Assert.Contains(net8.Edges, edge => edge.Source == "Lib/1.0" && edge.Target == "Child/1.5");
            Assert.Contains(net8.Edges, edge => edge.Source == "Other/1.0" && edge.Target == "Child/1.5");
            Assert.Equal("unknown", net8.DirectConstraints["Other/1.0"].Management);
            Assert.Empty(net8.Warnings);

            var net10 = Assert.Single(index.DependencyGraphs, graph => graph.Target == "net10.0/linux-x64");
            Assert.Contains(net10.Edges, edge => edge.Source == "Parent/2.0" && edge.Target == "Child/2.1");
            Assert.Contains(net10.Warnings, warning => warning.Contains("Missing"));
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    [Fact]
    public void Load_ReportsMissingAssets()
    {
        var index = PackageAssetsIndex.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "project.assets.json"),
            "App", "App.csproj");
        var graph = Assert.Single(index.DependencyGraphs);
        Assert.Empty(graph.Nodes);
        Assert.Contains("not found", Assert.Single(graph.Warnings));
    }
}
