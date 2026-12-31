using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;

internal sealed record ArtifactFile(string Name, byte[] Content, DateTime LastWriteTimeUtc);

// 比較に使う DLL と XML を、ローカルの cTrader と NuGet から local/ と nuget/ にそろえる。
internal static class ArtifactUpdater
{
    const string LocalTargetName = "LocalDocuments";
    const string NuGetTargetName = "NuGet";
    const string DefaultLocalSourceDir = "../../../API";
    const string LocalTargetFramework = "net40";
    static readonly string[] ApiFileNames = ["cAlgo.API.dll", "cAlgo.API.xml"];

    // 両方の取得元を確認し、変わったファイルだけを更新する。戻り値は manifest に記録する。
    public static async Task<IReadOnlyList<ArtifactManifestEntry>> UpdateAsync(
        IConfigurationSection section,
        string toolRoot,
        ArtifactManifest? previous
    )
    {
        Console.WriteLine("[Artifacts]");

        // 通信を待つ間にローカルのファイルを処理できるよう、NuGet の確認を先に始める。
        var nugetTask = UpdateFromNuGetAsync(toolRoot, previous);
        var local = UpdateFromLocal(section, toolRoot);
        var nuget = await nugetTask;

        var entries = local.Concat(nuget).ToList();
        foreach (var entry in entries)
            Console.WriteLine($"  {entry.TargetName}: {entry.Status} {entry.FileName}");
        return entries;
    }

    // cTrader が Documents に置く API のファイルを取り込む。
    static List<ArtifactManifestEntry> UpdateFromLocal(
        IConfigurationSection section,
        string toolRoot
    )
    {
        var sourceDir = ToolPaths.ResolvePath(
            toolRoot,
            section["LocalSourceDir"] ?? DefaultLocalSourceDir
        );
        return ApiFileNames
            .Select(name =>
            {
                var path = Path.Combine(sourceDir, name);
                if (!File.Exists(path))
                    throw new FileNotFoundException(
                        $"{name} not found for {LocalTargetName}: {sourceDir}"
                    );

                var file = new ArtifactFile(
                    name,
                    File.ReadAllBytes(path),
                    File.GetLastWriteTimeUtc(path)
                );
                return Store(
                    file,
                    LocalTargetName,
                    "local-source",
                    "local",
                    LocalTargetFramework,
                    packageVersion: null,
                    toolRoot
                );
            })
            .ToList();
    }

    // NuGet の最新版が取得済みなら何もせず、新しい版があるときだけ取得する。
    // 接続できないときも、取得済みのファイルがあれば比較を続けられるようにする。
    static async Task<List<ArtifactManifestEntry>> UpdateFromNuGetAsync(
        string toolRoot,
        ArtifactManifest? previous
    )
    {
        var cached = FindCachedNuGetEntries(toolRoot, previous);
        try
        {
            using var client = new NuGetPackageClient();
            var latest = await client.GetLatestStableVersionAsync();
            if (cached != null && cached.All(entry => entry.PackageVersion == latest))
                return cached;

            var files = await client.DownloadAsync(latest, ApiFileNames);
            return files
                .Select(file =>
                    Store(
                        file,
                        NuGetTargetName,
                        $"{NuGetPackageClient.PackageId} package {NuGetPackageClient.TargetFramework}",
                        "nuget",
                        NuGetPackageClient.TargetFramework,
                        latest,
                        toolRoot
                    )
                )
                .ToList();
        }
        catch (Exception ex)
            when (cached != null
                && ex is HttpRequestException or OperationCanceledException or IOException
            )
        {
            Console.Error.WriteLine(
                $"  WARNING: NuGet is unavailable. Using cached {cached[0].PackageId} {cached[0].PackageVersion}. ({ex.Message})"
            );
            return cached.Select(entry => entry with { Status = "cached" }).ToList();
        }
    }

    // 前回取得した NuGet のファイルが、記録したハッシュのまま残っているかを確かめる。
    // 欠けていたり書き換わっていたりする場合は、取得し直すために null を返す。
    static List<ArtifactManifestEntry>? FindCachedNuGetEntries(
        string toolRoot,
        ArtifactManifest? previous
    )
    {
        var entries = previous
            ?.Artifacts.Where(entry => entry.TargetName == NuGetTargetName)
            .Select(entry => entry with { Status = "current" })
            .ToList();
        if (entries == null || entries.Count != ApiFileNames.Length)
            return null;

        var intact = entries.All(entry =>
        {
            var path = ToolPaths.ResolvePath(toolRoot, entry.DestinationRelativePath);
            return File.Exists(path) && ComputeSha256(path) == entry.Sha256;
        });
        return intact ? entries : null;
    }

    // 内容が変わったときだけ書き込む。更新日時だけが変わって、差分や同期に出るのを避けるため。
    static ArtifactManifestEntry Store(
        ArtifactFile file,
        string targetName,
        string sourceLabel,
        string destinationDirName,
        string targetFramework,
        string? packageVersion,
        string toolRoot
    )
    {
        var destinationDir = ToolPaths.ResolvePath(toolRoot, destinationDirName);
        var destinationPath = Path.Combine(destinationDir, file.Name);
        var hash = Convert.ToHexString(SHA256.HashData(file.Content));
        var changed = !File.Exists(destinationPath) || ComputeSha256(destinationPath) != hash;

        if (changed)
        {
            Directory.CreateDirectory(destinationDir);
            File.WriteAllBytes(destinationPath, file.Content);
            File.SetLastWriteTimeUtc(destinationPath, file.LastWriteTimeUtc);
        }

        return new ArtifactManifestEntry(
            targetName,
            file.Name,
            sourceLabel,
            ToolPaths.ToRelativePath(toolRoot, destinationPath),
            targetFramework,
            packageVersion == null ? null : NuGetPackageClient.PackageId,
            packageVersion,
            hash,
            file.Content.Length,
            changed ? "updated" : "current"
        );
    }

    // ファイルの内容が同じかを判断するためのハッシュを求める。
    public static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
