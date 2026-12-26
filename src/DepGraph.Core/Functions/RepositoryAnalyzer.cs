using System.Diagnostics;
using System.Text.Json;
using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.MSBuild;

namespace DepGraph.Core;

public sealed class RepositoryAnalyzer
{
    private static readonly object LocatorLock = new();
    private static bool _locatorRegistered;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public async Task<AnalysisResult> AnalyzeAsync(
        string rootDirectory,
        string? solutionPath,
        bool incremental)
    {
        var paths = DepGraphPaths.FromRepository(rootDirectory);
        DepGraphPaths.EnsureDirectories(paths);

        var resolvedSolution = ResolveSolutionPath(paths, solutionPath);
        await RestoreAsync(resolvedSolution);
        EnsureMsBuildLocator();

        using var workspace = MSBuildWorkspace.Create();
        var workspaceWarnings = new List<string>();
        workspace.RegisterWorkspaceFailedHandler(
            args => workspaceWarnings.Add(args.Diagnostic.Message));

        var solution = await workspace.OpenSolutionAsync(resolvedSolution);
        var projectContexts = new List<ProjectContext>();

        foreach (var project in solution.Projects)
        {
            if (project.FilePath is null)
            {
                continue;
            }

            var compilation = await project.GetCompilationAsync();
            if (compilation is null)
            {
                continue;
            }

            var assetsPath = Path.Combine(Path.GetDirectoryName(project.FilePath)!, "obj", "project.assets.json");
            var packageIndex = PackageAssetsIndex.Load(assetsPath);
            var projectDirectory = Path.GetDirectoryName(project.FilePath)!;
            
            var hits = await FindDirectUsageAsync(
                project,
                projectDirectory,
                compilation,
                packageIndex);

            var report = new ProjectReport(
                project.Name,
                packageIndex,
                project.ProjectReferences.Select(reference => reference.ProjectId).ToHashSet(),
                hits);

            projectContexts.Add(new ProjectContext(project, compilation, report));
        }

        PropagateProjectReferenceUsage(projectContexts);
        var packageProfiles = BuildPackageProfiles(projectContexts);
        await WriteKnowledgeAsync(paths, resolvedSolution, projectContexts, packageProfiles, workspaceWarnings);

        return new AnalysisResult(
            projectContexts.Count,
            packageProfiles.Count,
            packageProfiles,
            workspaceWarnings,
            resolvedSolution);
    }

