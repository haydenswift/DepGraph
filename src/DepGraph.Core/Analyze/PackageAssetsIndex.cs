using System.Text.Json;

namespace DepGraph.Core;

internal sealed class PackageAssetsIndex
{
    public HashSet<string> DirectPackages { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, (string Id, string Version)> Packages { get; } =
        new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> AssemblyToPackage { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    public static PackageAssetsIndex Load(string assetsPath)
    {
        var index = new PackageAssetsIndex();
        if (!File.Exists(assetsPath))
            return index;

        using var document = JsonDocument.Parse(File.ReadAllBytes(assetsPath));
        var root = document.RootElement;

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

        if (!root.TryGetProperty("targets", out var targets))
            return index;

        foreach (var target in targets.EnumerateObject())
        {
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
}
