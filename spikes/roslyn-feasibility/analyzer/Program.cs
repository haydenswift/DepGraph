using System.Text.Json;
using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.MSBuild;

// --- Feasibility spike: can Roslyn semantic analysis attribute source-level symbol
// usage back to the NuGet package that provides it, with a confidence signal that
// distinguishes "we resolved a real symbol" from "this merely looks related"? ---

if (args.Length < 1)
{
    Console.Error.WriteLine("Usage: Analyzer <path-to-.slnx-or-.sln>");
    return 1;
}

var solutionPath = Path.GetFullPath(args[0]);
MSBuildLocator.RegisterDefaults();

var report = await AnalyzeSolutionAsync(solutionPath);
PrintReport(report);
return 0;

static async Task<SolutionReport> AnalyzeSolutionAsync(string solutionPath)
{
    using var workspace = MSBuildWorkspace.Create();
    var workspaceFailures = new List<string>();
    workspace.RegisterWorkspaceFailedHandler(
        e => workspaceFailures.Add(e.Diagnostic.Message));

    var solution = await workspace.OpenSolutionAsync(solutionPath);

    var projectReports = new List<ProjectReport>();
    var projectContexts = new List<ProjectContext>();
    foreach (var project in solution.Projects)
    {
        if (project.FilePath is null) continue;

        var assetsPath = Path.Combine(Path.GetDirectoryName(project.FilePath)!, "obj", "project.assets.json");
        var packageIndex = PackageAssetsIndex.Load(assetsPath);

        var compilation = await project.GetCompilationAsync();
        if (compilation is null) continue;

        var resolvedHits = new List<UsageHit>();
        var projectDir = Path.GetDirectoryName(project.FilePath)!;

        foreach (var tree in compilation.SyntaxTrees)
        {
            var semanticModel = compilation.GetSemanticModel(tree);
            var root = await tree.GetRootAsync();

            // SimpleNameSyntax covers plain identifiers (JsonConvert) and generic names
            // (DeserializeObject<T>); this is deliberately narrow for the spike rather
            // than walking every node kind.
            foreach (var nameNode in root.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                var symbolInfo = semanticModel.GetSymbolInfo(nameNode);
                var symbol = symbolInfo.Symbol ?? symbolInfo.CandidateSymbols.FirstOrDefault();
                if (symbol is null) continue;

                var assemblyName = symbol.ContainingAssembly?.Name;
                if (assemblyName is null) continue;
                if (!packageIndex.AssemblyToPackage.TryGetValue(assemblyName, out var packageId)) continue;

                var lineSpan = nameNode.GetLocation().GetLineSpan();
                resolvedHits.Add(new UsageHit(
                    PackageId: packageId,
                    IsDirect: packageIndex.DirectPackages.Contains(packageId),
                    File: Path.GetRelativePath(projectDir, tree.FilePath),
                    Line: lineSpan.StartLinePosition.Line + 1,
                    Symbol: symbol.ToDisplayString(),
                    Confidence: "high-symbol-resolved"));
            }
        }

        // Heuristic pass: string literals that mention a known package id but were never
        // reached by symbol resolution above. This is the cheap approximation of the
        // "reflection / config-driven usage" blind spot called out in the product doc -
        // low confidence, needs human or deeper (e.g. data-flow) review, but still
        // surfaces the usage rather than silently missing it.
        var resolvedFileLines = resolvedHits.Select(h => (h.File, h.Line)).ToHashSet();
        var stringLiteralHits = new List<UsageHit>();
        foreach (var tree in compilation.SyntaxTrees)
        {
            var root = await tree.GetRootAsync();
            var relFile = Path.GetRelativePath(projectDir, tree.FilePath);
            foreach (var literal in root.DescendantTokens().Where(t => t.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.StringLiteralToken)))
            {
                var text = literal.ValueText;
                foreach (var packageId in packageIndex.AllPackages)
                {
                    if (text.Contains(packageId, StringComparison.OrdinalIgnoreCase))
                    {
                        var line = literal.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                        if (resolvedFileLines.Contains((relFile, line))) continue;
                        stringLiteralHits.Add(new UsageHit(
                            PackageId: packageId,
                            IsDirect: packageIndex.DirectPackages.Contains(packageId),
                            File: relFile,
                            Line: line,
                            Symbol: $"string literal: \"{text}\"",
                            Confidence: "low-string-literal"));
                    }
                }
            }
        }

        projectReports.Add(new ProjectReport(
            project.Name,
            packageIndex.DirectPackages,
            packageIndex.AllPackages,
            resolvedHits.Concat(stringLiteralHits).ToList(),
            project.ProjectReferences.Select(r => r.ProjectId).ToHashSet(),
            workspaceFailures));

        projectContexts.Add(new ProjectContext(
            project,
            compilation,
            packageIndex,
            projectReports[^1]));
    }

    PropagateProjectReferenceUsage(projectContexts);

    return new SolutionReport(projectReports);
}

