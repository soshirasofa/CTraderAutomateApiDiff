using System.Text.Json;
using System.Text.Json.Serialization;

internal sealed record ArtifactManifest(
    string Tool,
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyList<ArtifactManifestEntry> Artifacts,
    IReadOnlyDictionary<string, string>? ReportFingerprints = null
)
{
    const string FileName = "artifact-manifest.json";
    const string ToolName = "ctrader-automate-api-diff";

    // 前回の実行結果を読む。更新の有無と、レポートを作り直す必要があるかを判断するため。
    // 壊れていても作り直せば済むので、読めないときは前回の記録がないものとして扱う。
    public static ArtifactManifest? TryLoad(string outputDir)
    {
        var path = Path.Combine(outputDir, FileName);
        if (!File.Exists(path))
            return null;

        try
        {
            return JsonSerializer.Deserialize(
                File.ReadAllText(path),
                ManifestJsonContext.Default.ArtifactManifest
            );
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // 取得元、バージョン、ハッシュと、レポートの指紋を記録する。
    public static string Save(
        string outputDir,
        IReadOnlyList<ArtifactManifestEntry> artifacts,
        IReadOnlyDictionary<string, string> reportFingerprints
    )
    {
        var path = Path.Combine(outputDir, FileName);
        var manifest = new ArtifactManifest(
            ToolName,
            DateTimeOffset.UtcNow,
            artifacts,
            reportFingerprints
        );
        File.WriteAllText(
            path,
            JsonSerializer.Serialize(manifest, ManifestJsonContext.Default.ArtifactManifest)
        );
        return path;
    }
}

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

// Native AOT では実行時のリフレクションに頼れないため、JSON の変換コードをビルド時に生成する。
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(ArtifactManifest))]
internal sealed partial class ManifestJsonContext : JsonSerializerContext;
