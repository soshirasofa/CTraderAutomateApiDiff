using System;
using System.IO;

internal static class ToolPaths
{
    const string AppSettingsFileName = "appsettings.json";

    public static string FindToolRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null)
        {
            var settingsPath = Path.Combine(current.FullName, AppSettingsFileName);
            var probeDir = Path.Combine(current.FullName, "NuGetProbe");
            if (File.Exists(settingsPath) && Directory.Exists(probeDir))
                return current.FullName;

            current = current.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate tool root. Expected a parent directory containing {AppSettingsFileName} and NuGetProbe."
        );
    }

    public static string ResolvePath(string baseDir, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Path must not be empty.", nameof(path));

        var expanded = Environment.ExpandEnvironmentVariables(path);
        return Path.GetFullPath(
            Path.IsPathRooted(expanded) ? expanded : Path.Combine(baseDir, expanded)
        );
    }

    public static string ToRelativePath(string baseDir, string path)
    {
        return Path.GetRelativePath(baseDir, path).Replace('\\', '/');
    }
}