static void PropagateProjectReferenceUsage(List<ProjectContext> contexts)
{
    foreach (var caller in contexts)
    {
        foreach (var tree in caller.Compilation.SyntaxTrees)
        {
            var semanticModel = caller.Compilation.GetSemanticModel(tree);
            var root = tree.GetRoot();
            var callerDir = Path.GetDirectoryName(caller.Project.FilePath)!;

            foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                var symbol = semanticModel.GetSymbolInfo(invocation).Symbol;
                var method = symbol as IMethodSymbol;
                if (method?.ContainingAssembly is null) continue;

                var target = contexts
                    .FirstOrDefault(c =>
                        caller.Project.ProjectReferences.Any(r => r.ProjectId == c.Project.Id) &&
                        c.Project.AssemblyName == method.ContainingAssembly.Name);

                if (target is null) continue;

                foreach (var packageId in FindPackagesUsedByMethod(target, method, contexts, new HashSet<string>(StringComparer.Ordinal), 3))
                {
                    var lineSpan = invocation.GetLocation().GetLineSpan();
                    caller.Report.Hits.Add(new UsageHit(
                        PackageId: packageId,
                        IsDirect: false,
                        File: Path.GetRelativePath(callerDir, tree.FilePath),
                        Line: lineSpan.StartLinePosition.Line + 1,
                        Symbol: $"{method.ToDisplayString()} -> package usage in {target.Project.Name}",
                        Confidence: "medium-resolved-project-call-chain"));
                }
            }
        }
    }
}

static HashSet<string> FindPackagesUsedByMethod(
    ProjectContext target,
    IMethodSymbol method,
    List<ProjectContext> contexts,
    HashSet<string> visited,
    int remainingDepth)
{
    var packageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var methodKey = $"{target.Project.Id}:{method.ContainingType?.ToDisplayString()}.{method.MetadataName}";
    if (remainingDepth <= 0 || !visited.Add(methodKey))
        return packageIds;

    foreach (var reference in method.DeclaringSyntaxReferences)
    {
        var node = reference.GetSyntax();
        foreach (var nameNode in node.DescendantNodesAndSelf().OfType<SimpleNameSyntax>())
        {
            var semanticModel = target.Compilation.GetSemanticModel(node.SyntaxTree);
            var symbolInfo = semanticModel.GetSymbolInfo(nameNode);
            var symbol = symbolInfo.Symbol ?? symbolInfo.CandidateSymbols.FirstOrDefault();
            var assemblyName = symbol?.ContainingAssembly?.Name;
            if (assemblyName is null) continue;

            if (target.PackageIndex.AssemblyToPackage.TryGetValue(assemblyName, out var packageId))
                packageIds.Add(packageId);
        }

        foreach (var invocation in node.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            var semanticModel = target.Compilation.GetSemanticModel(node.SyntaxTree);
            var nestedMethod = semanticModel.GetSymbolInfo(invocation).Symbol as IMethodSymbol;
            if (nestedMethod?.ContainingAssembly is null) continue;

            var nestedTarget = contexts.FirstOrDefault(c =>
                target.Project.ProjectReferences.Any(r => r.ProjectId == c.Project.Id) &&
                c.Project.AssemblyName == nestedMethod.ContainingAssembly.Name);

            if (nestedTarget is null) continue;

            foreach (var nestedPackageId in FindPackagesUsedByMethod(
                nestedTarget,
                nestedMethod,
                contexts,
                visited,
                remainingDepth - 1))
            {
                packageIds.Add(nestedPackageId);
            }
        }
    }

    return packageIds;
}

