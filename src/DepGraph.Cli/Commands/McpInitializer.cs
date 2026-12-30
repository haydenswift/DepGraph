using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DepGraph.Core;

namespace DepGraph.Cli.Commands;

internal sealed class McpInitializer
{
    private const string ResourcePrefix = "DepGraph.Mcp.";
    private const string ManagedMarker = "DepGraph managed MCP environment v1";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly Func<string, IReadOnlyList<string>, Task<McpProcessResult>> _run;

    internal McpInitializer() : this(RunAsync) { }

    internal McpInitializer(Func<string, IReadOnlyList<string>, Task<McpProcessResult>> run)
    {
        _run = run;
    }

    internal async Task InitializeAsync(string rootDirectory, Action<string> progress)
    {
        var paths = DepGraphPaths.FromRepository(rootDirectory);
        var directory = Path.Combine(paths.StateDirectory, "mcp");
        var environment = Path.Combine(directory, "venv");
        var python = Path.Combine(environment, OperatingSystem.IsWindows() ? "Scripts" : "bin",
            OperatingSystem.IsWindows() ? "python.exe" : "python");
        var marker = Path.Combine(directory, ".depgraph-managed");
        var installed = Path.Combine(directory, ".installed");
        var configPath = Path.Combine(paths.RootDirectory, ".mcp.json");

        EnsureNotLink(paths.StateDirectory);
        EnsureNotLink(directory);
        EnsureNotLink(environment);
        EnsureNotLink(marker);
        EnsureNotLink(installed);
        EnsureNotLink(configPath);
        if (Directory.Exists(configPath))
            throw new IOException($"MCP configuration path is a directory: {configPath}");
        if (Directory.Exists(directory) &&
            (!File.Exists(marker) || await File.ReadAllTextAsync(marker) != ManagedMarker))
            throw new IOException($"Refusing to modify an unmanaged MCP directory: {directory}");

        var configBytes = File.Exists(configPath) ? await File.ReadAllBytesAsync(configPath) : null;
        var config = ParseConfig(configBytes);
        var servers = config["mcpServers"] as JsonObject;
        if (config.ContainsKey("mcpServers") && servers is null)
            throw new InvalidDataException("The .mcp.json 'mcpServers' property must be an object.");
        servers ??= new JsonObject();
        var entry = new JsonObject
        {
            ["type"] = "stdio",
            ["command"] = python,
            ["args"] = new JsonArray("-I", "-m", "depgraph_mcp.server", "--repository", paths.RootDirectory),
            ["tools"] = new JsonArray("*")
        };
        if (servers.TryGetPropertyValue("depgraph", out var existing) && !JsonNode.DeepEquals(existing, entry))
            throw new InvalidDataException(
                "The 'depgraph' MCP server is already configured differently. Remove or rename that entry before running init --with-mcp; it was not changed.");

        var resources = ReadPackage();
        var fingerprint = Fingerprint(resources);
        var ready = File.Exists(python) && File.Exists(installed) &&
                    await File.ReadAllTextAsync(installed) == fingerprint;
        if (ready)
        {
            var check = await _run(python, ["-I", "-c", "import depgraph_mcp.server"]);
            ready = check.ExitCode == 0;
            if (!ready)
                progress("Existing MCP environment is incomplete; reinstalling the bundled server.");
        }

        if (!ready)
        {
            (string Command, string[] Prefix)? interpreter = File.Exists(python) && File.Exists(installed)
                ? null
                : await FindPythonAsync();
            if (!Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
                await using var markerStream = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await using var markerWriter = new StreamWriter(markerStream, new UTF8Encoding(false));
                await markerWriter.WriteAsync(ManagedMarker);
            }
            if (interpreter is not null)
            {
                progress("Creating the repository-local MCP virtual environment...");
                await RunRequiredAsync(interpreter.Value.Command,
                    [.. interpreter.Value.Prefix, "-I", "-m", "venv", environment], "Python virtual environment creation");
            }

            if (File.Exists(installed))
                File.Delete(installed);
            var temporary = Path.Combine(Path.GetTempPath(), $"depgraph-mcp-{Guid.NewGuid():N}");
            Directory.CreateDirectory(temporary);
            try
            {
                foreach (var (relativePath, contents) in resources)
                {
                    var destination = Path.Combine(temporary, relativePath);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    await File.WriteAllBytesAsync(destination, contents);
                }
                progress("Installing the bundled MCP server. Python dependencies may be downloaded from the configured package index.");
                await RunRequiredAsync(python,
                    ["-I", "-m", "pip", "install", "--disable-pip-version-check", "--no-input", "--upgrade", "--force-reinstall", temporary],
                    "MCP server installation");
                await RunRequiredAsync(python, ["-I", "-c", "import depgraph_mcp.server"], "MCP server verification");
                await File.WriteAllTextAsync(installed, fingerprint);
            }
            finally
            {
                Directory.Delete(temporary, recursive: true);
            }
        }
        else
            progress("The bundled MCP server is already installed.");

        if (!servers.ContainsKey("depgraph"))
        {
            servers["depgraph"] = entry;
            if (!config.ContainsKey("mcpServers"))
                config["mcpServers"] = servers;
            await WriteConfigAsync(configPath, configBytes, config);
        }
        else
            await EnsureConfigUnchangedAsync(configPath, configBytes!);
        progress("MCP configuration is ready in .mcp.json. It contains machine-specific paths; review it before committing.");
        progress("Restart or reload your Copilot session to discover the server.");
    }

