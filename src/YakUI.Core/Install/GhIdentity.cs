using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;

namespace YakUI.Core.Install;

/// <summary>
/// Имена и вкладки Grasshopper без загрузки и без выполнения кода плагина (FR-57c; подход — как в RIR_PluginManager 1.21.0):
/// вкладка <c>.ghuser</c> из архива GH_IO (без GH_IO.dll), вкладки компонентов <c>.gha</c> из IL конструкторов,
/// имя сборки из <c>GH_AssemblyInfo.Name</c> (строка-литерал) или <c>AssemblyTitle</c>.
/// </summary>
public static partial class GhIdentity
{
    // В конце имени: разделитель (пробел, «_», «-», «.») или «v», затем цифра — и всё до конца.
    // «Bison_v0.90x» → «Bison», «Bowerbird 2.8.0» → «Bowerbird», «ladybug 0.0.69» → «ladybug»; цифры внутри слова не трогаются.
    [GeneratedRegex(@"^(?<name>.*?[^\s_\-\.])(?:[\s_\-\.]+[vV]?|[\s_\-\.]*[vV])\d[\w\.\-\s()]*$")]
    private static partial Regex VersionTail();

    // Служебное слово в конце (FR-57c): Components, Component, Grasshopper, GH — через «-», «_», пробел или «.» либо слитно.
    [GeneratedRegex(@"^(?<name>.*?)[\s_\-\.]?(?:Components|Component|Grasshopper|GH)$", RegexOptions.IgnoreCase)]
    private static partial Regex ServiceTail();

    /// <summary>Без версии в конце; если ничего не остаётся — как было.</summary>
    public static string StripVersion(string name)
    {
        var m = VersionTail().Match(name.Trim());
        var result = m.Success ? m.Groups["name"].Value.Trim() : name.Trim();
        return result.Length >= 2 ? result : name.Trim();
    }

    /// <summary>Без служебного слова в конце: <c>LadybugGrasshopper</c> → «Ladybug», <c>Owl.GH</c> → «Owl»; ничего не остаётся — как было.</summary>
    public static string StripServiceWord(string name)
    {
        // 0.4.17 (FR-57c): между разделителями служебные слова убираются и в середине («ladybug_grasshopper_dotnet» → «ladybug»).
        var inner = ServiceInside().Replace(name.Trim(), "").Trim(' ', '_', '-', '.');
        if (inner.Length == 0)
            return name.Trim();
        var m = ServiceTail().Match(inner);
        var result = m.Success ? m.Groups["name"].Value.Trim(' ', '_', '-', '.') : inner;
        return result.Length > 0 ? result : inner;
    }

    // Отдельное слово после разделителя; «net» и «dotnet» слитно не трогаются («Magnet»). «.NET» с точкой — тоже слово.
    [GeneratedRegex(@"[\s_\-\.]+(?:Components|Component|Grasshopper|GH|DotNet|NET)(?=$|[\s_\-\.])", RegexOptions.IgnoreCase)]
    private static partial Regex ServiceInside();

    /// <summary>Стандартные вкладки Grasshopper: имя плагина по ним не даётся.</summary>
    public static bool IsStandardTab(string tab) => StandardTabs.Contains(tab.Trim());

