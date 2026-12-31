using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DepGraph.Cli.Commands;

namespace DepGraph.Core.Tests;

public sealed class McpInitializerTests
{
    [Fact]
    public async Task InitializeAsync_PreservesExistingServersAndReusesInstalledPackage()
    {
        var root = Directory.CreateTempSubdirectory("depgraph-mcp-init-");
        try
        {
            var configPath = Path.Combine(root.FullName, ".mcp.json");
            await File.WriteAllTextAsync(configPath,
                """{"custom":{"keep":true},"mcpServers":{"other":{"command":"other-tool","args":["x"]}}}""");
            var runner = new FakeRunner();
            var messages = new List<string>();
            var initializer = new McpInitializer(runner.RunAsync);
            await initializer.InitializeAsync(root.FullName, messages.Add);

            var config = JsonNode.Parse(await File.ReadAllTextAsync(configPath))!;
            Assert.True(config["custom"]!["keep"]!.GetValue<bool>());
            Assert.Equal("other-tool", config["mcpServers"]!["other"]!["command"]!.GetValue<string>());
            var entry = config["mcpServers"]!["depgraph"]!;
            var python = Path.Combine(root.FullName, ".depgraph", "mcp", "venv",
                OperatingSystem.IsWindows() ? "Scripts" : "bin", OperatingSystem.IsWindows() ? "python.exe" : "python");
            Assert.Equal(python, entry["command"]!.GetValue<string>());
            Assert.Equal(new[] { "-I", "-m", "depgraph_mcp.server", "--repository", root.FullName },
                entry["args"]!.AsArray().Select(item => item!.GetValue<string>()));
            Assert.Equal("*", entry["tools"]![0]!.GetValue<string>());
            Assert.True(runner.PackageIncludedServer);
            Assert.Equal(1, runner.InstallCount);
            Assert.Contains(runner.Calls, call => call.Contains("pip") && call.Contains("--force-reinstall"));
            Assert.Contains(messages, message => message.Contains("machine-specific", StringComparison.Ordinal));

            var original = await File.ReadAllTextAsync(configPath);
            await initializer.InitializeAsync(root.FullName, messages.Add);
            Assert.Equal(1, runner.InstallCount);
            Assert.Equal(original, await File.ReadAllTextAsync(configPath));
            Assert.Contains(messages, message => message.Contains("already installed", StringComparison.Ordinal));
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("""{"mcpServers":{"depgraph":{"command":"existing-server"}}}""", typeof(InvalidDataException))]
    [InlineData("""{"mcpServers":null}""", typeof(InvalidDataException))]
    [InlineData("""{"mcpServers":{},"mcpServers":{}}""", typeof(InvalidDataException))]
    [InlineData("{\"mcpServers\":{ // existing comment\n}}", typeof(JsonException))]
    public async Task InitializeAsync_RejectsConflictingOrInvalidConfigurationWithoutChanges(string text, Type errorType)
    {
        var root = Directory.CreateTempSubdirectory("depgraph-mcp-conflict-");
        try
        {
            var configPath = Path.Combine(root.FullName, ".mcp.json");
            await File.WriteAllTextAsync(configPath, text);
            var runner = new FakeRunner();
            var error = await Record.ExceptionAsync(() =>
                new McpInitializer(runner.RunAsync).InitializeAsync(root.FullName, _ => { }));
            Assert.IsAssignableFrom(errorType, error);
            Assert.Equal(text, await File.ReadAllTextAsync(configPath));
            Assert.Empty(runner.Calls);
            Assert.False(Directory.Exists(Path.Combine(root.FullName, ".depgraph")));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task InitializeAsync_AcceptsUtf8BomAndPreservesExistingPermissions()
    {
        var root = Directory.CreateTempSubdirectory("depgraph-mcp-permissions-");
        try
        {
            var configPath = Path.Combine(root.FullName, ".mcp.json");
            await File.WriteAllTextAsync(configPath, """{"mcpServers":{"other":{"command":"other"}}}""",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(configPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            await new McpInitializer(new FakeRunner().RunAsync).InitializeAsync(root.FullName, _ => { });
            Assert.NotNull(JsonNode.Parse(await File.ReadAllTextAsync(configPath))!["mcpServers"]!["other"]);
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(configPath));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task InitializeAsync_LeavesConfigurationUntouchedOnInstallationFailureAndCanRetry()
    {
        var root = Directory.CreateTempSubdirectory("depgraph-mcp-retry-");
        try
        {
            var configPath = Path.Combine(root.FullName, ".mcp.json");
            const string original = """{"mcpServers":{"other":{"command":"other"}}}""";
            await File.WriteAllTextAsync(configPath, original);
            var runner = new FakeRunner { FailInstall = true };
            var initializer = new McpInitializer(runner.RunAsync);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => initializer.InitializeAsync(root.FullName, _ => { }));
            Assert.Contains("install failed", error.Message);
            Assert.Equal(original, await File.ReadAllTextAsync(configPath));

            runner.FailInstall = false;
            await initializer.InitializeAsync(root.FullName, _ => { });
            Assert.NotNull(JsonNode.Parse(await File.ReadAllTextAsync(configPath))!["mcpServers"]!["depgraph"]);
            Assert.Equal(2, runner.InstallCount);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task InitializeAsync_RetriesPartiallyCreatedVirtualEnvironment()
    {
        var root = Directory.CreateTempSubdirectory("depgraph-mcp-venv-retry-");
        try
        {
            var runner = new FakeRunner { FailVenv = true };
            var initializer = new McpInitializer(runner.RunAsync);
            await Assert.ThrowsAsync<InvalidOperationException>(() => initializer.InitializeAsync(root.FullName, _ => { }));
            Assert.False(File.Exists(Path.Combine(root.FullName, ".mcp.json")));

            runner.FailVenv = false;
            await initializer.InitializeAsync(root.FullName, _ => { });
            Assert.Equal(2, runner.Calls.Count(call => call.Contains("venv")));
            Assert.Equal(1, runner.InstallCount);
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite,
                    File.GetUnixFileMode(Path.Combine(root.FullName, ".mcp.json")));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task InitializeAsync_DoesNotOverwriteChangesMadeDuringInstallation()
    {
        var root = Directory.CreateTempSubdirectory("depgraph-mcp-concurrent-");
        try
        {
            var configPath = Path.Combine(root.FullName, ".mcp.json");
            await File.WriteAllTextAsync(configPath, """{"mcpServers":{}}""");
            const string updated = """{"mcpServers":{"new":{"command":"new"}}}""";
            var runner = new FakeRunner { DuringInstall = () => File.WriteAllText(configPath, updated) };
            var error = await Assert.ThrowsAsync<IOException>(() =>
                new McpInitializer(runner.RunAsync).InitializeAsync(root.FullName, _ => { }));
            Assert.Contains("changed during MCP setup", error.Message);
            Assert.Equal(updated, await File.ReadAllTextAsync(configPath));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task InitializeAsync_ReportsChangesToExistingEntryDuringUpdate()
    {
        var root = Directory.CreateTempSubdirectory("depgraph-mcp-concurrent-existing-");
        try
        {
            var configPath = Path.Combine(root.FullName, ".mcp.json");
            var runner = new FakeRunner();
            var initializer = new McpInitializer(runner.RunAsync);
            await initializer.InitializeAsync(root.FullName, _ => { });
            await File.WriteAllTextAsync(Path.Combine(root.FullName, ".depgraph", "mcp", ".installed"), "outdated");
            const string updated = """{"mcpServers":{"other":{"command":"other"}}}""";
            runner.DuringInstall = () => File.WriteAllText(configPath, updated);

            var error = await Assert.ThrowsAsync<IOException>(() => initializer.InitializeAsync(root.FullName, _ => { }));
            Assert.Contains("changed during MCP setup", error.Message);
            Assert.Equal(updated, await File.ReadAllTextAsync(configPath));
            Assert.Equal(2, runner.InstallCount);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task InitializeAsync_RejectsUnmanagedDirectoriesAndLinkedConfiguration()
    {
        var root = Directory.CreateTempSubdirectory("depgraph-mcp-safety-");
        try
        {
            var directory = Directory.CreateDirectory(Path.Combine(root.FullName, ".depgraph", "mcp"));
            var userFile = Path.Combine(directory.FullName, "user.txt");
            await File.WriteAllTextAsync(userFile, "user content");
            var runner = new FakeRunner();
            await Assert.ThrowsAsync<IOException>(() =>
                new McpInitializer(runner.RunAsync).InitializeAsync(root.FullName, _ => { }));
            Assert.Equal("user content", await File.ReadAllTextAsync(userFile));
            Assert.Empty(runner.Calls);

            if (!OperatingSystem.IsWindows())
            {
                directory.Delete(recursive: true);
                var target = Path.Combine(root.FullName, "target.json");
                await File.WriteAllTextAsync(target, "{}");
                File.CreateSymbolicLink(Path.Combine(root.FullName, ".mcp.json"), target);
                await Assert.ThrowsAsync<IOException>(() =>
                    new McpInitializer(runner.RunAsync).InitializeAsync(root.FullName, _ => { }));
                Assert.Equal("{}", await File.ReadAllTextAsync(target));
            }
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task InitializeAsync_ReportsMissingPythonBeforeWritingConfiguration()
    {
        var root = Directory.CreateTempSubdirectory("depgraph-mcp-python-");
        try
        {
            var runner = new FakeRunner { PythonMissing = true };
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                new McpInitializer(runner.RunAsync).InitializeAsync(root.FullName, _ => { }));
            Assert.Contains("Python 3.11 or later", error.Message);
            Assert.False(File.Exists(Path.Combine(root.FullName, ".mcp.json")));
            Assert.False(Directory.Exists(Path.Combine(root.FullName, ".depgraph")));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task InitWithoutOption_DoesNotSetUpMcp()
    {
        var root = Directory.CreateTempSubdirectory("depgraph-init-");
        try
        {
            var cli = Path.Combine(AppContext.BaseDirectory, "DepGraph.Cli.dll");
            var (exitCode, output, error) = await DotnetCommand.RunAsync(root.FullName, cli, "init");
            Assert.True(exitCode == 0, output + error);
            Assert.True(File.Exists(Path.Combine(root.FullName, ".depgraph", "config.json")));
            Assert.False(File.Exists(Path.Combine(root.FullName, ".mcp.json")));
            Assert.False(Directory.Exists(Path.Combine(root.FullName, ".depgraph", "mcp")));
        }
        finally { root.Delete(recursive: true); }
    }

    private sealed class FakeRunner
    {
        public List<IReadOnlyList<string>> Calls { get; } = [];
        public int InstallCount { get; private set; }
        public bool PackageIncludedServer { get; private set; }
        public bool FailInstall { get; set; }
        public bool FailVenv { get; set; }
        public bool PythonMissing { get; set; }
        public Action? DuringInstall { get; set; }

        public Task<McpProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments)
        {
            Calls.Add(arguments);
            if (PythonMissing)
                throw new Win32Exception("not found");
            if (arguments.Contains("venv"))
            {
                var environment = arguments[^1];
                var bin = Directory.CreateDirectory(Path.Combine(environment, OperatingSystem.IsWindows() ? "Scripts" : "bin"));
                File.WriteAllText(Path.Combine(bin.FullName, OperatingSystem.IsWindows() ? "python.exe" : "python"), "");
                if (FailVenv)
                    return Task.FromResult(new McpProcessResult(1, "", "venv failed"));
            }
            if (arguments.Contains("pip"))
            {
                InstallCount++;
                var package = arguments[^1];
                PackageIncludedServer = File.Exists(Path.Combine(package, "pyproject.toml")) &&
                                        File.Exists(Path.Combine(package, "depgraph_mcp", "server.py")) &&
                                        File.Exists(Path.Combine(package, "depgraph_mcp", "advisories.py")) &&
                                        File.Exists(Path.Combine(package, "depgraph_mcp", "resolutions.py")) &&
                                        File.Exists(Path.Combine(package, "depgraph_mcp", "shipping.py")) &&
                                        File.Exists(Path.Combine(package, "depgraph_mcp", "remediation.py")) &&
                                        File.Exists(Path.Combine(package, "depgraph_mcp", "privacy.py")) &&
                                        File.Exists(Path.Combine(package, "depgraph_mcp", "nuget_cache.py"));
                DuringInstall?.Invoke();
                if (FailInstall)
                    return Task.FromResult(new McpProcessResult(1, "", "install failed"));
            }
            return Task.FromResult(new McpProcessResult(0, "", ""));
        }
    }
}
