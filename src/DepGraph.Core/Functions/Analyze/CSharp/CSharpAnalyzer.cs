using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.MSBuild;

namespace DepGraph.Core;

public sealed class CSharpAnalyzer : ISourceAnalyzer
{
    private const string SourceProducer = "csharp";
    private const string PackageProducer = "nuget-assets";
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly ISolutionLocator _solutionLocator;

    public CSharpAnalyzer() : this(new CSharpSolutionLocator())
    {
    }

    public CSharpAnalyzer(ISolutionLocator solutionLocator)
    {
        _solutionLocator = solutionLocator;
    }

    public async Task<AnalysisEvidence> AnalyzeAsync(
        string rootDirectory, string? entryPoint, Action<string>? progress)
    {
        var paths = DepGraphPaths.FromRepository(rootDirectory);
        progress?.Invoke("Locating solution...");
        var solutionPath = _solutionLocator.ResolveSolutionPath(paths, entryPoint);
        var scope = RelativePath(paths.RootDirectory, solutionPath)
            ?? throw new InvalidOperationException("The selected solution must be inside the repository.");

        progress?.Invoke($"Restoring solution: {scope}");
        var restoreWarnings = await DotnetCommand.RestoreAsync(solutionPath);
        var diagnostics = restoreWarnings.Select(warning =>
            new EvidenceDiagnostic("warning", warning, null, PackageProducer)).ToList();

        SolutionAnalysis.EnsureMsBuildLocator();
        using var workspace = MSBuildWorkspace.Create();
        var workspaceWarnings = new ConcurrentQueue<string>();
        workspace.RegisterWorkspaceFailedHandler(args => workspaceWarnings.Enqueue(args.Diagnostic.Message));
        progress?.Invoke("Loading solution and projects...");
        var solution = await workspace.OpenSolutionAsync(solutionPath);

        var contexts = new List<AnalyzedProject>();
        var projectsPartial = false;
        var packagesPartial = false;
        foreach (var project in solution.Projects)
        {
            if (project.Language != LanguageNames.CSharp || project.FilePath is null)
            {
                diagnostics.Add(new("warning", $"Skipped project '{project.Name}': it is not a C# project or has no project path.", null, SourceProducer));
                projectsPartial = true;
                continue;
            }

            var projectPath = RelativePath(paths.RootDirectory, project.FilePath);
            if (projectPath is null)
            {
                diagnostics.Add(new("warning", $"Skipped project '{project.Name}': its path is outside the repository.", null, SourceProducer));
                projectsPartial = true;
                continue;
            }

            progress?.Invoke($"Analyzing project: {projectPath}");
            var compilation = await project.GetCompilationAsync();
            if (compilation is null)
            {
                diagnostics.Add(new("warning", $"Skipped project '{projectPath}': compilation was unavailable.", null, SourceProducer));
                projectsPartial = true;
                continue;
            }

            var errorCount = compilation.GetDiagnostics().Count(item => item.Severity == DiagnosticSeverity.Error);
            if (errorCount > 0)
            {
                diagnostics.Add(new("warning", $"Project '{projectPath}' has {errorCount} compilation error(s); usage evidence may be incomplete.", projectPath, SourceProducer));
                projectsPartial = true;
            }

            var assetsPath = Path.Combine(Path.GetDirectoryName(project.FilePath)!, "obj", "project.assets.json");
            var index = PackageAssetsIndex.Load(assetsPath, project.Name, projectPath);
            if (!File.Exists(assetsPath))
            {
                diagnostics.Add(new("warning", $"Package assets are unavailable for '{projectPath}'.", projectPath, PackageProducer));
                packagesPartial = true;
            }
            foreach (var warning in index.DependencyGraphs.SelectMany(graph => graph.Warnings))
            {
                diagnostics.Add(new("warning", warning, projectPath, PackageProducer));
                packagesPartial = true;
            }

            contexts.Add(new(project, projectPath, compilation, index, LoadAssemblyPaths(assetsPath)));
        }

        foreach (var warning in workspaceWarnings)
        {
            diagnostics.Add(new("warning", warning, null, SourceProducer));
        }
            
        projectsPartial |= !workspaceWarnings.IsEmpty;
        packagesPartial |= projectsPartial;
        if (contexts.Count == 0)
        {
            throw new InvalidOperationException("No C# projects could be analyzed. Check the solution and workspace diagnostics.");
        }
            

        var byProjectId = contexts.ToDictionary(context => context.Project.Id);
        var references = new List<EvidenceProjectReference>();
        var snapshotReferences = new List<ResolutionSnapshotProjectReference>();
        var referencesPartial = projectsPartial;
        foreach (var context in contexts)
        {
            foreach (var reference in context.Project.ProjectReferences)
            {
                if (byProjectId.TryGetValue(reference.ProjectId, out var target))
                {
                    references.Add(new(context.Path, target.Path, SourceProducer));
                    snapshotReferences.Add(new(context.Path, target.Path, target.Project.Name, "analyzed"));
                }
                else
                {
                    var referencedProject = solution.GetProject(reference.ProjectId);
                    var relative = RelativePath(paths.RootDirectory, referencedProject?.FilePath);
                    var status = referencedProject?.FilePath is null ? "unknown"
                        : relative is null ? "outside-repository" : "not-analyzed";
                    snapshotReferences.Add(new(context.Path, relative, referencedProject?.Name, status));
                    diagnostics.Add(new("warning", $"A project reference from '{context.Path}' could not be analyzed.", context.Path, SourceProducer));
                    referencesPartial = true;
                }
            }
        }
        

        var packages = new Dictionary<string, PackageEvidenceBuilder>(StringComparer.OrdinalIgnoreCase);
        foreach (var context in contexts)
        {
            foreach (var graph in context.Assets.DependencyGraphs.Where(graph => graph.Target != "Unavailable"))
            {
                var reachable = ReachableNodes(graph);
                var roots = graph.Roots.ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var node in graph.Nodes.Where(node => node.Type == "package"))
                {
                    if (!packages.TryGetValue(node.Name, out var package))
                        packages.Add(node.Name, package = new PackageEvidenceBuilder(node.Name));
                    var relationship = roots.Contains(node.Key) ? "direct"
                        : reachable.Contains(node.Key) ? "transitive" : "unknown";
                    package.Resolutions.Add(new(context.Path, graph.Target, node.Version, relationship, PackageProducer));
                }
            }

            foreach (var (packageName, usage) in await FindUsageAsync(paths.RootDirectory, context, diagnostics))
            {
                if (!packages.TryGetValue(packageName, out var package))
                {
                    packages.Add(packageName, package = new PackageEvidenceBuilder(packageName));
                    diagnostics.Add(new("warning", $"Package '{packageName}' had source usage but no recorded resolution.", context.Path, PackageProducer));
                    packagesPartial = true;
                }
                package.Usage.Add(usage);
            }
        }

