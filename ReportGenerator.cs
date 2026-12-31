using System.Security.Cryptography;
using System.Text;

internal sealed record ReportTarget(string Name, string DllPath, string? XmlPath);

internal sealed record ReportResult(string Name, string Fingerprint, string Log);

// 1 つの対象について、API 一覧と不一致レポートを作る。
internal static class ReportGenerator
{
    // 入力もツールも前回と同じなら、時間のかかる解析を省く。
    // 複数の対象を並列に処理しても表示が混ざらないよう、ログは文字列で返す。
    public static ReportResult Generate(
        ReportTarget target,
        string outputDir,
        string? previousFingerprint,
        bool force
    )
    {
        var xmlPath = File.Exists(target.XmlPath) ? target.XmlPath : null;
        var safeName = SafeFileName(target.Name);
        var apiOut = Path.Combine(outputDir, $"api_{safeName}.md");
        var mismatchOut = Path.Combine(outputDir, $"doc_mismatch_{safeName}.md");
        var fingerprint = ComputeFingerprint(target.DllPath, xmlPath);

        var log = new StringBuilder();
        log.AppendLine($"[API] {target.Name}");
        log.AppendLine($"  DLL: {target.DllPath}");
        if (target.XmlPath != null)
            log.AppendLine($"  XML: {target.XmlPath}");

        var upToDate =
            !force
            && fingerprint == previousFingerprint
            && File.Exists(apiOut)
            && (xmlPath == null || File.Exists(mismatchOut));
        if (!upToDate)
        {
            ApiMarkdownWriter.Write(target.DllPath, apiOut);
            if (xmlPath != null)
                DocMismatchReport.Write(
                    target.DllPath,
                    xmlPath,
                    mismatchOut,
                    $"{target.Name} (DLL vs XML)"
                );
        }

        log.AppendLine($"  OUT: {apiOut}");
        if (xmlPath != null)
            log.AppendLine($"  MISMATCH: {mismatchOut}");
        else if (target.XmlPath != null)
            log.AppendLine("  (XML not found; skip mismatch report)");
        log.AppendLine(upToDate ? "  STATUS: up to date" : "  STATUS: generated");

        return new ReportResult(target.Name, fingerprint, log.ToString());
    }

    // レポートの内容を決める要素をまとめたハッシュを求める。
    // ツール自身の識別子を含め、出力の形式を変えたときも自動で作り直されるようにする。
    static string ComputeFingerprint(string dllPath, string? xmlPath)
    {
        var parts = string.Join(
            '\n',
            typeof(ReportGenerator).Module.ModuleVersionId,
            dllPath,
            ArtifactUpdater.ComputeSha256(dllPath),
            xmlPath,
            xmlPath == null ? "" : ArtifactUpdater.ComputeSha256(xmlPath)
        );
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(parts)));
    }

    // 設定の名前をファイル名に使えるようにする。
    static string SafeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name;
    }
}
