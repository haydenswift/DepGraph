using Microsoft.Build.Locator;

namespace DepGraph.Core;

internal static class SolutionAnalysis
{
    private static readonly object LocatorLock = new();
    private static bool _locatorRegistered;

    // MSBuildLocator may only be registered once per process, before any MSBuild types are loaded.
    internal static void EnsureMsBuildLocator()
    {
        lock (LocatorLock)
        {
            if (_locatorRegistered)
                return;

            MSBuildLocator.RegisterDefaults();
            _locatorRegistered = true;
        }
    }
}