        diagnostics.Add(new("warning",
            "Source usage covers resolved symbols in the loaded compilation only; other targets, dynamic usage and project-call chains are not analyzed.",
            null, SourceProducer));
        var packageEvidence = packages.Values.OrderBy(package => package.Name, StringComparer.OrdinalIgnoreCase)
            .Select(package => new EvidencePackage(
                $"nuget:{package.Name.ToLowerInvariant()}", "nuget", package.Name,
                new(packagesPartial || package.Resolutions.Any(item => item.Relationship == "unknown") ? "partial" : "complete",
                    package.Resolutions.Distinct().ToArray()),
                new("partial", package.Usage.Distinct().ToArray())))
            .ToArray();

        var projectsByPath = contexts.GroupBy(context => Path.GetFullPath(context.Project.FilePath!), PathComparer)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single().Path, PathComparer);
        var graphs = new List<EvidenceDependencyGraph>();
        var graphsPartial = packagesPartial || referencesPartial;
        foreach (var context in contexts)
        foreach (var graph in context.Assets.DependencyGraphs)
        {
            if (graph.Target == "Unavailable")
            {
                graphsPartial = true;
                continue;
            }

            var nodes = new List<EvidenceNode>();
            foreach (var node in graph.Nodes)
            {
                if (node.Type == "package")
                    nodes.Add(new EvidencePackageNode(node.Key, $"nuget:{node.Name.ToLowerInvariant()}", node.Version));
                else if (context.Assets.ProjectPaths.TryGetValue(node.Key, out var path) &&
                         projectsByPath.TryGetValue(path, out var projectId))
                    nodes.Add(new EvidenceProjectNode(node.Key, projectId));
                else
                {
                    graphsPartial = true;
                    diagnostics.Add(new("warning",
                        $"Dependency graph project '{node.Name}' in target '{graph.Target}' could not be matched to an analyzed project.",
                        context.Path, PackageProducer));
                }
            }
            var included = nodes.Select(node => node.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            graphs.Add(new EvidenceDependencyGraph(context.Path, graph.Target, PackageProducer, nodes,
                graph.Roots.Where(included.Contains).ToArray(),
                graph.Edges.Where(edge => included.Contains(edge.Source) && included.Contains(edge.Target))
                    .Select(edge => new EvidenceEdge(edge.Source, edge.Target)).ToArray()));
        }

        var analyzedAt = DateTimeOffset.UtcNow;
        var coverage = graphs.Count == 0 ? "unavailable" : graphsPartial ? "partial" : "complete";
        var snapshotGraphs = new List<ResolutionSnapshotGraph>();
        foreach (var context in contexts)
        foreach (var graph in context.Assets.DependencyGraphs.Where(graph => graph.Target != "Unavailable"))
        {
            var target = graph.Target.Split('/', 2);
            var snapshotNodes = new List<ResolutionSnapshotNode>();
            var graphPartial = graph.Warnings.Count > 0 ||
                               snapshotReferences.Any(reference => reference.SourceProject == context.Path &&
                                                                   reference.Analysis != "analyzed");
            foreach (var node in graph.Nodes.OrderBy(node => node.Key, StringComparer.OrdinalIgnoreCase))
            {
                string? projectPath = null;
                string? projectAnalysis = null;
                if (node.Type == "project")
                {
                    if (context.Assets.ProjectPaths.TryGetValue(node.Key, out var path))
                    {
                        projectPath = RelativePath(paths.RootDirectory, path);
                        projectAnalysis = projectPath is null ? "outside-repository"
                            : projectsByPath.ContainsKey(path) ? "analyzed" : "not-analyzed";
                    }
                    else
                        projectAnalysis = "unknown";
                    graphPartial |= projectAnalysis != "analyzed";
                }
                graph.DirectConstraints.TryGetValue(node.Key, out var constraint);
                snapshotNodes.Add(new(node.Key, node.Type, node.Name, node.Version, projectPath,
                    projectAnalysis, constraint?.Version, constraint?.Management));
            }
            snapshotGraphs.Add(new(context.Path, target[0], target.Length > 1 ? target[1] : null,
                graphPartial ? "partial" : "complete", snapshotNodes,
                graph.Roots.OrderBy(root => root, StringComparer.OrdinalIgnoreCase).ToArray(),
                graph.Edges.OrderBy(edge => edge.Source, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(edge => edge.Target, StringComparer.OrdinalIgnoreCase)
                    .Select(edge => new ResolutionSnapshotEdge(edge.Source, edge.Target, edge.Constraint)).ToArray(),
                graph.Warnings.OrderBy(warning => warning, StringComparer.Ordinal).ToArray()));
        }

        return new AnalysisEvidence(
            1,
            new(analyzedAt, scope,
            [
                new(SourceProducer, "DepGraph C# analyzer", typeof(CSharpAnalyzer).Assembly.GetName().Version?.ToString()),
                new(PackageProducer, "NuGet project assets", null)
            ]),
            new(projectsPartial ? "partial" : "complete",
                contexts.Select(context => new EvidenceProject(context.Path, context.Project.Name, context.Path, "csharp", SourceProducer)).ToArray()),
            new(referencesPartial ? "partial" : "complete", references.Distinct().ToArray()),
            new(packagesPartial ? "partial" : "complete", packageEvidence),
            new(coverage, graphs),
            diagnostics)
        {
            ResolutionSnapshot = new(1, analyzedAt, scope, coverage, "success", 0, restoreWarnings,
                diagnostics, snapshotReferences.OrderBy(reference => reference.SourceProject, StringComparer.Ordinal)
                    .ThenBy(reference => reference.TargetProject, StringComparer.Ordinal)
                    .ThenBy(reference => reference.TargetName, StringComparer.Ordinal).ToArray(),
                snapshotGraphs.OrderBy(graph => graph.Project, StringComparer.Ordinal)
                    .ThenBy(graph => graph.TargetFramework, StringComparer.Ordinal)
                    .ThenBy(graph => graph.RuntimeIdentifier, StringComparer.Ordinal).ToArray())
        };
    }

    private static HashSet<string> ReachableNodes(DependencyGraph graph)
    {
        var reachable = new HashSet<string>(graph.Roots, StringComparer.OrdinalIgnoreCase);
        var edges = graph.Edges.ToLookup(edge => edge.Source, StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>(graph.Roots);
        while (queue.TryDequeue(out var source))
            foreach (var edge in edges[source])
                if (reachable.Add(edge.Target))
                    queue.Enqueue(edge.Target);
        return reachable;
    }

    private static Dictionary<string, string> LoadAssemblyPaths(string assetsPath)
    {
        var paths = new Dictionary<string, string>(PathComparer);
        var ambiguous = new HashSet<string>(PathComparer);
        if (!File.Exists(assetsPath))
            return paths;

        using var document = JsonDocument.Parse(File.ReadAllBytes(assetsPath));
        var root = document.RootElement;
        if (!root.TryGetProperty("packageFolders", out var folders) ||
            !root.TryGetProperty("libraries", out var libraries) ||
            !root.TryGetProperty("targets", out var targets))
            return paths;

        foreach (var target in targets.EnumerateObject())
        foreach (var library in target.Value.EnumerateObject())
        {
            if (!library.Value.TryGetProperty("type", out var type) || type.GetString() != "package" ||
                !library.Value.TryGetProperty("compile", out var compile) ||
                !libraries.TryGetProperty(library.Name, out var metadata) ||
                !metadata.TryGetProperty("path", out var libraryPath) || libraryPath.GetString() is not string packagePath)
                continue;
            var packageId = library.Name.Split('/', 2)[0];
            foreach (var asset in compile.EnumerateObject())
            foreach (var folder in folders.EnumerateObject())
            {
                if (asset.Name.EndsWith("_._", StringComparison.Ordinal))
                    continue;
                var path = Path.GetFullPath(Path.Combine(folder.Name,
                    packagePath.Replace('/', Path.DirectorySeparatorChar),
                    asset.Name.Replace('/', Path.DirectorySeparatorChar)));
                if (ambiguous.Contains(path))
                    continue;
                if (paths.TryGetValue(path, out var existing) &&
                    !existing.Equals(packageId, StringComparison.OrdinalIgnoreCase))
                {
                    paths.Remove(path);
                    ambiguous.Add(path);
                }
                else
                    paths[path] = packageId;
            }
        }
        return paths;
    }

    private static async Task<List<(string Package, EvidenceUsage Usage)>> FindUsageAsync(
        string root, AnalyzedProject context, List<EvidenceDiagnostic> diagnostics)
    {
        var hits = new List<(string, EvidenceUsage)>();
        foreach (var tree in context.Compilation.SyntaxTrees)
        {
            var file = RelativePath(root, tree.FilePath);
            if (file is null)
            {
                diagnostics.Add(new("warning", $"Skipped a source file outside the repository in '{context.Path}'.", context.Path, SourceProducer));
                continue;
            }

            var semanticModel = context.Compilation.GetSemanticModel(tree);
            var syntax = await tree.GetRootAsync();
            foreach (var node in syntax.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                var symbol = semanticModel.GetSymbolInfo(node).Symbol;
                if (symbol?.ContainingAssembly is null ||
                    context.Compilation.GetMetadataReference(symbol.ContainingAssembly) is not PortableExecutableReference reference ||
                    reference.FilePath is null ||
                    !context.AssemblyPaths.TryGetValue(Path.GetFullPath(reference.FilePath), out var package))
                    continue;

                hits.Add((package, new EvidenceUsage(
                    context.Path, null, file, node.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                    symbol.ToDisplayString(), "resolved-symbol", "observed", "high", SourceProducer)));
            }
        }
        return hits;
    }

    private static string? RelativePath(string root, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        var relative = Path.GetRelativePath(root, Path.GetFullPath(path));
        if (Path.IsPathRooted(relative) || relative == ".." ||
            relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            return null;
        return relative.Replace('\\', '/');
    }

    private sealed record AnalyzedProject(
        Project Project, string Path, Compilation Compilation, PackageAssetsIndex Assets,
        Dictionary<string, string> AssemblyPaths);

    private sealed class PackageEvidenceBuilder(string name)
    {
        public string Name { get; } = name;
        public List<EvidenceResolution> Resolutions { get; } = [];
        public List<EvidenceUsage> Usage { get; } = [];
    }
}
