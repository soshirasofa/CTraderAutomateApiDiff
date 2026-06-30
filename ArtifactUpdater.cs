using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;

internal sealed record ArtifactManifest(
    string Tool,
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyList<ArtifactManifestEntry> Artifacts
);

internal sealed record ArtifactManifestEntry(
    string TargetName,
    string FileName,
    string SourceLabel,
    string DestinationRelativePath,
    string TargetFramework,
    string? PackageId,
    string? PackageVersion,
    string Sha256,
    long Length,
    string Status
);

internal static class ArtifactUpdater
{
    const string ApiDllFileName = "cAlgo.API.dll";
    const string ApiXmlFileName = "cAlgo.API.xml";
    const string DefaultLocalSourceDir = "../../../API";
    const string LocalTargetFramework = "net40";

    public static async Task UpdateAsync(
        IConfigurationSection section,
        string toolRoot,
        string outputDir
    )
    {
        var entries = new List<ArtifactManifestEntry>();
        Directory.CreateDirectory(outputDir);

        Console.WriteLine("[Artifacts]");
        var localSourceDir = ToolPaths.ResolvePath(
            toolRoot,
            section["LocalSourceDir"] ?? DefaultLocalSourceDir
        );
        entries.AddRange(
            CopyApiArtifacts(
                "LocalDocuments",
                "local-source",
                localSourceDir,
                ToolPaths.ResolvePath(toolRoot, "local"),
                LocalTargetFramework,
                package: null,
                toolRoot
            )
        );

        var package = await NuGetPackageResolver.RestoreAsync(toolRoot);
        var nugetSourceDir = Path.Combine(package.PackageDirectory, "lib", package.TargetFramework);
        entries.AddRange(
            CopyApiArtifacts(
                "NuGet",
                $"{package.PackageId} package {package.TargetFramework}",
                nugetSourceDir,
                ToolPaths.ResolvePath(toolRoot, "nuget"),
                package.TargetFramework,
                package,
                toolRoot
            )
        );

        WriteManifest(outputDir, entries);
        Console.WriteLine();
    }

    static IReadOnlyList<ArtifactManifestEntry> CopyApiArtifacts(
        string targetName,
        string sourceLabel,
        string sourceDir,
        string destinationDir,
        string targetFramework,
        NuGetPackageResolution? package,
        string toolRoot
    )
    {
        sourceDir = Path.GetFullPath(sourceDir);
        destinationDir = Path.GetFullPath(destinationDir);
        EnsureApiFilesExist(sourceDir, targetName);
        Directory.CreateDirectory(destinationDir);

        return new[]
        {
            CopyIfHashChanged(
                targetName,
                sourceLabel,
                Path.Combine(sourceDir, ApiDllFileName),
                Path.Combine(destinationDir, ApiDllFileName),
                targetFramework,
                package,
                toolRoot
            ),
            CopyIfHashChanged(
                targetName,
                sourceLabel,
                Path.Combine(sourceDir, ApiXmlFileName),
                Path.Combine(destinationDir, ApiXmlFileName),
                targetFramework,
                package,
                toolRoot
            ),
        };
    }

    static ArtifactManifestEntry CopyIfHashChanged(
        string targetName,
        string sourceLabel,
        string sourcePath,
        string destinationPath,
        string targetFramework,
        NuGetPackageResolution? package,
        string toolRoot
    )
    {
        var sourceHash = ComputeSha256(sourcePath);
        var shouldCopy =
            !File.Exists(destinationPath)
            || !string.Equals(
                sourceHash,
                ComputeSha256(destinationPath),
                StringComparison.OrdinalIgnoreCase
            );
        var status = shouldCopy ? "updated" : "current";

        if (shouldCopy)
        {
            File.Copy(sourcePath, destinationPath, overwrite: true);
            File.SetLastWriteTimeUtc(destinationPath, File.GetLastWriteTimeUtc(sourcePath));
        }

        Console.WriteLine($"  {targetName}: {status} {Path.GetFileName(destinationPath)}");
        var fileInfo = new FileInfo(destinationPath);
        return new ArtifactManifestEntry(
            targetName,
            Path.GetFileName(destinationPath),
            sourceLabel,
            ToolPaths.ToRelativePath(toolRoot, destinationPath),
            targetFramework,
            package?.PackageId,
            package?.Version,
            sourceHash,
            fileInfo.Length,
            status
        );
    }

    static void WriteManifest(string outputDir, IReadOnlyList<ArtifactManifestEntry> entries)
    {
        var manifest = new ArtifactManifest(
            "ctrader-automate-api-diff",
            DateTimeOffset.UtcNow,
            entries
        );

        var manifestPath = Path.Combine(outputDir, "artifact-manifest.json");
        var options = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, options));
        Console.WriteLine($"  MANIFEST: {manifestPath}");
    }

    static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    static void EnsureApiFilesExist(string directory, string name)
    {
        if (!File.Exists(Path.Combine(directory, ApiDllFileName)))
            throw new FileNotFoundException($"{ApiDllFileName} not found for {name}: {directory}");

        if (!File.Exists(Path.Combine(directory, ApiXmlFileName)))
            throw new FileNotFoundException($"{ApiXmlFileName} not found for {name}: {directory}");
    }
}
