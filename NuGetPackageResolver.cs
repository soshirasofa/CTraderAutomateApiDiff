using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

internal sealed record NuGetPackageResolution(
    string PackageId,
    string Version,
    string TargetFramework,
    string PackageDirectory
);

internal static class NuGetPackageResolver
{
    const string PackageId = "cTrader.Automate";
    const string TargetFramework = "net6.0";
    const string ProbeProjectFileName = "CTraderAutomateApiDiff.NuGetProbe.csproj";

    public static async Task<NuGetPackageResolution> RestoreAsync(string toolRoot)
    {
        var probeProjectPath = Path.Combine(toolRoot, "NuGetProbe", ProbeProjectFileName);
        if (!File.Exists(probeProjectPath))
            throw new FileNotFoundException($"NuGet probe project not found: {probeProjectPath}");

        var probeDir = Path.GetDirectoryName(probeProjectPath)!;
        await ProcessRunner.RunDotNetAsync(
            probeDir,
            "restore",
            probeProjectPath,
            "--force",
            "--no-http-cache"
        );

        await ProcessRunner.RunDotNetAsync(
            probeDir,
            "build",
            probeProjectPath,
            "--no-restore",
            "--nologo",
            "/p:AlgoBuild=false",
            "/p:AlgoPublish=false"
        );

        return ResolvePackage(probeProjectPath);
    }

    static NuGetPackageResolution ResolvePackage(string probeProjectPath)
    {
        var assetsPath = Path.Combine(
            Path.GetDirectoryName(probeProjectPath)!,
            "obj",
            "project.assets.json"
        );
        if (!File.Exists(assetsPath))
            throw new FileNotFoundException($"NuGet assets file not found: {assetsPath}");

        using var doc = JsonDocument.Parse(File.ReadAllText(assetsPath));
        if (!doc.RootElement.TryGetProperty("libraries", out var libraries))
            throw new InvalidOperationException(
                $"NuGet assets file has no libraries section: {assetsPath}"
            );

        foreach (var library in libraries.EnumerateObject())
        {
            if (!library.Name.StartsWith(PackageId + "/", StringComparison.OrdinalIgnoreCase))
                continue;

            var version = library.Name[(PackageId.Length + 1)..];
            var packagePath = library.Value.TryGetProperty("path", out var pathProperty)
                ? pathProperty.GetString()
                : null;

            if (string.IsNullOrWhiteSpace(packagePath))
                packagePath = library.Name.Replace('/', Path.DirectorySeparatorChar);
            else
                packagePath = packagePath.Replace('/', Path.DirectorySeparatorChar);

            var packageDir = Path.Combine(GetNuGetGlobalPackagesDirectory(), packagePath);
            if (!Directory.Exists(packageDir))
                throw new DirectoryNotFoundException(
                    $"Resolved NuGet package directory not found: {packageDir}"
                );

            return new NuGetPackageResolution(PackageId, version, TargetFramework, packageDir);
        }

        throw new InvalidOperationException($"{PackageId} was not resolved in {assetsPath}");
    }

    static string GetNuGetGlobalPackagesDirectory()
    {
        var packagesDir = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        if (!string.IsNullOrWhiteSpace(packagesDir))
            return Path.GetFullPath(packagesDir);

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".nuget",
            "packages"
        );
    }
}
