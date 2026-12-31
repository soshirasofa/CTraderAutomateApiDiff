// ツールのフォルダーを基準に、設定に書かれたパスを扱う。
internal static class ToolPaths
{
    const string AppSettingsFileName = "appsettings.json";
    const string ProjectFileName = "CTraderAutomateApiDiff.csproj";

    // 実行ファイルの場所から上へたどり、ツールのフォルダーを探す。
    // bin/ と artifacts/ のどちらから起動しても、同じ設定と出力先を使うため。
    public static string FindToolRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null)
        {
            var settingsPath = Path.Combine(current.FullName, AppSettingsFileName);
            var projectPath = Path.Combine(current.FullName, ProjectFileName);
            if (File.Exists(settingsPath) && File.Exists(projectPath))
                return current.FullName;

            current = current.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate tool root. Expected a parent directory containing {AppSettingsFileName} and {ProjectFileName}."
        );
    }

    // 相対パスをツールのフォルダー基準で解決する。起動した場所によって結果が変わらないようにする。
    public static string ResolvePath(string baseDir, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Path must not be empty.", nameof(path));

        var expanded = Environment.ExpandEnvironmentVariables(path);
        return Path.GetFullPath(
            Path.IsPathRooted(expanded) ? expanded : Path.Combine(baseDir, expanded)
        );
    }

    // manifest に PC 固有の絶対パスを残さないよう、相対パスにする。
    public static string ToRelativePath(string baseDir, string path)
    {
        return Path.GetRelativePath(baseDir, path).Replace('\\', '/');
    }
}