    public static string ResolveSolutionPath(DepGraphPaths paths, string? solutionPath)
    {
        if (!string.IsNullOrWhiteSpace(solutionPath))
        {
            var explicitPath = Path.GetFullPath(solutionPath, paths.RootDirectory);
            if (!File.Exists(explicitPath))
                throw new FileNotFoundException("Solution file not found.", explicitPath);
            return explicitPath;
        }

        var configPath = Path.Combine(paths.StateDirectory, "config.json");
        if (File.Exists(configPath))
        {
            using var config = JsonDocument.Parse(File.ReadAllBytes(configPath));
            if (config.RootElement.TryGetProperty("solution", out var solutionElement))
            {
                var configured = solutionElement.GetString();
                if (!string.IsNullOrWhiteSpace(configured))
                {
                    var configuredPath = Path.GetFullPath(configured, paths.RootDirectory);
                    if (!File.Exists(configuredPath))
                        throw new FileNotFoundException("Configured solution file not found.", configuredPath);
                    return configuredPath;
                }
            }
        }

        var solutionFiles = Directory
            .EnumerateFiles(paths.RootDirectory, "*.sln*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                MatchCasing = MatchCasing.CaseInsensitive,
                IgnoreInaccessible = false,
                AttributesToSkip = 0
            })
            .Where(path => Path.GetExtension(path).Equals(".sln", StringComparison.OrdinalIgnoreCase) ||
                           Path.GetExtension(path).Equals(".slnx", StringComparison.OrdinalIgnoreCase))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal))
            .ToArray();

        if (solutionFiles.Length == 1)
            return solutionFiles[0];

        if (solutionFiles.Length > 1)
        {
            throw new InvalidOperationException(
                "Multiple .sln or .slnx files were found. Specify one with --solution or run 'depgraph init --solution <path>'.");
        }

        throw new InvalidOperationException(
            "No .sln or .slnx file was found. Specify one with --solution or run 'depgraph init --solution <path>'.");
    }

    private static async Task RestoreAsync(string solutionPath)
    {
        var process = Process.Start(new ProcessStartInfo
        {
            FileName = "dotnet",
            ArgumentList = { "restore", solutionPath },
            WorkingDirectory = Path.GetDirectoryName(solutionPath)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        });

        if (process is null)
            throw new InvalidOperationException("Could not start dotnet restore.");

        await process.WaitForExitAsync();
        var error = await process.StandardError.ReadToEndAsync();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"dotnet restore failed: {error}");
    }

    private static void EnsureMsBuildLocator()
    {
        lock (LocatorLock)
        {
            if (_locatorRegistered)
                return;

            MSBuildLocator.RegisterDefaults();
            _locatorRegistered = true;
        }
    }

    private static async Task<List<UsageHit>> FindDirectUsageAsync(
        Project project,
        string projectDirectory,
        Compilation compilation,
        PackageAssetsIndex packageIndex)
    {
        var hits = new List<UsageHit>();

        foreach (var tree in compilation.SyntaxTrees)
        {
            var semanticModel = compilation.GetSemanticModel(tree);
            var root = await tree.GetRootAsync();

            foreach (var nameNode in root.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                var symbolInfo = semanticModel.GetSymbolInfo(nameNode);
                var symbol = symbolInfo.Symbol ?? symbolInfo.CandidateSymbols.FirstOrDefault();
                var assemblyName = symbol?.ContainingAssembly?.Name;
                if (assemblyName is null)
                    continue;

                if (!packageIndex.AssemblyToPackage.TryGetValue(assemblyName, out var packageId))
                    continue;

                var line = nameNode.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                hits.Add(new UsageHit(
                    packageId,
                    project.Name,
                    Path.GetRelativePath(projectDirectory, tree.FilePath),
                    line,
                    symbol!.ToDisplayString(),
                    "high-symbol-resolved",
                    packageIndex.DirectPackages.Contains(packageId)));
            }

            foreach (var literal in root.DescendantTokens()
                         .Where(token => token.IsKind(SyntaxKind.StringLiteralToken)))
            {
                foreach (var package in packageIndex.Packages.Keys)
                {
                    if (!literal.ValueText.Contains(package, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var line = literal.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    hits.Add(new UsageHit(
                        package,
                        project.Name,
                        Path.GetRelativePath(projectDirectory, tree.FilePath),
                        line,
                        $"string literal: \"{literal.ValueText}\"",
                        "low-string-literal",
                        packageIndex.DirectPackages.Contains(package)));
                }
            }
        }

        return hits
            .DistinctBy(hit => $"{hit.PackageId}|{hit.ProjectName}|{hit.File}|{hit.Line}|{hit.Symbol}")
            .ToList();
    }

    private static void PropagateProjectReferenceUsage(List<ProjectContext> contexts)
    {
        foreach (var caller in contexts)
        {
            foreach (var tree in caller.Compilation.SyntaxTrees)
            {
                var semanticModel = caller.Compilation.GetSemanticModel(tree);
                var root = tree.GetRoot();
                var callerDirectory = Path.GetDirectoryName(caller.Project.FilePath)!;

                foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    var method = semanticModel.GetSymbolInfo(invocation).Symbol as IMethodSymbol;
                    if (method?.ContainingAssembly is null)
                        continue;

                    var target = contexts.FirstOrDefault(context =>
                        caller.Project.ProjectReferences.Any(reference =>
                            reference.ProjectId == context.Project.Id) &&
                        context.Project.AssemblyName == method.ContainingAssembly.Name);

                    if (target is null)
                        continue;

                    foreach (var packageId in FindPackagesUsedByMethod(target, method))
                    {
                        var line = invocation.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                        caller.Report.Hits.Add(new UsageHit(
                            packageId,
                            caller.Project.Name,
                            Path.GetRelativePath(callerDirectory, tree.FilePath),
                            line,
                            $"{method.ToDisplayString()} -> package usage in {target.Project.Name}",
                            "medium-resolved-project-call-chain",
                            false));
                    }
                }
            }

            caller.Report.Hits = caller.Report.Hits
                .DistinctBy(hit => $"{hit.PackageId}|{hit.ProjectName}|{hit.File}|{hit.Line}|{hit.Symbol}")
                .ToList();
        }
    }

    private static HashSet<string> FindPackagesUsedByMethod(ProjectContext target, IMethodSymbol method)
    {
        var packageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var reference in method.DeclaringSyntaxReferences)
        {
            var node = reference.GetSyntax();
            foreach (var nameNode in node.DescendantNodesAndSelf().OfType<SimpleNameSyntax>())
            {
                var semanticModel = target.Compilation.GetSemanticModel(node.SyntaxTree);
                var symbolInfo = semanticModel.GetSymbolInfo(nameNode);
                var symbol = symbolInfo.Symbol ?? symbolInfo.CandidateSymbols.FirstOrDefault();
                var assemblyName = symbol?.ContainingAssembly?.Name;
                if (assemblyName is null)
                    continue;

                if (target.Report.PackageIndex.AssemblyToPackage.TryGetValue(assemblyName, out var packageId))
                    packageIds.Add(packageId);
            }
        }

        return packageIds;
    }

    private static IReadOnlyList<PackageProfile> BuildPackageProfiles(List<ProjectContext> contexts)
    {
        var packageIds = contexts
            .SelectMany(context => context.Report.PackageIndex.Packages.Keys)
            .Concat(contexts.SelectMany(context => context.Report.Hits.Select(hit => hit.PackageId)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(packageId => packageId, StringComparer.OrdinalIgnoreCase);

        var profiles = new List<PackageProfile>();
        foreach (var packageId in packageIds)
        {
            var directProjects = contexts
                .Where(context => context.Report.PackageIndex.DirectPackages.Contains(packageId))
                .Select(context => context.Project.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var usageHits = contexts
                .SelectMany(context => context.Report.Hits)
                .Where(hit => hit.PackageId.Equals(packageId, StringComparison.OrdinalIgnoreCase))
                .DistinctBy(hit => $"{hit.ProjectName}|{hit.File}|{hit.Line}|{hit.Symbol}")
                .ToList();

            var transitiveProjects = usageHits
                .Where(hit => !directProjects.Contains(hit.ProjectName, StringComparer.OrdinalIgnoreCase))
                .Select(hit => hit.ProjectName)
                .Concat(contexts
                    .Where(context => context.Report.PackageIndex.Packages.ContainsKey(packageId))
                    .Where(context => !context.Report.PackageIndex.DirectPackages.Contains(packageId))
                    .Select(context => context.Project.Name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var version = contexts
                .Select(context => context.Report.PackageIndex.Packages.TryGetValue(packageId, out var package)
                    ? package.Version
                    : null)
                .FirstOrDefault(value => value is not null) ?? "unknown";

            profiles.Add(new PackageProfile(
                packageId,
                version,
                directProjects,
                transitiveProjects,
                usageHits));
        }

        return profiles;
    }

    private static async Task WriteKnowledgeAsync(
        DepGraphPaths paths,
        string solutionPath,
        List<ProjectContext> contexts,
        IReadOnlyList<PackageProfile> packages,
        IReadOnlyList<string> workspaceWarnings)
    {
        foreach (var package in packages)
        {
            var packageDirectory = Path.Combine(paths.KnowledgeDirectory, package.PackageId);
            Directory.CreateDirectory(packageDirectory);

            await File.WriteAllTextAsync(
                Path.Combine(packageDirectory, "profile.json"),
                JsonSerializer.Serialize(package, JsonOptions));

            var evidence = package.UsageHits
                .Select(hit => $"- `{hit.ProjectName}/{hit.File}:{hit.Line}` — `{hit.Symbol}` ({hit.Confidence})")
                .ToArray();

            var skill = $"""
# {package.PackageId}

Package: `{package.PackageId}`
Resolved version: `{package.ResolvedVersion}`

## Direct projects

{FormatList(package.DirectProjects)}

## Transitive projects

{FormatList(package.TransitiveProjects)}

## Observed usage

{(evidence.Length == 0 ? "No source-level usage was resolved." : string.Join(Environment.NewLine, evidence))}

## Confidence

Observations come from restored NuGet assets and Roslyn semantic analysis. Reflection and dynamic usage require additional review.
""";

            await File.WriteAllTextAsync(
                Path.Combine(packageDirectory, "SKILL.md"),
                skill);
        }

        var analysis = new
        {
            schemaVersion = 1,
            solution = Path.GetRelativePath(paths.RootDirectory, solutionPath),
            analyzedAt = DateTimeOffset.UtcNow,
            projectCount = contexts.Count,
            packageCount = packages.Count,
            projects = contexts.Select(context => context.Project.Name)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase),
            projectReferences = contexts
                .SelectMany(context => context.Project.ProjectReferences
                    .Select(reference =>
                    {
                        var target = contexts.FirstOrDefault(candidate =>
                            candidate.Project.Id == reference.ProjectId);
                        return target is null
                            ? null
                            : new ProjectReference(context.Project.Name, target.Project.Name);
                    }))
                .Where(reference => reference is not null)
                .Distinct()
                .OrderBy(reference => reference!.SourceProject, StringComparer.OrdinalIgnoreCase)
                .ThenBy(reference => reference!.TargetProject, StringComparer.OrdinalIgnoreCase),
            packages,
            workspaceWarnings
        };

        await File.WriteAllTextAsync(
            Path.Combine(paths.ReportsDirectory, "analysis.json"),
            JsonSerializer.Serialize(analysis, JsonOptions));
    }

    private static string FormatList(IReadOnlyList<string> values) =>
        values.Count == 0 ? "- None" : string.Join(Environment.NewLine, values.Select(value => $"- `{value}`"));

    private sealed class ProjectReport(
        string projectName,
        PackageAssetsIndex packageIndex,
        HashSet<ProjectId> projectReferences,
        List<UsageHit> hits)
    {
        public string ProjectName { get; } = projectName;
        public PackageAssetsIndex PackageIndex { get; } = packageIndex;
        public HashSet<ProjectId> ProjectReferences { get; } = projectReferences;
        public List<UsageHit> Hits { get; set; } = hits;
    }

    private sealed record ProjectContext(
        Project Project,
        Compilation Compilation,
        ProjectReport Report);
}
