using System.Runtime.InteropServices;

// 解析対象の DLL が参照する型を解決するための DLL を集める。
internal static class ReferenceAssemblies
{
    // 対象と同じフォルダーの DLL と、.NET の標準 DLL を列挙する。
    // 対象自身は呼び出し側が先頭に加えるため、ここでは除く。
    public static IEnumerable<string> EnumerateFor(string targetPath)
    {
        var targetDir = Path.GetDirectoryName(targetPath)!;
        var siblings = Directory
            .EnumerateFiles(targetDir, "*.dll")
            .Where(path => !path.Equals(targetPath, StringComparison.OrdinalIgnoreCase));

        return siblings.Concat(
            Directory.EnumerateFiles(RuntimeEnvironment.GetRuntimeDirectory(), "*.dll")
        );
    }
}
