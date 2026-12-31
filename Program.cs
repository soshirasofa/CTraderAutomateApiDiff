using Microsoft.Extensions.Configuration;

internal class Program
{
    static async Task<int> Main(string[] args)
    {
        var toolRoot = ToolPaths.FindToolRoot();
        var config = new ConfigurationBuilder()
            .SetBasePath(toolRoot)
            .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
            .AddJsonFile("appsettings.local.json", optional: true, reloadOnChange: false)
            .Build();

        var section = config.GetSection("ApiDiff");
        if (!section.Exists())
        {
            Console.Error.WriteLine("Missing config section: ApiDiff");
            return 1;
        }

        var outputDir = section["OutputDir"];
        if (string.IsNullOrWhiteSpace(outputDir))
        {
            Console.Error.WriteLine("Missing config: ApiDiff:OutputDir");
            return 1;
        }
        outputDir = ToolPaths.ResolvePath(toolRoot, outputDir);
        Directory.CreateDirectory(outputDir);

        try
        {
            await ArtifactUpdater.UpdateAsync(
                section.GetSection("ArtifactUpdate"),
                toolRoot,
                outputDir
            );
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Artifact update failed: {ex.Message}");
            return 1;
        }

        var targets = ReadTargets(section);
        if (targets.Count == 0)
        {
            Console.Error.WriteLine("No targets found. Set ApiDiff:Targets in appsettings.json");
            return 1;
        }

        Console.WriteLine($"OutputDir: {outputDir}");
        Console.WriteLine($"Targets: {targets.Count}");
        Console.WriteLine();

        foreach (var t in targets)
        {
            var dllPath = NormalizeToDllPath(ToolPaths.ResolvePath(toolRoot, t.DllPath));
            var xmlPath = string.IsNullOrWhiteSpace(t.XmlPath)
                ? null
                : ToolPaths.ResolvePath(toolRoot, t.XmlPath);

            var apiOut = Path.Combine(outputDir, $"api_{SafeFileName(t.Name)}.md");
            Console.WriteLine($"[API] {t.Name}");
            Console.WriteLine($"  DLL: {dllPath}");
            if (xmlPath != null)
                Console.WriteLine($"  XML: {xmlPath}");
            Console.WriteLine($"  OUT: {apiOut}");

            ApiMarkdownWriter.Write(dllPath, apiOut);
            if (xmlPath != null && File.Exists(xmlPath))
            {
                var repOut = Path.Combine(outputDir, $"doc_mismatch_{SafeFileName(t.Name)}.md");
                DocMismatchReport.Write(dllPath, xmlPath, repOut, $"{t.Name} (DLL vs XML)");
                Console.WriteLine($"  MISMATCH: {repOut}");
            }
            else if (xmlPath != null)
            {
                Console.WriteLine($"  (XML not found; skip mismatch report)");
            }

            Console.WriteLine();
        }

        // Optional: if you have exactly 2 targets, also write a small summary file
        if (targets.Count == 2)
        {
            var summary = Path.Combine(outputDir, "HOW_TO_DIFF.txt");
            File.WriteAllLines(
                summary,
                new[]
                {
                    "Diff the two API markdown files with:",
                    "",
                    "  code --diff api_<Target1>.md api_<Target2>.md",
                    "or",
                    "  git diff --no-index api_<Target1>.md api_<Target2>.md",
                }
            );
            Console.WriteLine($"Written: {summary}");
        }

        Console.WriteLine();
        Console.WriteLine("Done.");
        return 0;
    }

    // ----------------------------
    // Config model
    // ----------------------------

    sealed class Target
    {
        public string Name { get; init; } = "";
        public string DllPath { get; init; } = "";
        public string? XmlPath { get; init; }
    }

    static List<Target> ReadTargets(IConfigurationSection apiDiffSection)
    {
        var list = new List<Target>();
        var targetsSection = apiDiffSection.GetSection("Targets");
        foreach (var child in targetsSection.GetChildren())
        {
            var name = child["Name"] ?? "";
            var dll = child["DllPath"] ?? "";
            var xml = child["XmlPath"];

            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dll))
                continue;

            list.Add(
                new Target
                {
                    Name = name,
                    DllPath = dll,
                    XmlPath = xml,
                }
            );
        }
        return list;
    }

    static string SafeFileName(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            s = s.Replace(c, '_');
        return s;
    }

    static string NormalizeToDllPath(string path)
    {
        path = Path.GetFullPath(path);

        if (Directory.Exists(path))
        {
            var dll = Path.Combine(path, "cAlgo.API.dll");
            if (!File.Exists(dll))
                throw new FileNotFoundException($"cAlgo.API.dll not found in directory: {path}");
            return dll;
        }

        if (!File.Exists(path))
            throw new FileNotFoundException($"File not found: {path}");

        return path;
    }
}
