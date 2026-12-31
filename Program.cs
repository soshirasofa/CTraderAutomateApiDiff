using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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

            var apiDocIds = DumpPublicApiMarkdown(dllPath, apiOut);
            // ↓ ここを Roslyn 方式に
            var roslynDocIds = GetDocIdsFromDllViaRoslyn(dllPath);
            if (xmlPath != null && File.Exists(xmlPath))
            {
                var repOut = Path.Combine(outputDir, $"doc_mismatch_{SafeFileName(t.Name)}.md");
                WriteDocMismatchReport(xmlPath, roslynDocIds, repOut, $"{t.Name} (DLL vs XML)");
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

    // ----------------------------
    // API Dump (DLL -> Markdown)
    // ----------------------------

    static List<string> BuildIndex(List<Type> types)
    {
        var lines = new List<string>();

        // Namespace index
        lines.Add("## Index");
        lines.Add("");
        lines.Add("### Namespaces");
        lines.Add("");

        var namespaces = types
            .Select(t => t.Namespace ?? "(global)")
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        foreach (var ns in namespaces)
        {
            lines.Add($"- [`{ns}`](#{NsAnchorId(ns)})");
        }

        lines.Add("");
        lines.Add("### Types (by namespace)");
        lines.Add("");

        // Types by namespace
        foreach (var ns in namespaces)
        {
            lines.Add($"- `{ns}`");
            var nsTypes = types
                .Where(t => (t.Namespace ?? "(global)") == ns)
                .OrderBy(t => t.FullName, StringComparer.Ordinal)
                .ToList();

            foreach (var t in nsTypes)
            {
                // 表示名は短く（FullNameだと長いので Name を使う）
                lines.Add($"  - [`{t.Name}`](#{TypeAnchorId(t)})");
            }
        }

        return lines;
    }

    static string NsAnchorId(string ns)
    {
        // GitHub等の自動slugに依存しない、確実なid
        return "ns-" + Slug(ns);
    }

    static string TypeAnchorId(Type t)
    {
        // FullNameベースの方が同名型がいても衝突しにくい
        var full = t.FullName ?? t.Name;
        return "t-" + Slug(full);
    }

    static string Slug(string s)
    {
        // Markdown/HTML id 用に雑に正規化（英数以外は _ にする）
        // ※十分実用。衝突が気になるならハッシュ追加も可。
        var chars = s.Select(ch =>
            {
                if (char.IsLetterOrDigit(ch))
                    return char.ToLowerInvariant(ch);
                return '_';
            })
            .ToArray();

        // 連続 _ を縮める
        var compact = new List<char>(chars.Length);
        char prev = '\0';
        foreach (var c in chars)
        {
            if (c == '_' && prev == '_')
                continue;
            compact.Add(c);
            prev = c;
        }
        return new string(compact.ToArray()).Trim('_');
    }

    static HashSet<string> DumpPublicApiMarkdown(string assemblyPath, string outputPath)
    {
        var resolver = CreateResolver(assemblyPath);
        using var mlc = new MetadataLoadContext(resolver);

        var asm = mlc.LoadFromAssemblyPath(assemblyPath);

        var docIds = new HashSet<string>(StringComparer.Ordinal);

        var lines = new List<string>
        {
            $"# API Surface: {Path.GetFileName(assemblyPath)}",
            "",
            $"- **Assembly**: `{asm.FullName}`",
            $"- **Path**: `{assemblyPath}`",
            "",
        };

        var types = asm.GetTypes()
            .Where(IsPublicOrProtectedPublicType)
            .OrderBy(t => t.Namespace ?? "", StringComparer.Ordinal)
            .ThenBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();

        // --- Index (Namespaces / Types) ---
        var indexLines = BuildIndex(types);
        lines.AddRange(indexLines);
        lines.Add(""); // spacer

        foreach (
            var nsGroup in types
                .GroupBy(t => t.Namespace ?? "(global)", StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
        )
        {
            var nsId = NsAnchorId(nsGroup.Key);
            lines.Add($"<a id=\"{nsId}\"></a>");
            lines.Add($"## Namespace `{nsGroup.Key}`");
            lines.Add("");

            foreach (var t in nsGroup.OrderBy(t => t.FullName, StringComparer.Ordinal))
            {
                var tId = TypeAnchorId(t);
                lines.Add($"<a id=\"{tId}\"></a>");
                lines.Add($"### {TypeHeader(t)}{ObsoleteTag(t)}");
                lines.Add("");

                var typeDocId = DocIdForType(t);
                if (typeDocId != null)
                    docIds.Add(typeDocId);

                WriteMembers(lines, t, docIds);
                lines.Add("");
            }
        }

        File.WriteAllLines(outputPath, lines);
        return docIds;
    }

    static void WriteMembers(List<string> lines, Type t, HashSet<string> docIds)
    {
        var fields = t.GetFields(AllDeclared)
            .Where(m => m.IsPublic || m.IsFamily || m.IsFamilyOrAssembly)
            .OrderBy(m => m.Name, StringComparer.Ordinal)
            .ToList();

        var props = t.GetProperties(AllDeclared)
            .Where(IsPublicishProperty)
            .OrderBy(m => m.Name, StringComparer.Ordinal)
            .ThenBy(m => m.GetIndexParameters().Length)
            .ToList();

        var events = t.GetEvents(AllDeclared)
            .Where(IsPublicishEvent)
            .OrderBy(m => m.Name, StringComparer.Ordinal)
            .ToList();

        var ctors = t.GetConstructors(AllDeclared)
            .Where(m => m.IsPublic || m.IsFamily || m.IsFamilyOrAssembly)
            .OrderBy(m => m.GetParameters().Length)
            .ThenBy(m => ConstructorSig(m), StringComparer.Ordinal)
            .ToList();

        var methods = t.GetMethods(AllDeclared)
            .Where(m => (m.IsPublic || m.IsFamily || m.IsFamilyOrAssembly))
            .Where(m => !m.IsSpecialName)
            .OrderBy(m => m.Name, StringComparer.Ordinal)
            .ThenBy(m => MethodSig(m), StringComparer.Ordinal)
            .ToList();

        if (
            fields.Count == 0
            && props.Count == 0
            && events.Count == 0
            && ctors.Count == 0
            && methods.Count == 0
        )
        {
            lines.Add("_No public/protected members._");
            return;
        }

        if (ctors.Count > 0)
        {
            lines.Add("**Constructors**");
            foreach (var c in ctors)
            {
                var id = DocIdForCtor(c);
                if (id != null)
                    docIds.Add(id);
                lines.Add($"- `{ConstructorSig(c)}`{ObsoleteTag(c)}");
            }
            lines.Add("");
        }

        if (fields.Count > 0)
        {
            lines.Add("**Fields**");
            foreach (var f in fields)
            {
                var id = DocIdForField(f);
                if (id != null)
                    docIds.Add(id);
                lines.Add($"- `{FieldSig(f)}`{ObsoleteTag(f)}");
            }
            lines.Add("");
        }

        if (props.Count > 0)
        {
            lines.Add("**Properties**");
            foreach (var p in props)
            {
                var id = DocIdForProperty(p);
                if (id != null)
                    docIds.Add(id);
                lines.Add($"- `{PropertySig(p)}`{ObsoleteTag(p)}");
            }
            lines.Add("");
        }

        if (events.Count > 0)
        {
            lines.Add("**Events**");
            foreach (var e in events)
            {
                var id = DocIdForEvent(e);
                if (id != null)
                    docIds.Add(id);
                lines.Add($"- `{EventSig(e)}`{ObsoleteTag(e)}");
            }
            lines.Add("");
        }

        if (methods.Count > 0)
        {
            lines.Add("**Methods**");
            foreach (var m in methods)
            {
                var id = DocIdForMethod(m);
                if (id != null)
                    docIds.Add(id);
                lines.Add($"- `{MethodSig(m)}`{ObsoleteTag(m)}");
            }
            lines.Add("");
        }
    }

    // ----------------------------
    // XML Doc mismatch report
    // ----------------------------

    static void WriteDocMismatchReport(
        string xmlPath,
        HashSet<string> dllDocIds,
        string outputPath,
        string title
    )
    {
        var xmlDocIds = LoadXmlDocIds(xmlPath);

        var inXmlNotInDll = xmlDocIds
            .Except(dllDocIds)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();
        var inDllNotInXml = dllDocIds
            .Except(xmlDocIds)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        var lines = new List<string>
        {
            $"# Doc Mismatch Report: {title}",
            "",
            $"- **XML**: `{xmlPath}`",
            $"- **XML members**: {xmlDocIds.Count}",
            $"- **DLL members (docIds)**: {dllDocIds.Count}",
            "",
            "## In XML but NOT in DLL",
            "",
        };

        if (inXmlNotInDll.Count == 0)
            lines.Add("_None._");
        else
        {
            lines.Add($"Count: **{inXmlNotInDll.Count}**");
            lines.Add("");
            foreach (var id in inXmlNotInDll.Take(5000))
                lines.Add($"- `{id}`");
            if (inXmlNotInDll.Count > 5000)
                lines.Add($"- ... (truncated, total {inXmlNotInDll.Count})");
        }

        lines.Add("");
        lines.Add("## In DLL but NOT in XML");
        lines.Add("");

        if (inDllNotInXml.Count == 0)
            lines.Add("_None._");
        else
        {
            lines.Add($"Count: **{inDllNotInXml.Count}**");
            lines.Add("");
            foreach (var id in inDllNotInXml.Take(5000))
                lines.Add($"- `{id}`");
            if (inDllNotInXml.Count > 5000)
                lines.Add($"- ... (truncated, total {inDllNotInXml.Count})");
        }

        File.WriteAllLines(outputPath, lines);
    }

    static HashSet<string> LoadXmlDocIds(string xmlPath)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        var x = XDocument.Load(xmlPath);
        foreach (var m in x.Descendants("member"))
        {
            var name = (string?)m.Attribute("name");
            if (!string.IsNullOrWhiteSpace(name))
                set.Add(name.Trim());
        }
        return set;
    }

    // ----------------------------
    // Obsolete helpers
    // ----------------------------

    static string ObsoleteTag(MemberInfo mi)
    {
        try
        {
            var obs = mi.GetCustomAttributesData()
                .FirstOrDefault(a =>
                    a.AttributeType.FullName == typeof(ObsoleteAttribute).FullName
                );

            if (obs == null)
                return "";

            string? message = null;
            bool? isError = null;

            if (obs.ConstructorArguments.Count >= 1)
                message = obs.ConstructorArguments[0].Value?.ToString();
            if (
                obs.ConstructorArguments.Count >= 2
                && obs.ConstructorArguments[1].ArgumentType.FullName == typeof(bool).FullName
            )
                isError = (bool?)obs.ConstructorArguments[1].Value;

            if (!string.IsNullOrWhiteSpace(message) && isError == true)
                return $" ⚠️ **[Obsolete: ERROR]** _{EscapeMd(message)}_";
            if (!string.IsNullOrWhiteSpace(message))
                return $" ⚠️ **[Obsolete]** _{EscapeMd(message)}_";
            return $" ⚠️ **[Obsolete]**";
        }
        catch
        {
            return "";
        }
    }

    static string EscapeMd(string s) => s.Replace("\r", " ").Replace("\n", " ").Trim();

    // ----------------------------
    // DocId generation
    // ----------------------------

    static string? DocIdForType(Type t) => t.FullName == null ? null : $"T:{t.FullName}";

    static string? DocIdForField(FieldInfo f) =>
        f.DeclaringType?.FullName == null ? null : $"F:{f.DeclaringType.FullName}.{f.Name}";

    static string? DocIdForEvent(EventInfo e) =>
        e.DeclaringType?.FullName == null ? null : $"E:{e.DeclaringType.FullName}.{e.Name}";

    static string? DocIdForProperty(PropertyInfo p)
    {
        if (p.DeclaringType?.FullName == null)
            return null;
        var baseName = $"P:{p.DeclaringType.FullName}.{p.Name}";
        var idx = p.GetIndexParameters();
        if (idx.Length == 0)
            return baseName;

        var sig = string.Join(",", idx.Select(pi => XmlDocTypeName(pi.ParameterType)));
        return $"{baseName}({sig})";
    }

    static string? DocIdForCtor(ConstructorInfo c)
    {
        if (c.DeclaringType?.FullName == null)
            return null;
        var parms = c.GetParameters();
        if (parms.Length == 0)
            return $"M:{c.DeclaringType.FullName}.#ctor";
        var sig = string.Join(",", parms.Select(p => XmlDocTypeName(p.ParameterType)));
        return $"M:{c.DeclaringType.FullName}.#ctor({sig})";
    }

    static string? DocIdForMethod(MethodInfo m)
    {
        if (m.DeclaringType?.FullName == null)
            return null;

        var baseName = $"M:{m.DeclaringType.FullName}.{m.Name}";

        var parms = m.GetParameters();
        if (parms.Length == 0)
            return baseName;

        var sig = string.Join(",", parms.Select(p => XmlDocTypeName(p.ParameterType)));
        return $"{baseName}({sig})";
    }

    static string XmlDocTypeName(Type t)
    {
        if (t.IsArray)
            return XmlDocTypeName(t.GetElementType()!) + "[]";

        // XMLの member name では byref は末尾に & が入ることが多い
        if (t.IsByRef)
            return XmlDocTypeName(t.GetElementType()!) + "&";

        if (t.IsGenericType)
        {
            var def = t.GetGenericTypeDefinition();
            var name = def.FullName ?? def.Name;
            var args = string.Join(",", t.GetGenericArguments().Select(XmlDocTypeName));
            return $"{name}{{{args}}}";
        }

        return t.FullName ?? t.Name;
    }

    // ----------------------------
    // Signature formatting
    // ----------------------------

    static bool IsPublicOrProtectedPublicType(Type t)
    {
        if (t.IsPublic)
            return true;
        if (!t.IsNested)
            return false;
        return t.IsNestedPublic || t.IsNestedFamily || t.IsNestedFamORAssem;
    }

    static string TypeHeader(Type t)
    {
        var kind =
            t.IsInterface ? "interface"
            : t.IsEnum ? "enum"
            : t.IsValueType ? "struct"
            : t.IsClass ? "class"
            : "type";

        var name = FriendlyTypeName(t);

        var baseType =
            (t.BaseType != null && t.BaseType.FullName != "System.Object" && !t.IsInterface)
                ? $" : {FriendlyTypeName(t.BaseType)}"
                : "";

        var ifaces = t.GetInterfaces()
            .Select(FriendlyTypeName)
            .Distinct()
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        var ifacePart =
            ifaces.Count > 0
                ? (baseType.Length > 0 ? ", " : " : ") + string.Join(", ", ifaces)
                : "";

        return $"{kind} {name}{baseType}{ifacePart}";
    }

    static string FieldSig(FieldInfo f) =>
        $"{Modifiers(f)} {FriendlyTypeName(f.FieldType)} {f.Name}";

    static string PropertySig(PropertyInfo p)
    {
        var accessors = new List<string>();
        var get = p.GetGetMethod(nonPublic: true);
        var set = p.GetSetMethod(nonPublic: true);

        if (get != null && (get.IsPublic || get.IsFamily || get.IsFamilyOrAssembly))
            accessors.Add("get;");
        if (set != null && (set.IsPublic || set.IsFamily || set.IsFamilyOrAssembly))
            accessors.Add("set;");

        var indexParams = p.GetIndexParameters();
        var indexer =
            indexParams.Length == 0
                ? ""
                : "[" + string.Join(", ", indexParams.Select(ParameterSig)) + "]";

        return $"{Modifiers(get ?? set)} {FriendlyTypeName(p.PropertyType)} {p.Name}{indexer} {{ {string.Join(" ", accessors)} }}";
    }

    static string EventSig(EventInfo e)
    {
        var add = e.GetAddMethod(nonPublic: true);
        return $"{Modifiers(add)} {FriendlyTypeName(e.EventHandlerType!)} {e.Name}";
    }

    static string ConstructorSig(ConstructorInfo c) =>
        $"{Modifiers(c)} {c.DeclaringType!.Name}({string.Join(", ", c.GetParameters().Select(ParameterSig))})";

    static string MethodSig(MethodInfo m)
    {
        var generic = m.IsGenericMethodDefinition
            ? "<" + string.Join(", ", m.GetGenericArguments().Select(a => a.Name)) + ">"
            : "";

        var parameters = string.Join(", ", m.GetParameters().Select(ParameterSig));
        return $"{Modifiers(m)} {FriendlyTypeName(m.ReturnType)} {m.Name}{generic}({parameters})";
    }

    static string ParameterSig(ParameterInfo p)
    {
        var prefix =
            p.IsOut ? "out "
            : p.ParameterType.IsByRef ? "ref "
            : "";

        var type = p.ParameterType.IsByRef ? p.ParameterType.GetElementType()! : p.ParameterType;
        var opt = p.IsOptional ? " = optional" : "";
        return $"{prefix}{FriendlyTypeName(type)} {p.Name}{opt}";
    }

    static bool IsPublicishProperty(PropertyInfo p)
    {
        var get = p.GetGetMethod(nonPublic: true);
        var set = p.GetSetMethod(nonPublic: true);
        return (get != null && (get.IsPublic || get.IsFamily || get.IsFamilyOrAssembly))
            || (set != null && (set.IsPublic || set.IsFamily || set.IsFamilyOrAssembly));
    }

    static bool IsPublicishEvent(EventInfo e)
    {
        var add = e.GetAddMethod(nonPublic: true);
        return add != null && (add.IsPublic || add.IsFamily || add.IsFamilyOrAssembly);
    }

    static string Modifiers(MethodBase? m)
    {
        if (m == null)
            return "public";

        var mods = new List<string>();

        if (m.IsPublic)
            mods.Add("public");
        else if (m.IsFamily)
            mods.Add("protected");
        else if (m.IsFamilyOrAssembly)
            mods.Add("protected internal");
        else
            mods.Add("nonpublic");

        if (m.IsStatic)
            mods.Add("static");
        if (m.IsAbstract)
            mods.Add("abstract");
        if (m.IsVirtual && !m.IsAbstract)
            mods.Add("virtual");

        return string.Join(" ", mods);
    }

    static string Modifiers(FieldInfo f)
    {
        var mods = new List<string>();

        if (f.IsPublic)
            mods.Add("public");
        else if (f.IsFamily)
            mods.Add("protected");
        else if (f.IsFamilyOrAssembly)
            mods.Add("protected internal");
        else
            mods.Add("nonpublic");

        if (f.IsStatic)
            mods.Add("static");
        if (f.IsInitOnly)
            mods.Add("readonly");
        if (f.IsLiteral)
            mods.Add("const");

        return string.Join(" ", mods);
    }

    static readonly BindingFlags AllDeclared =
        BindingFlags.Instance
        | BindingFlags.Static
        | BindingFlags.Public
        | BindingFlags.NonPublic
        | BindingFlags.DeclaredOnly;

    static string FriendlyTypeName(Type t)
    {
        if (t.IsGenericParameter)
            return t.Name;

        if (t.IsByRef)
            return FriendlyTypeName(t.GetElementType()!) + "&";

        if (t.IsArray)
            return FriendlyTypeName(t.GetElementType()!) + "[]";

        if (t.IsGenericType && t.GetGenericTypeDefinition().FullName == "System.Nullable`1")
            return FriendlyTypeName(t.GetGenericArguments()[0]) + "?";

        if (t.IsGenericType)
        {
            var name = t.FullName ?? t.Name;
            var tick = name.IndexOf('`');
            if (tick >= 0)
                name = name.Substring(0, tick);

            var args = t.GetGenericArguments().Select(FriendlyTypeName);
            return $"{name}<{string.Join(", ", args)}>";
        }

        return t.FullName ?? t.Name;
    }

    static MetadataAssemblyResolver CreateResolver(string targetAssemblyPath)
    {
        var targetDir = Path.GetDirectoryName(targetAssemblyPath)!;
        var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;

        var paths = new List<string> { targetAssemblyPath };

        foreach (var f in Directory.EnumerateFiles(targetDir, "*.dll"))
            paths.Add(f);

        foreach (var f in Directory.EnumerateFiles(runtimeDir, "*.dll"))
            paths.Add(f);

        return new PathAssemblyResolver(paths);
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

    static HashSet<string> GetDocIdsFromDllViaRoslyn(string dllPath)
    {
        dllPath = Path.GetFullPath(dllPath);
        var dir = Path.GetDirectoryName(dllPath)!;

        // ★ targetRef は “必ずこれ” を使う（Displayで探さない）
        var targetRef = MetadataReference.CreateFromFile(dllPath);

        var references = new List<MetadataReference> { targetRef };

        // 同フォルダのDLL
        foreach (var f in Directory.EnumerateFiles(dir, "*.dll"))
        {
            if (Path.GetFullPath(f).Equals(dllPath, StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                references.Add(MetadataReference.CreateFromFile(f));
            }
            catch
            { /* ignore */
            }
        }

        // ランタイム DLL
        var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        foreach (var f in Directory.EnumerateFiles(runtimeDir, "*.dll"))
        {
            try
            {
                references.Add(MetadataReference.CreateFromFile(f));
            }
            catch
            { /* ignore */
            }
        }

        var comp = CSharpCompilation.Create(
            assemblyName: "ApiDocIdReader",
            syntaxTrees: Array.Empty<SyntaxTree>(),
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

        // 参照から AssemblySymbol を取得（Moduleの場合も考慮）
        var sym = comp.GetAssemblyOrModuleSymbol(targetRef);

        IAssemblySymbol? asmSym = sym switch
        {
            IAssemblySymbol a => a,
            IModuleSymbol m => m.ContainingAssembly,
            _ => null,
        };

        if (asmSym == null)
        {
            // ヒントを出す：参照が解決できてるか診断
            var diags = comp.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Take(30)
                .Select(d => d.ToString())
                .ToArray();

            var hint =
                diags.Length > 0
                    ? "Roslyn diagnostics (first errors):\n" + string.Join("\n", diags)
                    : "No Roslyn diagnostics.";

            throw new InvalidOperationException(
                "Failed to load assembly symbol via Roslyn.\n" + $"DLL: {dllPath}\n" + hint
            );
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        WalkNamespace(asmSym.GlobalNamespace, ids);
        return ids;

        static void WalkNamespace(INamespaceSymbol ns, HashSet<string> ids)
        {
            foreach (var nestedNs in ns.GetNamespaceMembers())
                WalkNamespace(nestedNs, ids);

            foreach (var t in ns.GetTypeMembers())
                WalkType(t, ids);
        }

        static void WalkType(INamedTypeSymbol t, HashSet<string> ids)
        {
            if (!IsPublicSurface(t))
                return;

            AddId(t, ids);

            foreach (var m in t.GetMembers())
            {
                // enum value__ などを除外
                if (m.IsImplicitlyDeclared)
                    continue;

                // accessor除外
                if (
                    m is IMethodSymbol ms
                    && ms.MethodKind
                        is MethodKind.PropertyGet
                            or MethodKind.PropertySet
                            or MethodKind.EventAdd
                            or MethodKind.EventRemove
                )
                    continue;

                if (!IsPublicSurface(m))
                    continue;
                AddId(m, ids);
            }

            foreach (var nt in t.GetTypeMembers())
                WalkType(nt, ids);
        }

        static void AddId(ISymbol sym, HashSet<string> ids)
        {
            // CreateDeclarationId は戻り値の型（~System.Boolean など）を付けるため XML の ID と一致しない。
            // XML ドキュメントと同じ形式の ID を返す GetDocumentationCommentId を使う。
            var id = sym.GetDocumentationCommentId();
            if (!string.IsNullOrWhiteSpace(id))
                ids.Add(id!);
        }

        static bool IsPublicSurface(ISymbol sym) =>
            sym.DeclaredAccessibility
                is Accessibility.Public
                    or Accessibility.Protected
                    or Accessibility.ProtectedOrInternal;
    }
}
