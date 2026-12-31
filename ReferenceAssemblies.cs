// 解析対象の DLL が参照する型を解決するための DLL を集める。
internal static class ReferenceAssemblies
{
    static readonly Lazy<string> RuntimeDirectory = new(FindRuntimeDirectory);

    // 対象と同じフォルダーの DLL と、.NET の標準 DLL を列挙する。
    // 対象自身は呼び出し側が先頭に加えるため、ここでは除く。
    public static IEnumerable<string> EnumerateFor(string targetPath)
    {
        var targetDir = Path.GetDirectoryName(targetPath)!;
        var siblings = Directory
            .EnumerateFiles(targetDir, "*.dll")
            .Where(path => !path.Equals(targetPath, StringComparison.OrdinalIgnoreCase));

        return siblings.Concat(Directory.EnumerateFiles(RuntimeDirectory.Value, "*.dll"));
    }

    // PC に入っている .NET の標準 DLL のフォルダーを探す。
    // Native AOT の exe は自分用の標準 DLL を持たず、実行中のランタイムの場所を取得できないため。
    static string FindRuntimeDirectory()
    {
        var candidates = EnumerateDotNetRoots()
            .Select(root => Path.Combine(root, "shared", "Microsoft.NETCore.App"))
            .Where(Directory.Exists)
            .SelectMany(Directory.EnumerateDirectories)
            .Select(path => (Path: path, Version: ParseVersion(Path.GetFileName(path))))
            .Where(x => x.Version != null)
            .ToList();

        // 標準の型の構成をそろえるため、このツールと同じメジャーバージョンを優先する。
        var best = candidates
            .OrderByDescending(x => x.Version!.Major == Environment.Version.Major)
            .ThenByDescending(x => x.Version)
            .FirstOrDefault();
        return best.Path
            ?? throw new DirectoryNotFoundException(
                "The .NET runtime was not found. Install .NET or set DOTNET_ROOT."
            );
    }

    // .NET のインストール先になりうる場所を、優先度の高い順に挙げる。
    static IEnumerable<string> EnumerateDotNetRoots()
    {
        var configured = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrWhiteSpace(configured))
            yield return configured;

        if (OperatingSystem.IsWindows())
        {
            yield return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "dotnet"
            );
        }
        else
        {
            yield return "/usr/share/dotnet";
            yield return "/usr/lib/dotnet";
            yield return "/usr/local/share/dotnet";
        }
    }

    // フォルダー名をバージョンとして読む。プレリリース版は対象にしない。
    static Version? ParseVersion(string name) =>
        Version.TryParse(name, out var version) ? version : null;
}
