using System.Text.Json;

namespace DepGraph.Core;

internal sealed class PackageAssetsIndex
{
    public HashSet<string> DirectPackages { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, (string Id, string Version)> Packages { get; } =
        new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> AssemblyToPackage { get; } =
        new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> ProjectPaths { get; } =
        new(StringComparer.OrdinalIgnoreCase);
    public List<DependencyGraph> DependencyGraphs { get; } = [];

    public static PackageAssetsIndex Load(string assetsPath, string projectName, string projectPath)
    {
        var index = new PackageAssetsIndex();
        if (!File.Exists(assetsPath))
        {
            index.DependencyGraphs.Add(new(projectName, projectPath, "Unavailable", [], [], [],
                ["Package assets file was not found."]));
            return index;
        }

        using var document = JsonDocument.Parse(File.ReadAllBytes(assetsPath));
        var root = document.RootElement;
        if (root.TryGetProperty("libraries", out var libraries))
        {
            var projectDirectory = Path.GetDirectoryName(Path.GetDirectoryName(assetsPath)!)!;
            foreach (var library in libraries.EnumerateObject())
                if (library.Value.TryGetProperty("type", out var type) && type.GetString() == "project" &&
                    library.Value.TryGetProperty("path", out var path) && path.GetString() is string relativePath)
                    index.ProjectPaths[library.Name] = Path.GetFullPath(relativePath, projectDirectory);
        }

        if (root.TryGetProperty("project", out var project) &&
            project.TryGetProperty("frameworks", out var frameworks))
        {
            foreach (var framework in frameworks.EnumerateObject())
            {
                if (!framework.Value.TryGetProperty("dependencies", out var dependencies))
                    continue;

                foreach (var dependency in dependencies.EnumerateObject())
                    index.DirectPackages.Add(dependency.Name);
            }
        }

        if (!root.TryGetProperty("targets", out var targets) || !targets.EnumerateObject().Any())
        {
            index.DependencyGraphs.Add(new(projectName, projectPath, "Unavailable", [], [], [],
                ["Package assets contain no target graphs."]));
            return index;
        }

        foreach (var target in targets.EnumerateObject())
        {
            index.DependencyGraphs.Add(BuildGraph(root, target, assetsPath, projectName, projectPath));
            foreach (var library in target.Value.EnumerateObject())
            {
                if (!library.Value.TryGetProperty("type", out var typeElement) ||
                    typeElement.GetString() != "package")
                {
                    continue;
                }

                var parts = library.Name.Split('/', 2);
                if (parts.Length != 2)
                    continue;

                var packageId = parts[0];
                var version = parts[1];
                index.Packages[packageId] = (packageId, version);

                if (!library.Value.TryGetProperty("compile", out var compile))
                    continue;

                foreach (var asset in compile.EnumerateObject())
                {
                    var assemblyPath = asset.Name;
                    if (assemblyPath.EndsWith("_._", StringComparison.Ordinal))
                        continue;

                    var assemblyName = Path.GetFileNameWithoutExtension(assemblyPath);
                    index.AssemblyToPackage[assemblyName] = packageId;
                }
            }
        }

        return index;
    }

    private static DependencyGraph BuildGraph(
        JsonElement assets,
        JsonProperty target,
        string assetsPath,
        string projectName,
        string projectPath)
    {
        var warnings = new List<string>();
        var nodes = new List<DependencyNode>();
        foreach (var library in target.Value.EnumerateObject())
        {
            if (!library.Value.TryGetProperty("type", out var type) ||
                type.GetString() is not ("package" or "project"))
                continue;
            var parts = library.Name.Split('/', 2);
            if (parts.Length != 2 || parts.Any(string.IsNullOrWhiteSpace))
            {
                warnings.Add($"Invalid resolved library identity: {library.Name}");
                continue;
            }
            nodes.Add(new(library.Name, parts[0], parts[1], type.GetString()!));
        }

        var byKey = nodes.ToDictionary(node => node.Key, StringComparer.OrdinalIgnoreCase);
        var byName = nodes.GroupBy(node => node.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
        string? Resolve(string name)
        {
            if (byName.TryGetValue(name, out var matches) && matches.Length == 1)
                return matches[0].Key;
            warnings.Add($"Could not uniquely resolve dependency '{name}' in target '{target.Name}'.");
            return null;
        }

        var edges = new List<DependencyEdge>();
        foreach (var library in target.Value.EnumerateObject())
        {
            if (!byKey.ContainsKey(library.Name) ||
                !library.Value.TryGetProperty("dependencies", out var dependencies))
                continue;
            foreach (var dependency in dependencies.EnumerateObject())
            {
                var resolved = Resolve(dependency.Name);
                if (resolved is not null)
                    edges.Add(new(library.Name, resolved)
                    {
                        Constraint = dependency.Value.ValueKind == JsonValueKind.String
                            ? dependency.Value.GetString() : null
                    });
            }
        }

        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directConstraints = new Dictionary<string, DirectPackageConstraint>(StringComparer.OrdinalIgnoreCase);
        var framework = target.Name.Split('/', 2)[0];
        if (assets.TryGetProperty("project", out var project) &&
            project.TryGetProperty("frameworks", out var frameworks) &&
            frameworks.TryGetProperty(framework, out var frameworkDetails))
        {
            if (frameworkDetails.TryGetProperty("dependencies", out var dependencies))
            {
                foreach (var dependency in dependencies.EnumerateObject())
                {
                    var resolved = Resolve(dependency.Name);
                    if (resolved is not null)
                    {
                        roots.Add(resolved);
                        var details = dependency.Value;
                        var version = details.ValueKind == JsonValueKind.Object &&
                                      details.TryGetProperty("version", out var value) &&
                                      value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                        var central = details.ValueKind == JsonValueKind.Object &&
                                      details.TryGetProperty("versionCentrallyManaged", out var managed) &&
                                      managed.ValueKind == JsonValueKind.True;
                        directConstraints[resolved] = new(version, central ? "central" : "unknown");
                    }
                }
            }
        }
        else
        {
            warnings.Add($"Direct package references were not recorded for target '{target.Name}'.");
        }

        if (assets.TryGetProperty("project", out project) &&
            project.TryGetProperty("restore", out var restore) &&
            restore.TryGetProperty("frameworks", out var restoreFrameworks) &&
            restoreFrameworks.TryGetProperty(framework, out var restoreFramework))
        {
            if (restoreFramework.TryGetProperty("projectReferences", out var references))
            {
                var projectDirectory = Path.GetDirectoryName(Path.GetDirectoryName(assetsPath)!)!;
                foreach (var reference in references.EnumerateObject())
                {
                    var referencePath = reference.Value.TryGetProperty("projectPath", out var path)
                        ? path.GetString()
                        : reference.Name;
                    var matching = nodes.Where(node => node.Type == "project" &&
                        assets.TryGetProperty("libraries", out var libraries) &&
                        libraries.TryGetProperty(node.Key, out var library) &&
                        library.TryGetProperty("path", out var libraryPath) &&
                        libraryPath.GetString() is string relative &&
                        referencePath is not null &&
                        string.Equals(Path.GetFullPath(relative, projectDirectory),
                            Path.GetFullPath(referencePath, projectDirectory),
                            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                        .ToArray();
                    if (matching.Length == 1)
                        roots.Add(matching[0].Key);
                    else
                        warnings.Add($"Could not uniquely resolve project reference '{reference.Name}' in target '{target.Name}'.");
                }
            }
        }
        else
        {
            warnings.Add($"Project-reference roots were not recorded for target '{target.Name}'.");
        }

        return new(projectName, projectPath, target.Name, nodes, roots.ToArray(), edges, warnings.Distinct().ToArray())
        {
            DirectConstraints = directConstraints
        };
    }
}
