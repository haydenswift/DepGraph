namespace DepGraph.Core;

internal static class LegacyReportBuilder
{
    internal static AnalysisDocument Build(AnalysisEvidence evidence, string rootDirectory, NuGetVulnerabilityAudit? audit = null)
    {
        var duplicateNames = evidence.Projects.Items.GroupBy(project => project.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var projectNames = evidence.Projects.Items.ToDictionary(project => project.Id,
            project => duplicateNames.Contains(project.Name) ? project.Id : project.Name, StringComparer.Ordinal);

        var warnings = evidence.Diagnostics.Where(item => item.Severity is "warning" or "error")
            .Select(item => item.Message).ToList();
        warnings.Add("The legacy report collapses package versions and target-specific relationships. Dependency paths are not included in this report, and full context bundles are not available.");
        if (duplicateNames.Count > 0)
            warnings.Add("Projects with duplicate names are identified by their repository-relative paths.");

        var packages = evidence.Packages.Items.Select(package =>
        {
            var direct = package.Resolutions.Items.Where(item => item.Relationship == "direct")
                .Select(item => projectNames[item.ProjectId]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var transitive = package.Resolutions.Items.Where(item => item.Relationship == "transitive")
                .Select(item => projectNames[item.ProjectId]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var hits = new List<UsageHit>();
            foreach (var item in package.Usage.Items)
            {
                var relationships = package.Resolutions.Items
                    .Where(resolution => resolution.ProjectId == item.ProjectId)
                    .Select(resolution => resolution.Relationship).Distinct(StringComparer.Ordinal).ToArray();
                if (relationships.Length != 1 || relationships[0] == "unknown")
                {
                    warnings.Add($"Omitted a legacy usage record for '{package.Name}' because its direct/transitive relationship is unknown or varies by target.");
                    continue;
                }
                var project = evidence.Projects.Items.First(project => project.Id == item.ProjectId);
                var projectDirectory = project.Path is null
                    ? rootDirectory
                    : Path.GetDirectoryName(Path.GetFullPath(project.Path, rootDirectory))!;
                var file = Path.GetRelativePath(projectDirectory, Path.GetFullPath(item.File, rootDirectory));
                hits.Add(new UsageHit(package.Name, projectNames[item.ProjectId], file, item.Line,
                    item.Symbol ?? item.Kind, item.Confidence ?? item.Kind,
                    relationships[0] == "direct"));
            }
            var version = package.Resolutions.Items.Select(item => item.Version)
                .FirstOrDefault(value => value is not null) ?? "unknown";
            return new PackageProfile(package.Name, version, direct, transitive, hits);
        }).ToArray();

        var report = new AnalysisDocument
        {
            SchemaVersion = AnalysisDocument.CurrentSchemaVersion,
            Solution = evidence.Analysis.Scope,
            AnalyzedAt = evidence.Analysis.AnalyzedAt,
            ProjectCount = evidence.Projects.Items.Count,
            PackageCount = packages.Length,
            Projects = projectNames.Values.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray(),
            ProjectReferences = evidence.ProjectReferences.Items
                .Select(reference => new ProjectReference(projectNames[reference.SourceProjectId], projectNames[reference.TargetProjectId]))
                .Distinct().ToArray(),
            Packages = packages,
            VulnerabilityAudit = audit,
            WorkspaceWarnings = warnings.Distinct(StringComparer.Ordinal).ToArray(),
            PackageContextAvailable = false
        };
        report.Validate();
        return report;
    }
}
