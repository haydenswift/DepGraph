namespace DepGraph.Core;

internal static class NuGetAuditCollector
{
    internal static async Task<NuGetVulnerabilityAudit> CheckAsync(string solutionPath, Action<string>? progress)
    {
        progress?.Invoke("Checking known vulnerabilities using configured NuGet audit sources...");
        var (exitCode, output, error) = await DotnetCommand.RunAsync(
            Path.GetDirectoryName(solutionPath)!, "package", "list", "--project", solutionPath,
            "--vulnerable", "--include-transitive", "--format", "json", "--output-version", "1", "--no-restore");
        var audit = NuGetVulnerabilityAudit.FromCommand(exitCode, output, error);
        if (audit.Error is not null)
            progress?.Invoke($"Vulnerability check incomplete: {audit.Error}");
        return audit;
    }
}