static void PrintReport(SolutionReport report)
{
    foreach (var project in report.Projects)
    {
        Console.WriteLine($"=== Project: {project.Name} ===");
        Console.WriteLine($"  Direct packages:    {string.Join(", ", project.DirectPackages.OrderBy(p => p))}");
        Console.WriteLine($"  Transitive packages (compile-visible): {string.Join(", ", project.AllPackages.Except(project.DirectPackages).OrderBy(p => p))}");
        Console.WriteLine($"  Project reference count: {project.ProjectReferences.Count}");

        var byPackage = project.Hits.GroupBy(h => h.PackageId).OrderBy(g => g.Key);
        foreach (var group in byPackage)
        {
            var isDirect = group.First().IsDirect;
            Console.WriteLine($"  -- {group.Key} [{(isDirect ? "direct" : "transitive")}] : {group.Count()} usage site(s)");
            foreach (var hit in group.OrderBy(h => h.File).ThenBy(h => h.Line))
            {
                Console.WriteLine($"       [{hit.Confidence}] {hit.File}:{hit.Line}  {hit.Symbol}");
            }
        }
        Console.WriteLine();
    }

    var allFailures = report.Projects.SelectMany(p => p.WorkspaceFailures).Distinct();
    foreach (var failure in allFailures)
    {
        Console.WriteLine($"[workspace-warning] {failure}");
    }
}

sealed record UsageHit(string PackageId, bool IsDirect, string File, int Line, string Symbol, string Confidence);

sealed record ProjectReport(
    string Name,
    HashSet<string> DirectPackages,
    HashSet<string> AllPackages,
    List<UsageHit> Hits,
    HashSet<ProjectId> ProjectReferences,
    List<string> WorkspaceFailures);

sealed record SolutionReport(List<ProjectReport> Projects);

sealed record ProjectContext(
    Project Project,
    Compilation Compilation,
    PackageAssetsIndex PackageIndex,
    ProjectReport Report);

/// <summary>
/// Reads project.assets.json (produced by `dotnet restore`) to build:
///  - the set of directly-referenced package ids (project.frameworks.&lt;tfm&gt;.dependencies)
///  - the full resolved set of packages visible to the compiler for this project
///  - a map from compile-time assembly simple name -> owning package id,
///    derived from each package's "compile" assets in the resolved target graph.
/// This is the deterministic "facts" layer: it never guesses, it only reads what
/// NuGet already resolved.
/// </summary>
sealed class PackageAssetsIndex
{
    public HashSet<string> DirectPackages { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> AllPackages { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> AssemblyToPackage { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static PackageAssetsIndex Load(string assetsJsonPath)
    {
        var index = new PackageAssetsIndex();
        if (!File.Exists(assetsJsonPath)) return index;

        using var doc = JsonDocument.Parse(File.ReadAllBytes(assetsJsonPath));
        var root = doc.RootElement;

        if (root.TryGetProperty("project", out var projectEl) &&
            projectEl.TryGetProperty("frameworks", out var frameworksEl))
        {
            foreach (var fw in frameworksEl.EnumerateObject())
            {
                if (fw.Value.TryGetProperty("dependencies", out var deps))
                {
                    foreach (var dep in deps.EnumerateObject())
                        index.DirectPackages.Add(dep.Name);
                }
            }
        }

        if (root.TryGetProperty("targets", out var targetsEl))
        {
            foreach (var target in targetsEl.EnumerateObject())
            {
                foreach (var lib in target.Value.EnumerateObject())
                {
                    var type = lib.Value.TryGetProperty("type", out var t) ? t.GetString() : null;
                    if (type != "package") continue;

                    // Library key looks like "Newtonsoft.Json/13.0.3".
                    var packageId = lib.Name.Split('/')[0];
                    index.AllPackages.Add(packageId);

                    if (lib.Value.TryGetProperty("compile", out var compile))
                    {
                        foreach (var asset in compile.EnumerateObject())
                        {
                            var assemblyFile = asset.Name; // e.g. lib/net6.0/Newtonsoft.Json.dll
                            if (assemblyFile.EndsWith("_._", StringComparison.Ordinal)) continue;
                            var assemblyName = Path.GetFileNameWithoutExtension(assemblyFile);
                            index.AssemblyToPackage[assemblyName] = packageId;
                        }
                    }
                }
            }
        }

        return index;
    }
}
