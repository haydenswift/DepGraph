namespace DepGraph.Core;

public interface ISolutionLocator
{
    string ResolveSolutionPath(DepGraphPaths paths, string? solutionPath);
}