    private static readonly HashSet<string> StandardTabs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Params", "Maths", "Sets", "Vector", "Curve", "Surface", "Mesh", "Intersect", "Transform", "Display", "Rhino", "User", "Extra", "Special",
    };

    /// <summary>Для сравнения имён папок и сборок: без пробелов, «_», «-», без учёта регистра.</summary>
    public static string Normalize(string name) =>
        new string(name.Where(ch => ch is not (' ' or '_' or '-')).ToArray()).ToLowerInvariant();

    // ---------- Вкладка .ghuser ----------

    private static readonly byte[] CategoryItem =
        [0x08, (byte)'C', (byte)'a', (byte)'t', (byte)'e', (byte)'g', (byte)'o', (byte)'r', (byte)'y', 0xFF, 0xFF, 0xFF, 0xFF, 0x0A, 0x00, 0x00, 0x00];

    /// <summary>
    /// Вкладка Grasshopper (Category) пользовательского объекта; null — не прочитать. <c>.ghuser</c> — архив GH_IO, обычно
    /// сжатый deflate; элемент Category — в первых сотнях байт: имя, индекс -1, тип 10 (строка), длина 7-битным числом + UTF-8.
    /// </summary>
    /// <summary>Категория (вкладка) объекта; кэш по файлу (0.4.12).</summary>
    public static string? GhUserCategory(string path) =>
        FileParseCache.Get(path, "ghuser.category", p => GhUserCategoryUncached(p) ?? "") is { Length: > 0 } c ? c : null;

    private static string? GhUserCategoryUncached(string path)
    {
        try
        {
            var head = new byte[2048];
            int n;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var first = new byte[11];
                var got = fs.Read(first, 0, first.Length);
                fs.Position = 0;
                var plain = got == 11 && first[0] == 0x0A && Encoding.ASCII.GetString(first, 1, 10) == "UserObject";
                using var src = plain ? (Stream)fs : new DeflateStream(fs, CompressionMode.Decompress, leaveOpen: true);
                n = ReadUpTo(src, head);
            }

            return ParseCategory(head, n);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Вкладка, на которой лежит больше половины этих <c>.ghuser</c>; иначе null.</summary>
    public static string? MajorityCategory(IReadOnlyList<string> objectFiles)
    {
        if (objectFiles.Count == 0)
            return null;
        var top = objectFiles.Select(GhUserCategory).OfType<string>().Where(c => c.Length > 0)
            .GroupBy(c => c, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).FirstOrDefault();
        return top is not null && top.Count() * 2 > objectFiles.Count ? top.Key : null;
    }

    private static int ReadUpTo(Stream s, byte[] buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var r = s.Read(buffer, total, buffer.Length - total);
            if (r <= 0)
                break;
            total += r;
        }

        return total;
    }

    internal static string? ParseCategory(byte[] data, int length)
    {
        for (var i = 0; i + CategoryItem.Length < length; i++)
        {
            var k = 0;
            while (k < CategoryItem.Length && data[i + k] == CategoryItem[k])
                k++;
            if (k < CategoryItem.Length)
                continue;
            int p = i + CategoryItem.Length, len = 0, shift = 0;
            while (p < length && shift < 35)
            {
                var b = data[p++];
                len |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0)
                    break;
                shift += 7;
            }

            if (len <= 0 || len > 200 || p + len > length)
                return null;
            var text = Encoding.UTF8.GetString(data, p, len).Trim();
            return text.Length > 0 ? text : null;
        }

        return null;
    }

    // ---------- Вкладки компонентов .gha ----------

    /// <summary>
    /// Вкладки, на которых плагин размещает компоненты и параметры (без учёта регистра): 4-я строка в вызове базового
    /// конструктора GH_Component / GH_Param из IL; литерал, статическое поле с литералом из статического конструктора или
    /// геттер, возвращающий литерал. Вычисляемые значения не читаются. Пусто — не удалось или вкладок нет.
    /// </summary>
    /// <summary>Вкладки компонентов сборки; кэш по файлу (0.4.12).</summary>
    public static IReadOnlySet<string> ComponentTabs(string path) =>
        FileParseCache.GetSet(path, "gha.tabs", ComponentTabsUncached, StringComparer.OrdinalIgnoreCase);

    private static IReadOnlySet<string> ComponentTabsUncached(string path)
    {
        var tabs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var pe = new PEReader(fs);
            if (!pe.HasMetadata)
                return tabs;
            var md = pe.GetMetadataReader();

            var fieldLiterals = new Dictionary<EntityHandle, string>();
            foreach (var th in md.TypeDefinitions)
            {
                foreach (var mh in md.GetTypeDefinition(th).GetMethods())
                {
                    var m = md.GetMethodDefinition(mh);
                    if (!md.StringComparer.Equals(m.Name, ".cctor") || m.RelativeVirtualAddress == 0)
                        continue;
                    string? last = null;
                    foreach (var (op, operand) in Il(pe, m))
                    {
                        if (op == 0x72)
                        {
                            last = md.GetUserString(MetadataTokens.UserStringHandle(operand & 0x00FFFFFF));
                            continue;
                        }

                        if (op == 0x80 && last is not null) // stsfld
                            fieldLiterals[MetadataTokens.EntityHandle(operand)] = last;
                        last = null;
                    }
                }
            }

            var getterLiterals = new Dictionary<EntityHandle, string?>();
            string? GetterLiteral(EntityHandle h)
            {
                if (h.Kind != HandleKind.MethodDefinition)
                    return null;
                if (getterLiterals.TryGetValue(h, out var v))
                    return v;
                var m = md.GetMethodDefinition((MethodDefinitionHandle)h);
                v = md.GetString(m.Name).StartsWith("get_", StringComparison.Ordinal) && m.RelativeVirtualAddress != 0
                    ? GhAssemblyInfoReader.LiteralReturned(pe.GetMethodBody(m.RelativeVirtualAddress).GetILReader(), md)
                    : null;
                getterLiterals[h] = v;
                return v;
            }

            const string Unknown = "\0?";
            foreach (var th in md.TypeDefinitions)
            {
                var td = md.GetTypeDefinition(th);
                if (td.BaseType.IsNil)
                    continue;
                foreach (var mh in td.GetMethods())
                {
                    var m = md.GetMethodDefinition(mh);
                    if (!md.StringComparer.Equals(m.Name, ".ctor") || m.RelativeVirtualAddress == 0)
                        continue;
                    var stack = new List<string>();
                    void PushGetter(EntityHandle target)
                    {
                        var lit = GetterLiteral(target);
                        if (lit is null)
                        {
                            stack.Clear();
                            return;
                        }

                        var kind = GetterKind(md, target);
                        if (kind == 1)
                            stack.Add(lit);
                        else if (kind == 2 && stack.Count > 0)
                            stack[^1] = lit;
                        else
                            stack.Clear();
                    }

                    foreach (var (op, operand) in Il(pe, m))
                    {
                        switch (op)
                        {
                            case 0x72: // ldstr
                                stack.Add(md.GetUserString(MetadataTokens.UserStringHandle(operand & 0x00FFFFFF)));
                                break;
                            case 0x7E: // ldsfld
                                stack.Add(fieldLiterals.TryGetValue(MetadataTokens.EntityHandle(operand), out var fv) ? fv : Unknown);
                                break;
                            case 0x00:
                                break;
                            case 0x02 or 0x03 or 0x04 or 0x05 or 0x0E or 0x06 or 0x07 or 0x08 or 0x09 or 0x11 or 0x14
                                or >= 0x15 and <= 0x20: // ldarg, ldloc, ldnull, ldc.i4
                                stack.Add(Unknown);
                                break;
                            case 0x28: // call
                            {
                                var target = MetadataTokens.EntityHandle(operand);
                                if (IsBaseCtorWithFiveStrings(md, target, td.BaseType, out var count))
                                {
                                    if (stack.Count >= count + 1)
                                    {
                                        var tab = stack[stack.Count - count + 3];
                                        if (tab != Unknown && tab.Trim().Length > 0)
                                            tabs.Add(tab.Trim());
                                    }

                                    stack.Clear();
                                }
                                else
                                {
                                    PushGetter(target);
                                }

                                break;
                            }

                            case 0x6F: // callvirt
                                PushGetter(MetadataTokens.EntityHandle(operand));
                                break;
                            default:
                                stack.Clear();
                                break;
                        }
                    }
                }
            }
        }
        catch (Exception e) when (e is BadImageFormatException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            // не сборка .NET или повреждена — вкладок нет
        }

        return tabs;
    }

    private static bool IsBaseCtorWithFiveStrings(MetadataReader md, EntityHandle method, EntityHandle baseType, out int paramCount)
    {
        paramCount = 0;
        BlobHandle sig;
        EntityHandle parent;
        if (method.Kind == HandleKind.MemberReference)
        {
            var mr = md.GetMemberReference((MemberReferenceHandle)method);
            if (!md.StringComparer.Equals(mr.Name, ".ctor"))
                return false;
            parent = mr.Parent;
            sig = mr.Signature;
        }
        else if (method.Kind == HandleKind.MethodDefinition)
        {
            var m = md.GetMethodDefinition((MethodDefinitionHandle)method);
            if (!md.StringComparer.Equals(m.Name, ".ctor"))
                return false;
            parent = m.GetDeclaringType();
            sig = m.Signature;
        }
        else
        {
            return false;
        }

        if (parent != baseType)
            return false;
        var br = md.GetBlobReader(sig);
        var header = br.ReadSignatureHeader();
        if (header.IsGeneric)
            br.ReadCompressedInteger();
        paramCount = br.ReadCompressedInteger();
        if (paramCount < 5 || br.ReadSignatureTypeCode() != SignatureTypeCode.Void)
            return false;
        for (var i = 0; i < 5; i++)
        {
            if (br.ReadSignatureTypeCode() != SignatureTypeCode.String)
                return false;
        }

        return true;
    }

    /// <summary>Метод без параметров: 1 — статический, 2 — экземпляра; 0 — с параметрами или не из этой сборки.</summary>
    private static int GetterKind(MetadataReader md, EntityHandle method)
    {
        if (method.Kind != HandleKind.MethodDefinition)
            return 0;
        var m = md.GetMethodDefinition((MethodDefinitionHandle)method);
        var br = md.GetBlobReader(m.Signature);
        var header = br.ReadSignatureHeader();
        if (header.IsGeneric)
            br.ReadCompressedInteger();
        return br.ReadCompressedInteger() != 0 ? 0 : header.IsInstance ? 2 : 1;
    }

    /// <summary>Инструкции IL: код (для 0xFE — 0xFE00 + второй байт) и 4-байтный операнд; неизвестный — конец разбора.</summary>
    private static IEnumerable<(int Op, int Operand)> Il(PEReader pe, MethodDefinition m)
    {
        byte[] il;
        try
        {
            il = pe.GetMethodBody(m.RelativeVirtualAddress).GetILBytes() ?? [];
        }
        catch (Exception e) when (e is BadImageFormatException or InvalidOperationException or ArgumentException)
        {
            yield break;
        }

        var i = 0;
        while (i < il.Length)
        {
            int op = il[i++];
            int size;
            if (op == 0xFE)
            {
                if (i >= il.Length)
                    yield break;
                int op2 = il[i++];
                op = 0xFE00 | op2;
                size = op2 switch
                {
                    0x06 or 0x07 or 0x15 or 0x16 or 0x1C => 4,
                    0x09 or 0x0A or 0x0B or 0x0C or 0x0D or 0x0E => 2,
                    0x12 or 0x19 => 1,
                    _ => 0,
                };
            }
            else if (op == 0x45) // switch
            {
                if (i + 4 > il.Length)
                    yield break;
                var n = BitConverter.ToInt32(il, i);
                if (n is < 0 or > 100000)
                    yield break;
                size = 4 + (n * 4);
            }
            else if (op is >= 0x0E and <= 0x13 or 0x1F or >= 0x2B and <= 0x37 or 0xDE)
            {
                size = 1;
            }
            else if (op is 0x21 or 0x23)
            {
                size = 8;
            }
            else if (op is 0x20 or 0x22 or 0x27 or 0x28 or 0x29 or >= 0x38 and <= 0x44 or >= 0x6F and <= 0x75 or 0x79 or >= 0x7B and <= 0x81
                     or 0x8C or 0x8D or 0x8F or >= 0xA3 and <= 0xA5 or 0xC2 or 0xC6 or 0xD0 or 0xDD)
            {
                size = 4;
            }
            else
            {
                size = 0;
            }

            if (i + size > il.Length)
                yield break;
            var operand = size == 4 ? BitConverter.ToInt32(il, i) : size == 1 ? il[i] : 0;
            i += size;
            yield return (op, operand);
        }
    }

    // ---------- GUID (FR-57c, привязка и дубли) ----------

    /// <summary>GUID кластера: у всех кластеров BaseID общий — для привязки не используется (FR-57c).</summary>
    public static readonly Guid ClusterBaseId = new("865c8275-d9db-4b9a-92d4-883ef3b00b4a");

    private static readonly byte[] BaseIdItem =
        [0x06, (byte)'B', (byte)'a', (byte)'s', (byte)'e', (byte)'I', (byte)'D', 0xFF, 0xFF, 0xFF, 0xFF, 0x09, 0x00, 0x00, 0x00];

    /// <summary>
    /// <c>BaseID</c> пользовательского объекта (GUID компонента, из которого он сделан) из архива GH_IO, без GH_IO.dll и без
    /// выполнения; null — не прочитать или кластер.
    /// </summary>
    /// <summary>BaseID объекта; кэш по файлу (0.4.12).</summary>
    public static Guid? GhUserBaseId(string path) =>
        Guid.TryParse(FileParseCache.Get(path, "ghuser.baseid", p => GhUserBaseIdUncached(p)?.ToString() ?? ""), out var g) ? g : null;

    private static Guid? GhUserBaseIdUncached(string path)
    {
        var data = ReadGhUserHead(path, 16384, out var n);
        if (data is null)
            return null;
        var id = ParseBaseId(data, n);
        return id == ClusterBaseId ? null : id;
    }

    internal static Guid? ParseBaseId(byte[] data, int length)
    {
        var at = IndexOf(data, length, BaseIdItem);
        if (at < 0 || at + BaseIdItem.Length + 16 > length)
            return null;
        var g = new Guid(data.AsSpan(at + BaseIdItem.Length, 16));
        return g == Guid.Empty ? null : g;
    }

    /// <summary>Распакованное начало .ghuser (до <paramref name="max"/> байт); null — не прочитать.</summary>
    internal static byte[]? ReadGhUserHead(string path, int max, out int length)
    {
        length = 0;
        try
        {
            var head = new byte[max];
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var first = new byte[11];
            var got = fs.Read(first, 0, first.Length);
            fs.Position = 0;
            var plain = got == 11 && first[0] == 0x0A && Encoding.ASCII.GetString(first, 1, 10) == "UserObject";
            using var src = plain ? (Stream)fs : new DeflateStream(fs, CompressionMode.Decompress, leaveOpen: true);
            length = ReadUpTo(src, head);
            return head;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    private static int IndexOf(byte[] data, int length, byte[] pattern)
    {
        for (var i = 0; i + pattern.Length <= length; i++)
        {
            var k = 0;
            while (k < pattern.Length && data[i + k] == pattern[k])
                k++;
            if (k == pattern.Length)
                return i;
        }

        return -1;
    }

    /// <summary>
    /// GUID компонентов <c>.gha</c>: геттер <c>ComponentGuid</c> возвращает <c>new Guid("…")</c> со строкой-литералом (IL,
    /// без выполнения) — сам, через статический метод или из статического поля <c>readonly</c> (0.4.20: так у Anemone).
    /// Вычисляемые GUID пропускаются.
    /// </summary>
    public static IReadOnlySet<Guid> ComponentGuids(string path) =>
        FileParseCache.GetSet(path, "gha.guids2", p => GuidGetters(p, "ComponentGuid", assemblyInfoOnly: false).Select(g => g.ToString()))
            .Select(Guid.Parse).ToHashSet();

    /// <summary>GUID плагина: <c>GH_AssemblyInfo.Id</c> (литерал); null — не прочитать.</summary>
    public static Guid? AssemblyId(string path) =>
        Guid.TryParse(FileParseCache.Get(path, "gha.id2", p => GuidGetters(p, "Id", assemblyInfoOnly: true).Select(g => g.ToString()).FirstOrDefault() ?? ""), out var g) ? g : null;

    private static IReadOnlySet<Guid> GuidGetters(string path, string property, bool assemblyInfoOnly)
    {
        var result = new HashSet<Guid>();
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var pe = new PEReader(fs);
            if (!pe.HasMetadata)
                return result;
            var md = pe.GetMetadataReader();
            foreach (var th in md.TypeDefinitions)
            {
                var td = md.GetTypeDefinition(th);
                if (assemblyInfoOnly && !(td.BaseType.Kind == HandleKind.TypeReference
                                          && md.GetString(md.GetTypeReference((TypeReferenceHandle)td.BaseType).Name) == "GH_AssemblyInfo"))
                    continue;
                foreach (var ph in td.GetProperties())
                {
                    var prop = md.GetPropertyDefinition(ph);
                    if (!md.StringComparer.Equals(prop.Name, property))
                        continue;
                    var getter = prop.GetAccessors().Getter;
                    if (getter.IsNil)
                        continue;
                    var m = md.GetMethodDefinition(getter);
                    if (m.RelativeVirtualAddress != 0 && GuidReturned(pe, md, m) is { } g)
                        result.Add(g);
                }
            }
        }
        catch (Exception e) when (e is BadImageFormatException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            // не .NET — GUID нет
        }

        return result;
    }

    /// <summary>Сколько вложенных статических методов просматривается.</summary>
    private const int MaxGuidCalls = 3;

    /// <summary>
    /// GUID, который возвращает метод; null — вычисляется. Формы: <c>ldstr newobj Guid::.ctor</c>; <c>ldloca ldstr call
    /// Guid::.ctor ldloc</c> (VB); <c>call</c> статического метода этой сборки; <c>ldsfld</c> статического поля.
    /// </summary>
    private static Guid? GuidReturned(PEReader pe, MetadataReader md, MethodDefinition m, int depth = 0)
    {
        string? literal = null;
        Guid? value = null;
        var byAddress = false;
        var stored = false;
        foreach (var (op, operand) in Il(pe, m))
        {
            switch (op)
            {
                case 0x00:
                    break;
                case 0x12 when literal is null && value is null && !byAddress:
                    byAddress = true;
                    break;
                case 0x72 when literal is null && value is null:
                    literal = md.GetUserString(MetadataTokens.UserStringHandle(operand & 0x00FFFFFF));
                    break;
                case 0x73 or 0x28 when literal is not null && value is null && op == (byAddress ? 0x28 : 0x73) && IsGuidCtor(md, MetadataTokens.EntityHandle(operand)):
                    if (!Guid.TryParse(literal, out var g))
                        return null;
                    value = g;
                    stored = byAddress;
                    break;
                case 0x28 when literal is null && value is null && !byAddress && depth < MaxGuidCalls
                               && MetadataTokens.EntityHandle(operand) is { Kind: HandleKind.MethodDefinition } callee:
                    var method = md.GetMethodDefinition((MethodDefinitionHandle)callee);
                    value = method.RelativeVirtualAddress == 0 ? null : GuidReturned(pe, md, method, depth + 1);
                    if (value is null)
                        return null;
                    break;
                case 0x7E when literal is null && value is null && !byAddress
                               && MetadataTokens.EntityHandle(operand) is { Kind: HandleKind.FieldDefinition } field:
                    value = GuidOfField(pe, md, (FieldDefinitionHandle)field);
                    if (value is null)
                        return null;
                    break;
                case >= 0x0A and <= 0x0D or 0x13 when value is not null && !stored:
                    stored = true;
                    break;
                case 0x2B or 0x38 or (>= 0x06 and <= 0x09) or 0x11 when stored:
                    break;
                case 0x2A when value is not null:
                    return value;
                default:
                    return null;
            }
        }

        return null;
    }

    /// <summary>Значение поля <c>static readonly Guid</c> из статического конструктора: <c>ldstr newobj stsfld</c>.</summary>
    private static Guid? GuidOfField(PEReader pe, MetadataReader md, FieldDefinitionHandle handle)
    {
        var field = md.GetFieldDefinition(handle);
        if ((field.Attributes & System.Reflection.FieldAttributes.InitOnly) == 0)
            return null;
        foreach (var mh in md.GetTypeDefinition(field.GetDeclaringType()).GetMethods())
        {
            var m = md.GetMethodDefinition(mh);
            if (m.RelativeVirtualAddress == 0 || !md.StringComparer.Equals(m.Name, ".cctor"))
                continue;
            string? literal = null;
            Guid? made = null;
            foreach (var (op, operand) in Il(pe, m))
            {
                if (op == 0x80 && made is not null && MetadataTokens.EntityHandle(operand) == handle)
                    return made;
                made = op == 0x73 && literal is not null && IsGuidCtor(md, MetadataTokens.EntityHandle(operand)) && Guid.TryParse(literal, out var g) ? g : null;
                literal = op == 0x72 ? md.GetUserString(MetadataTokens.UserStringHandle(operand & 0x00FFFFFF)) : null;
            }
        }

        return null;
    }

    private static bool IsGuidCtor(MetadataReader md, EntityHandle h)
    {
        if (h.Kind != HandleKind.MemberReference)
            return false;
        var mr = md.GetMemberReference((MemberReferenceHandle)h);
        return md.StringComparer.Equals(mr.Name, ".ctor") && mr.Parent.Kind == HandleKind.TypeReference
               && md.GetString(md.GetTypeReference((TypeReferenceHandle)mr.Parent).Name) == "Guid";
    }

    /// <summary>
    /// Ключи «тот же плагин» для пометки «загружается дважды» (FR-57): имя файла, <c>GH_AssemblyInfo.Id</c> и GUID
    /// компонентов. Кэш по пути и времени изменения.
    /// </summary>
    public static IReadOnlyList<string> SameGhaKeys(string ghaPath)
    {
        DateTime stamp;
        try
        {
            stamp = File.GetLastWriteTimeUtc(ghaPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            stamp = default;
        }

        lock (KeyCache)
        {
            if (KeyCache.TryGetValue(ghaPath, out var hit) && hit.Stamp == stamp)
                return hit.Keys;
        }

        var keys = new List<string> { "file:" + Path.GetFileName(ghaPath).ToLowerInvariant() };
        if (AssemblyId(ghaPath) is { } id)
            keys.Add("id:" + id.ToString("N"));
        keys.AddRange(ComponentGuids(ghaPath).Select(g => "c:" + g.ToString("N")));
        lock (KeyCache)
            KeyCache[ghaPath] = (stamp, keys);
        return keys;
    }

    private static readonly Dictionary<string, (DateTime Stamp, IReadOnlyList<string> Keys)> KeyCache = new(StringComparer.OrdinalIgnoreCase);

    // ---------- Имя сборки ----------

    /// <summary>Имя, которое сборка сообщает Grasshopper: <c>GH_AssemblyInfo.Name</c> (литерал), иначе <c>AssemblyTitle</c>; null — нет.</summary>
    public static string? AssemblyName(string path)
    {
        if (GhAssemblyInfoReader.ReadProperty(path, "Name") is { Length: > 0 } gh)
            return gh.Trim();
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var pe = new PEReader(fs);
            if (!pe.HasMetadata)
                return null;
            var md = pe.GetMetadataReader();
            if (!md.IsAssembly)
                return null;
            foreach (var ah in md.GetAssemblyDefinition().GetCustomAttributes())
            {
                var a = md.GetCustomAttribute(ah);
                if (AttributeTypeName(md, a) != "AssemblyTitleAttribute")
                    continue;
                var br = md.GetBlobReader(a.Value);
                if (br.ReadUInt16() != 1)
                    continue;
                var title = br.ReadSerializedString();
                if (!string.IsNullOrWhiteSpace(title))
                    return title.Trim();
            }
        }
        catch (Exception e) when (e is BadImageFormatException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // не .NET
        }

        return null;
    }

    private static string? AttributeTypeName(MetadataReader md, CustomAttribute a)
    {
        if (a.Constructor.Kind != HandleKind.MemberReference)
            return null;
        var parent = md.GetMemberReference((MemberReferenceHandle)a.Constructor).Parent;
        return parent.Kind == HandleKind.TypeReference ? md.GetString(md.GetTypeReference((TypeReferenceHandle)parent).Name) : null;
    }
}
