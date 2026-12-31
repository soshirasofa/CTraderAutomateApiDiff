using System.IO.Compression;
using System.Text.Json;

// NuGet.org から cTrader.Automate の最新版を調べ、必要なファイルを取り出す。
internal sealed class NuGetPackageClient : IDisposable
{
    public const string PackageId = "cTrader.Automate";
    public const string TargetFramework = "net6.0";
    const string BaseUrl = "https://api.nuget.org/v3-flatcontainer/ctrader.automate";

    static readonly TimeSpan VersionTimeout = TimeSpan.FromSeconds(10);
    static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(2);

    readonly HttpClient http = new() { Timeout = Timeout.InfiniteTimeSpan };

    // 最新の安定版の番号だけを調べる。更新がない日に dotnet restore を待たずに済ませるため。
    public async Task<string> GetLatestStableVersionAsync()
    {
        using var timeout = new CancellationTokenSource(VersionTimeout);
        await using var stream = await http.GetStreamAsync($"{BaseUrl}/index.json", timeout.Token);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);

        // プレリリース版は 1.0.0-beta のように - を含むため、Version として解釈できず除かれる。
        return doc.RootElement.GetProperty("versions")
                .EnumerateArray()
                .Select(v => v.GetString()!)
                .Where(v => Version.TryParse(v, out _))
                .MaxBy(Version.Parse)
            ?? throw new InvalidDataException($"No stable version of {PackageId} was found.");
    }

    // パッケージを取得し、比較に使う lib/net6.0 のファイルだけをメモリーに取り出す。
    public async Task<IReadOnlyList<ArtifactFile>> DownloadAsync(
        string version,
        IReadOnlyList<string> fileNames
    )
    {
        using var timeout = new CancellationTokenSource(DownloadTimeout);
        var package = await http.GetByteArrayAsync(
            $"{BaseUrl}/{version}/ctrader.automate.{version}.nupkg",
            timeout.Token
        );
        using var archive = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);

        var files = new List<ArtifactFile>();
        foreach (var fileName in fileNames)
        {
            var entryName = $"lib/{TargetFramework}/{fileName}";
            var entry =
                archive.GetEntry(entryName)
                ?? throw new InvalidDataException(
                    $"{entryName} was not found in {PackageId} {version}."
                );

            using var content = new MemoryStream();
            using (var source = entry.Open())
                source.CopyTo(content);
            files.Add(
                new ArtifactFile(fileName, content.ToArray(), entry.LastWriteTime.UtcDateTime)
            );
        }
        return files;
    }

    public void Dispose() => http.Dispose();
}
