using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;

// DLL の公開 API を Markdown の一覧にする。
[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = InspectedDllOnly)]
[UnconditionalSuppressMessage("Trimming", "IL2065", Justification = InspectedDllOnly)]
[UnconditionalSuppressMessage("Trimming", "IL2070", Justification = InspectedDllOnly)]
[UnconditionalSuppressMessage("Trimming", "IL2075", Justification = InspectedDllOnly)]
internal static class ApiMarkdownWriter
{
    const string InspectedDllOnly =
        "Only inspects types in an external DLL via MetadataLoadContext, which trimming does not affect.";

    static readonly BindingFlags AllDeclared =
        BindingFlags.Instance
        | BindingFlags.Static
        | BindingFlags.Public
        | BindingFlags.NonPublic
        | BindingFlags.DeclaredOnly;

    // DLL の公開 API を Markdown の一覧にする。2 つの DLL の一覧を行単位で比較できるよう、並び順を固定する。
    public static void Write(string assemblyPath, string outputPath)
    {
        var resolver = new PathAssemblyResolver([
            assemblyPath,
            .. ReferenceAssemblies.EnumerateFor(assemblyPath),
        ]);
        using var mlc = new MetadataLoadContext(resolver);

        var asm = mlc.LoadFromAssemblyPath(assemblyPath);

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

                WriteMembers(lines, t);
                lines.Add("");
            }
        }

        File.WriteAllLines(outputPath, lines);
    }

    // 目次を作る。型が多く、本文だけでは目的の型を探しにくいため。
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

    // 名前空間の見出しに付ける id を作る。Markdown ビューアーごとの自動 slug の違いに依存しないため。
    static string NsAnchorId(string ns)
    {
        // GitHub等の自動slugに依存しない、確実なid
        return "ns-" + Slug(ns);
    }

    // 型の見出しに付ける id を作る。同名の型が別の名前空間にあっても衝突しないよう、FullName を使う。
    static string TypeAnchorId(Type t)
    {
        // FullNameベースの方が同名型がいても衝突しにくい
        var full = t.FullName ?? t.Name;
        return "t-" + Slug(full);
    }

    // 文字列を id に使える形へ正規化する。英数字以外は _ にまとめる。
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

    // 1 つの型のメンバーを、種類ごとに名前順で書き出す。
    static void WriteMembers(List<string> lines, Type t)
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
                lines.Add($"- `{ConstructorSig(c)}`{ObsoleteTag(c)}");
            }
            lines.Add("");
        }

        if (fields.Count > 0)
        {
            lines.Add("**Fields**");
            foreach (var f in fields)
            {
                lines.Add($"- `{FieldSig(f)}`{ObsoleteTag(f)}");
            }
            lines.Add("");
        }

        if (props.Count > 0)
        {
            lines.Add("**Properties**");
            foreach (var p in props)
            {
                lines.Add($"- `{PropertySig(p)}`{ObsoleteTag(p)}");
            }
            lines.Add("");
        }

        if (events.Count > 0)
        {
            lines.Add("**Events**");
            foreach (var e in events)
            {
                lines.Add($"- `{EventSig(e)}`{ObsoleteTag(e)}");
            }
            lines.Add("");
        }

        if (methods.Count > 0)
        {
            lines.Add("**Methods**");
            foreach (var m in methods)
            {
                lines.Add($"- `{MethodSig(m)}`{ObsoleteTag(m)}");
            }
            lines.Add("");
        }
    }

    // Obsolete 属性が付いた API に印を付ける。使用をやめるべき API の増減も差分で分かるようにするため。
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

    // 1 行の箇条書きに収めるため、改行を取り除く。
    static string EscapeMd(string s) => s.Replace("\r", " ").Replace("\n", " ").Trim();

    // 利用者から見える型かを判定する。internal な型は比較の対象にしないため。
    static bool IsPublicOrProtectedPublicType(Type t)
    {
        if (t.IsPublic)
            return true;
        if (!t.IsNested)
            return false;
        return t.IsNestedPublic || t.IsNestedFamily || t.IsNestedFamORAssem;
    }

    // 型の種類、名前、基底型、インターフェースを 1 行にまとめる。継承関係の変更も差分に出すため。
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

    // フィールドを C# 風の 1 行にする。enum や定数は、値の変更も差分に出るように値まで書く。
    static string FieldSig(FieldInfo f) =>
        $"{Modifiers(f)} {FriendlyTypeName(f.FieldType)} {f.Name}"
        + (f.IsLiteral ? $" = {FormatConstant(f.GetRawConstantValue())}" : "");

    // プロパティを C# 風の 1 行にする。利用者から見える accessor だけを出す。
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

    // イベントを C# 風の 1 行にする。
    static string EventSig(EventInfo e)
    {
        var add = e.GetAddMethod(nonPublic: true);
        return $"{Modifiers(add)} {FriendlyTypeName(e.EventHandlerType!)} {e.Name}";
    }

    // コンストラクターを C# 風の 1 行にする。
    static string ConstructorSig(ConstructorInfo c) =>
        $"{Modifiers(c)} {c.DeclaringType!.Name}({string.Join(", ", c.GetParameters().Select(ParameterSig))})";

    // メソッドを C# 風の 1 行にする。
    static string MethodSig(MethodInfo m)
    {
        var generic = m.IsGenericMethodDefinition
            ? "<" + string.Join(", ", m.GetGenericArguments().Select(a => a.Name)) + ">"
            : "";

        var parameters = string.Join(", ", m.GetParameters().Select(ParameterSig));
        return $"{Modifiers(m)} {FriendlyTypeName(m.ReturnType)} {m.Name}{generic}({parameters})";
    }

    // 引数を C# 風に書く。
    static string ParameterSig(ParameterInfo p)
    {
        var prefix =
            p.IsOut ? "out "
            : p.ParameterType.IsByRef ? "ref "
            : "";

        var type = p.ParameterType.IsByRef ? p.ParameterType.GetElementType()! : p.ParameterType;
        var opt = p.IsOptional ? $" = {DefaultValue(p, type)}" : "";
        return $"{prefix}{FriendlyTypeName(type)} {p.Name}{opt}";
    }

    // 省略できる引数の既定値を文字列にする。enum は数値ではなく、利用者が書く名前で表す。
    static string DefaultValue(ParameterInfo p, Type type)
    {
        if (!p.HasDefaultValue)
            return "optional";

        var value = p.RawDefaultValue;
        if (value == null)
            return type.IsValueType && !IsNullable(type) ? "default" : "null";

        var enumType = IsNullable(type) ? type.GetGenericArguments()[0] : type;
        if (enumType.IsEnum)
        {
            var name = enumType
                .GetFields(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(f => Equals(f.GetRawConstantValue(), value))
                ?.Name;
            if (name != null)
                return $"{FriendlyTypeName(enumType)}.{name}";
        }

        return FormatConstant(value);
    }

    // 定数を C# の書き方に近い文字列にする。実行環境の言語設定で小数点などが変わらないようにする。
    static string FormatConstant(object? value) =>
        value switch
        {
            null => "null",
            bool b => b ? "true" : "false",
            string text => $"\"{EscapeMd(text)}\"",
            char c => $"'{c}'",
            IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "",
        };

    // Nullable<T> かを判定する。
    static bool IsNullable(Type t) =>
        t.IsGenericType && t.GetGenericTypeDefinition().FullName == "System.Nullable`1";

    // 利用者から見える accessor が 1 つでもあるプロパティかを判定する。
    static bool IsPublicishProperty(PropertyInfo p)
    {
        var get = p.GetGetMethod(nonPublic: true);
        var set = p.GetSetMethod(nonPublic: true);
        return (get != null && (get.IsPublic || get.IsFamily || get.IsFamilyOrAssembly))
            || (set != null && (set.IsPublic || set.IsFamily || set.IsFamilyOrAssembly));
    }

    // 利用者から見えるイベントかを判定する。
    static bool IsPublicishEvent(EventInfo e)
    {
        var add = e.GetAddMethod(nonPublic: true);
        return add != null && (add.IsPublic || add.IsFamily || add.IsFamilyOrAssembly);
    }

    // メソッドの修飾子を並べる。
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

        // IL の virtual には、override と、インターフェースを実装しただけの通常のメソッドも含まれる。
        // C# の宣言と同じ区別になるよう、NewSlot と Final で見分ける。
        var isOverride = m.IsVirtual && (m.Attributes & MethodAttributes.NewSlot) == 0;
        if (isOverride)
            mods.Add(m.IsFinal ? "sealed override" : "override");
        else if (m.IsVirtual && !m.IsAbstract && !m.IsFinal)
            mods.Add("virtual");

        return string.Join(" ", mods);
    }

    // フィールドの修飾子を並べる。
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

    // 型名を C# に近い表記にする。反射の表記のままでは、ジェネリック型が読みにくいため。
    static string FriendlyTypeName(Type t)
    {
        if (t.IsGenericParameter)
            return t.Name;

        if (t.IsByRef)
            return FriendlyTypeName(t.GetElementType()!) + "&";

        if (t.IsArray)
            return FriendlyTypeName(t.GetElementType()!) + "[]";

        if (IsNullable(t))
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
}
