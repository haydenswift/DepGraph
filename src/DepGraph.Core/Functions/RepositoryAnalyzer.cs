using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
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

    public Task<AnalysisResult> AnalyzeAsync(
        string rootDirectory,
        string? solutionPath,
        bool incremental) => AnalyzeAsync(rootDirectory, solutionPath, incremental, null);

    public async Task<AnalysisResult> AnalyzeAsync(
        string rootDirectory,
        string? solutionPath,
        bool incremental,
        Action<string>? progress)
    {
        progress?.Invoke("Locating solution...");
        var paths = DepGraphPaths.FromRepository(rootDirectory);
        DepGraphPaths.EnsureDirectories(paths);

        var resolvedSolution = ResolveSolutionPath(paths, solutionPath);
        progress?.Invoke($"Restoring solution: {Path.GetRelativePath(paths.RootDirectory, resolvedSolution)}");
        var restoreWarnings = await RestoreAsync(resolvedSolution);
        EnsureMsBuildLocator();

        progress?.Invoke("Loading solution and projects...");
        using var workspace = MSBuildWorkspace.Create();
        var workspaceWarnings = new ConcurrentQueue<string>();
        workspace.RegisterWorkspaceFailedHandler(
            args => workspaceWarnings.Enqueue(args.Diagnostic.Message));

        var solution = await workspace.OpenSolutionAsync(resolvedSolution);
        var projectContexts = new List<ProjectContext>();
        var projectOutcomes = new List<ProjectAnalysisOutcome>();
        var totalProjects = solution.ProjectIds.Count;
        progress?.Invoke($"Loaded {totalProjects} project(s).");
        var projectNumber = 0;

        foreach (var project in solution.Projects)
        {
            progress?.Invoke($"Analyzing project {++projectNumber}/{totalProjects}: {project.Name}");
            if (project.FilePath is null)
            {
                workspaceWarnings.Enqueue($"Skipped project '{project.Name}': no project file path was available.");
                projectOutcomes.Add(new(project.Name, null, "skipped", "No project file path was available.", null));
                continue;
            }

            var relativePath = Path.GetRelativePath(paths.RootDirectory, project.FilePath);
            var compilation = await project.GetCompilationAsync();
            if (compilation is null)
            {
                workspaceWarnings.Enqueue($"Skipped project '{project.Name}': compilation was unavailable.");
                projectOutcomes.Add(new(project.Name, relativePath, "skipped", "Compilation was unavailable.", null));
                continue;
            }

            var assetsPath = Path.Combine(Path.GetDirectoryName(project.FilePath)!, "obj", "project.assets.json");
            var assetsPresent = File.Exists(assetsPath);
            if (!assetsPresent)
                workspaceWarnings.Enqueue($"Package assets are missing for project '{project.Name}': {assetsPath}");
            var packageIndex = PackageAssetsIndex.Load(assetsPath, project.Name, relativePath);
            var projectDirectory = Path.GetDirectoryName(project.FilePath)!;
            
            var hits = await FindDirectUsageAsync(
                project,
                projectDirectory,
                compilation,
                packageIndex,
                progress);

            var report = new ProjectReport(
                project.Name,
                packageIndex,
                project.ProjectReferences.Select(reference => reference.ProjectId).ToHashSet(),
                hits);

            projectContexts.Add(new ProjectContext(project, compilation, report));
            projectOutcomes.Add(new(project.Name, relativePath, "analyzed", null, assetsPresent));
        }

        progress?.Invoke("Tracing project-reference usage...");
        PropagateProjectReferenceUsage(projectContexts, progress);
        progress?.Invoke("Building package profiles...");
        var packageProfiles = BuildPackageProfiles(projectContexts);
        var nugetWhy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        progress?.Invoke($"Collecting NuGet dependency paths for {packageProfiles.Count} package(s)...");
        var packageNumber = 0;
        foreach (var package in packageProfiles)
        {
            progress?.Invoke($"NuGet why {++packageNumber}/{packageProfiles.Count}: {package.PackageId}");
            nugetWhy.Add(package.PackageId, await RunNugetWhyAsync(resolvedSolution, package.PackageId));
        }
        var warnings = workspaceWarnings.ToArray();
        progress?.Invoke("Writing package knowledge and analysis report...");
        await WriteKnowledgeAsync(paths, resolvedSolution, projectContexts, packageProfiles, warnings,
            new AnalysisHealth(projectOutcomes, restoreWarnings), nugetWhy);

        return new AnalysisResult(
            projectContexts.Count,
            packageProfiles.Count,
            packageProfiles,
            warnings,
            resolvedSolution,
            restoreWarnings);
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

        var slnFiles = Directory
            .EnumerateFiles(paths.RootDirectory, "*.sln", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(paths.RootDirectory, "*.slnx", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal))
            .ToArray();

        if (slnFiles.Length == 1)
            return slnFiles[0];

        if (slnFiles.Length > 1)
        {
            throw new InvalidOperationException(
                "Multiple .sln or .slnx files were found. Specify one with --solution or run 'depgraph init --solution <path>'.");
        }

        throw new InvalidOperationException(
            "No .sln or .slnx file was found. Specify one with --solution or run 'depgraph init --solution <path>'.");
    }

    private static async Task<IReadOnlyList<string>> RestoreAsync(string solutionPath)
    {
        var (exitCode, output, error) = await RunDotnetAsync(
            Path.GetDirectoryName(solutionPath)!, "restore", solutionPath);
        if (exitCode != 0)
            throw new InvalidOperationException($"dotnet restore failed:{Environment.NewLine}{output}{error}");

        return (output + Environment.NewLine + error)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => Regex.IsMatch(line, @"(?:^|:\s*)warning(?:\s+[^:\s]+)?\s*:",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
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

    internal static async Task<string> RunNugetWhyAsync(string solutionPath, string packageId)
    {
        var (exitCode, output, error) = await RunDotnetAsync(
            Path.GetDirectoryName(solutionPath)!, "nuget", "why", solutionPath, packageId);
        if (exitCode != 0)
            throw new InvalidOperationException(
                $"dotnet nuget why failed for '{packageId}' (exit code {exitCode}):{Environment.NewLine}{output}{error}");
        if (string.IsNullOrWhiteSpace(output))
            throw new InvalidOperationException(
                $"dotnet nuget why returned no output for '{packageId}'.{Environment.NewLine}{error}");

        return string.IsNullOrWhiteSpace(error)
            ? output
            : $"{output.TrimEnd('\r', '\n')}{Environment.NewLine}{Environment.NewLine}Standard error:{Environment.NewLine}{error}";
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunDotnetAsync(
        string workingDirectory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Could not start dotnet {string.Join(" ", arguments)}.");
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await outputTask, await errorTask);
    }

    private static async Task<List<UsageHit>> FindDirectUsageAsync(
        Project project, string projectDirectory, Compilation compilation,
        PackageAssetsIndex packageIndex, Action<string>? progress)
    {
        var hits = new List<UsageHit>();
        var filesScanned = 0;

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
            filesScanned++;
            if (filesScanned % 25 == 0)
                progress?.Invoke($"  Analyzed {filesScanned} source file(s) in {project.Name}.");
        }

        return hits
            .DistinctBy(hit => $"{hit.PackageId}|{hit.ProjectName}|{hit.File}|{hit.Line}|{hit.Symbol}")
            .ToList();
    }

    private static void PropagateProjectReferenceUsage(List<ProjectContext> contexts, Action<string>? progress)
    {
        var projectNumber = 0;
        foreach (var caller in contexts)
        {
            progress?.Invoke($"Tracing project references {++projectNumber}/{contexts.Count}: {caller.Project.Name}");
            var filesScanned = 0;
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
                filesScanned++;
                if (filesScanned % 25 == 0)
                    progress?.Invoke($"  Traced {filesScanned} source file(s) in {caller.Project.Name}.");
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
        IReadOnlyList<string> workspaceWarnings,
        AnalysisHealth analysisHealth,
        IReadOnlyDictionary<string, string> nugetWhy)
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
            var whyOutput = FormatNugetWhyOutput(nugetWhy[package.PackageId]);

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

## NuGet why analysis

Output of `dotnet nuget why` for this solution at analysis time. Dependency paths alone do not establish upgrade compatibility.

{whyOutput}

## Confidence

Observations come from restored NuGet assets and Roslyn semantic analysis. Reflection and dynamic usage require additional review.
""";

            await File.WriteAllTextAsync(
                Path.Combine(packageDirectory, "SKILL.md"),
                skill);
        }

        var analysis = new AnalysisDocument
        {
            SchemaVersion = AnalysisDocument.CurrentSchemaVersion,
            Solution = Path.GetRelativePath(paths.RootDirectory, solutionPath),
            AnalyzedAt = DateTimeOffset.UtcNow,
            ProjectCount = contexts.Count,
            PackageCount = packages.Count,
            Projects = contexts.Select(context => context.Project.Name)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray(),
            ProjectReferences = contexts
                .SelectMany(context => context.Project.ProjectReferences
                    .Select(reference =>
                    {
                        var target = contexts.FirstOrDefault(candidate =>
                            candidate.Project.Id == reference.ProjectId);
                        return target is null
                            ? null
                            : new ProjectReference(context.Project.Name, target.Project.Name);
                    }))
                .OfType<ProjectReference>()
                .Distinct()
                .OrderBy(reference => reference.SourceProject, StringComparer.OrdinalIgnoreCase)
                .ThenBy(reference => reference.TargetProject, StringComparer.OrdinalIgnoreCase).ToArray(),
            Packages = packages,
            WorkspaceWarnings = workspaceWarnings,
            AnalysisHealth = analysisHealth,
            DependencyGraphs = contexts.SelectMany(context => context.Report.PackageIndex.DependencyGraphs).ToArray()
        };

        analysis.Validate();
        await File.WriteAllTextAsync(
            Path.Combine(paths.ReportsDirectory, "analysis.json"),
            JsonSerializer.Serialize(analysis, JsonOptions));
    }

    internal static string FormatNugetWhyOutput(string output)
    {
        var plainText = Regex.Replace(output, @"\x1B\[[0-?]*[ -/]*[@-~]", "");
        var lines = plainText.ReplaceLineEndings("\n")
            .Split('\n')
            .Select(line => line.TrimEnd(' ', '\t'));
        var normalized = string.Join("\n", lines).TrimEnd('\n');
        var longestRun = Regex.Matches(normalized, "`+")
            .Select(match => match.Length)
            .DefaultIfEmpty()
            .Max();
        var fence = new string('`', Math.Max(3, longestRun + 1));
        return $"{fence}text\n{normalized}\n{fence}";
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