    private async Task<(string Command, string[] Prefix)> FindPythonAsync()
    {
        (string Command, string[] Prefix)[] candidates = OperatingSystem.IsWindows()
            ? [("py", ["-3"]), ("python", [])]
            : [("python3", []), ("python", [])];
        var details = new List<string>();
        foreach (var candidate in candidates)
        {
            try
            {
                var result = await _run(candidate.Command,
                    [.. candidate.Prefix, "-I", "-c", "import sys; sys.exit(0 if sys.version_info >= (3, 11) else 1)"]);
                if (result.ExitCode == 0)
                    return candidate;
                var message = (result.Error + result.Output).Trim();
                if (!string.IsNullOrEmpty(message))
                    details.Add($"{candidate.Command}: {message}");
            }
            catch (Win32Exception exception)
            {
                details.Add($"{candidate.Command}: {exception.Message}");
            }
        }
        throw new InvalidOperationException(
            $"Python 3.11 or later with venv and pip is required on PATH.{(details.Count > 0 ? $" {string.Join(" ", details)}" : "")}");
    }

    private async Task RunRequiredAsync(string executable, IReadOnlyList<string> arguments, string operation)
    {
        var result = await _run(executable, arguments);
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"{operation} failed (exit code {result.ExitCode}):{Environment.NewLine}{result.Output}{result.Error}");
    }

    private static async Task<McpProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Could not start {executable}.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return new(process.ExitCode, await output, await error);
    }

    private static JsonObject ParseConfig(byte[]? bytes)
    {
        if (bytes is null)
            return new JsonObject();
        ReadOnlyMemory<byte> json = bytes;
        if (bytes.AsSpan().StartsWith("\uFEFF"u8))
            json = json[3..];
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException(".mcp.json must contain a JSON object.");
        RejectDuplicateKeys(document.RootElement);
        return JsonNode.Parse(json.Span)!.AsObject();
    }

    private static void RejectDuplicateKeys(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new InvalidDataException($".mcp.json contains a duplicate property: {property.Name}");
                RejectDuplicateKeys(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray())
                RejectDuplicateKeys(item);
    }

    private static IReadOnlyDictionary<string, byte[]> ReadPackage()
    {
        var assembly = typeof(McpInitializer).Assembly;
        var resources = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal)))
        {
            var suffix = name[ResourcePrefix.Length..];
            var path = suffix == "pyproject.toml"
                ? suffix
                : suffix.StartsWith("depgraph_mcp.", StringComparison.Ordinal) && suffix.EndsWith(".py", StringComparison.Ordinal)
                    ? Path.Combine("depgraph_mcp", suffix["depgraph_mcp.".Length..])
                    : throw new InvalidDataException($"Unexpected bundled MCP resource: {name}");
            using var stream = assembly.GetManifestResourceStream(name)
                ?? throw new InvalidDataException($"Missing bundled MCP resource: {name}");
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            resources.Add(path, buffer.ToArray());
        }
        if (!resources.ContainsKey("pyproject.toml") ||
            !resources.ContainsKey(Path.Combine("depgraph_mcp", "server.py")))
            throw new InvalidDataException("The bundled MCP package is incomplete.");
        return resources;
    }

    private static string Fingerprint(IReadOnlyDictionary<string, byte[]> resources)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (path, contents) in resources)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(path));
            hash.AppendData(contents);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static async Task WriteConfigAsync(string path, byte[]? original, JsonObject config)
    {
        EnsureNotLink(path);
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".mcp-{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = original is null
                    ? UnixFileMode.UserRead | UnixFileMode.UserWrite
                    : File.GetUnixFileMode(path);
            await using (var stream = new FileStream(temporary, options))
            {
                if (OperatingSystem.IsWindows() && original is not null)
                    stream.SetAccessControl(new FileInfo(path).GetAccessControl(AccessControlSections.Access));
                await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                await writer.WriteAsync(config.ToJsonString(JsonOptions) + Environment.NewLine);
            }
            if (original is not null)
                await EnsureConfigUnchangedAsync(path, original);
            else
                EnsureNotLink(path);
            if (original is not null && OperatingSystem.IsWindows())
                File.Replace(temporary, path, destinationBackupFileName: null);
            else
                File.Move(temporary, path, overwrite: original is not null);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static async Task EnsureConfigUnchangedAsync(string path, byte[] original)
    {
        EnsureNotLink(path);
        if (!File.Exists(path) || !(await File.ReadAllBytesAsync(path)).AsSpan().SequenceEqual(original))
            throw new IOException(".mcp.json changed during MCP setup; its changes were not overwritten. Run init --with-mcp again.");
    }

    private static void EnsureNotLink(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"MCP setup path must not be a symbolic link or reparse point: {path}");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }
}

internal sealed record McpProcessResult(int ExitCode, string Output, string Error);
