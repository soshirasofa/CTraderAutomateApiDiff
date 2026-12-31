using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

// DLL の公開 API と XML ドキュメントの食い違いを報告する。
internal static class DocMismatchReport
{
    const int MaxIdsPerSection = 5000;

    // DLL の公開 API と XML ドキュメントの項目を突き合わせ、片方にしかないものを書き出す。
    public static void Write(string dllPath, string xmlPath, string outputPath, string title)
    {
        var dllDocIds = LoadDllDocIds(dllPath);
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

        AppendIds(lines, inXmlNotInDll);
        lines.Add("");
        lines.Add("## In DLL but NOT in XML");
        lines.Add("");
        AppendIds(lines, inDllNotInXml);

        File.WriteAllLines(outputPath, lines);
    }

    // ID の一覧を 1 節分書き出す。件数が極端に多いとレポートを開きにくいため、上限で打ち切る。
    static void AppendIds(List<string> lines, List<string> ids)
    {
        if (ids.Count == 0)
        {
            lines.Add("_None._");
            return;
        }

        lines.Add($"Count: **{ids.Count}**");
        lines.Add("");
        foreach (var id in ids.Take(MaxIdsPerSection))
            lines.Add($"- `{id}`");
        if (ids.Count > MaxIdsPerSection)
            lines.Add($"- ... (truncated, total {ids.Count})");
    }

    // XML ドキュメントから member の ID だけを集める。約 14 MB あるため、全体をメモリーに展開せず順に読む。
    static HashSet<string> LoadXmlDocIds(string xmlPath)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        using var reader = XmlReader.Create(xmlPath);
        while (reader.ReadToFollowing("member"))
        {
            var name = reader.GetAttribute("name");
            if (!string.IsNullOrWhiteSpace(name))
                set.Add(name.Trim());
        }
        return set;
    }

    // DLL の公開 API の ID を Roslyn で集める。XML ドキュメントの ID を作ったコンパイラーと同じ規則にそろえるため。
    static HashSet<string> LoadDllDocIds(string dllPath)
    {
        var targetRef = MetadataReference.CreateFromFile(dllPath);
        var references = new List<MetadataReference> { targetRef };
        foreach (var path in ReferenceAssemblies.EnumerateFor(dllPath))
            references.Add(MetadataReference.CreateFromFile(path));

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
