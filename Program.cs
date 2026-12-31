using ConsoleAppFramework;
using Microsoft.Extensions.Configuration;

await ConsoleApp.RunAsync(args, ApiDiffCommand.RunAsync);

internal static class ApiDiffCommand
{
    // ファイルの更新、レポートの作成、結果の記録を順に行う。
    /// <summary>Compare the local cTrader Automate API with the NuGet package and write reports.</summary>
    /// <param name="skipUpdate">Use the files in local/ and nuget/ without checking for updates.</param>
    /// <param name="force">Regenerate the reports even if nothing has changed.</param>
    public static async Task<int> RunAsync(bool skipUpdate = false, bool force = false)
    {
        try
        {
            var toolRoot = ToolPaths.FindToolRoot();
            var section = LoadSettings(toolRoot);
            var outputDir = ToolPaths.ResolvePath(toolRoot, section["OutputDir"] ?? "");
            var targets = ReadTargets(section, toolRoot);
            Directory.CreateDirectory(outputDir);

            var previous = ArtifactManifest.TryLoad(outputDir);
            var artifacts = skipUpdate
                ? previous?.Artifacts ?? []
                : await ArtifactUpdater.UpdateAsync(
                    section.GetSection("ArtifactUpdate"),
                    toolRoot,
                    previous
                );

            Console.WriteLine($"OutputDir: {outputDir}");
            Console.WriteLine($"Targets: {targets.Count}");
            Console.WriteLine();

            // 対象どうしは独立しているので並列に処理し、表示だけを設定の順にそろえる。
            var results = await Task.WhenAll(
                targets.Select(target =>
                    Task.Run(() =>
                        ReportGenerator.Generate(
                            target,
                            outputDir,
                            previous?.ReportFingerprints?.GetValueOrDefault(target.Name),
                            force
                        )
                    )
                )
            );
            foreach (var result in results)
                Console.WriteLine(result.Log);

            if (targets.Count == 2)
                WriteHowToDiff(outputDir);

            // 途中で失敗した結果を「作成済み」と扱わないよう、すべて終わってから記録する。
            var manifestPath = ArtifactManifest.Save(
                outputDir,
                artifacts,
                results.ToDictionary(r => r.Name, r => r.Fingerprint)
            );
            Console.WriteLine($"Written: {manifestPath}");
            Console.WriteLine("Done.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed: {ex.Message}");
            return 1;
        }
    }

    // 共通の設定に、PC ごとの設定を重ねて読む。
    static IConfigurationSection LoadSettings(string toolRoot) =>
        new ConfigurationBuilder()
            .SetBasePath(toolRoot)
            .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
            .AddJsonFile("appsettings.local.json", optional: true, reloadOnChange: false)
            .Build()
            .GetRequiredSection("ApiDiff");

    // 比較する対象を設定から読む。名前か DLL のない項目は対象にできないため飛ばす。
    static List<ReportTarget> ReadTargets(IConfigurationSection section, string toolRoot)
    {
        var targets = section
            .GetSection("Targets")
            .GetChildren()
            .Where(t =>
                !string.IsNullOrWhiteSpace(t["Name"]) && !string.IsNullOrWhiteSpace(t["DllPath"])
            )
            .Select(t => new ReportTarget(
                t["Name"]!,
                ToolPaths.ResolvePath(toolRoot, t["DllPath"]!),
                string.IsNullOrWhiteSpace(t["XmlPath"])
                    ? null
                    : ToolPaths.ResolvePath(toolRoot, t["XmlPath"]!)
            ))
            .ToList();
        if (targets.Count == 0)
            throw new InvalidOperationException(
                "No targets found. Set ApiDiff:Targets in appsettings.json."
            );
        return targets;
    }

    // 2 つの一覧を比べるコマンドを残す。出力フォルダーだけを見ても次の手順が分かるようにするため。
    static void WriteHowToDiff(string outputDir)
    {
        File.WriteAllLines(
            Path.Combine(outputDir, "HOW_TO_DIFF.txt"),
            [
                "Diff the two API markdown files with:",
                "",
                "  code --diff api_<Target1>.md api_<Target2>.md",
                "or",
                "  git diff --no-index api_<Target1>.md api_<Target2>.md",
            ]
        );
    }
}
