using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using YakUI.Core.Compat;

namespace YakUI.Core.Install;

/// <summary>
/// Под какую среду .NET собраны сборки плагина (0.4.18): по подпапке среды (<c>net48</c>, <c>net7.0</c>), иначе по ссылкам
/// сборки — <c>System.Runtime 7.0.0.0</c> → <c>net7.0</c>, <c>mscorlib 4</c> → <c>net40</c> (точнее по ссылкам не видно), <c>netstandard</c>.
/// Только чтение метаданных: сборка не загружается и не выполняется (NFR-04).
/// </summary>
public static class PluginRuntime
{
    /// <summary>Среда .NET Rhino, начиная с которой предупреждение получают сборки под .NET Framework (подсказка и карточка).</summary>
    private const int WarnFrameworkFrom = 10;

    private const string Framework = ".NET Framework";

    public const string Standard = "netstandard";

    public static bool IsMain(string file)
    {
        var f = file.EndsWith(RirJournal.OffSuffix, StringComparison.OrdinalIgnoreCase) ? file[..^RirJournal.OffSuffix.Length] : file;
        return f.EndsWith(".gha", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".rhp", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Среда по подпапке пути (<c>net7.0-windows/Plugin.gha</c>); null — подпапки среды нет.</summary>
    public static string? FromPath(string relative) =>
        relative.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).SkipLast(1).Reverse()
            .FirstOrDefault(s => GhLinks.ParseFramework(s) is not null || s.StartsWith(Standard, StringComparison.OrdinalIgnoreCase))?.ToLowerInvariant();

    /// <summary>Среда по ссылкам сборки; null — не определить (не .NET, файл не читается).</summary>
    public static string? FromAssembly(Stream stream) => ReadBuild(stream).Runtime;

    /// <summary>0.4.19: среда, major RhinoCommon (нет — Grasshopper) и ссылка на Grasshopper 2 — по ссылкам сборки.</summary>
    public static (string? Runtime, int? RhinoMajor, bool IsGrasshopper2) ReadBuild(Stream stream)
    {
        try
        {
            using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
            if (!pe.HasMetadata)
                return default;
            var md = pe.GetMetadataReader();
            var refs = md.AssemblyReferences.Select(h => md.GetAssemblyReference(h)).GroupBy(r => md.GetString(r.Name), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Max(r => r.Version)!, StringComparer.OrdinalIgnoreCase);
            var rhino = (refs.GetValueOrDefault("RhinoCommon") ?? refs.GetValueOrDefault("Grasshopper"))?.Major;
            var runtime = (refs.GetValueOrDefault("System.Runtime") ?? refs.GetValueOrDefault("System.Private.CoreLib")) is { Major: >= 5 } core
                ? string.Create(CultureInfo.InvariantCulture, $"net{core.Major}.0")
                : refs.ContainsKey("mscorlib") ? "net40" : refs.ContainsKey(Standard) ? Standard : null;
            return (runtime, rhino is > 0 ? rhino : null, refs.ContainsKey("Grasshopper2"));
        }
        catch (Exception e) when (e is BadImageFormatException or IOException or InvalidOperationException)
        {
            return default;
        }
    }

    /// <summary>Среды главных сборок (<c>.gha</c>, <c>.rhp</c>) установленного плагина; null в списке — не определилась.</summary>
    public static IReadOnlyList<string?> Of(string root, IEnumerable<string> files) =>
        files.Where(f => IsMain(f) && !Gh2Part.Is(f)).Select(f => FromPath(Path.GetRelativePath(root, f)) ?? FromFile(f)).Distinct().ToList();

    private static string? FromFile(string file) => FileParseCache.Get(file, "main.runtime", p =>
    {
        try
        {
            using var s = File.OpenRead(p);
            return FromAssembly(s) ?? "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }) is { Length: > 0 } r ? r : null;

    /// <summary>
    /// «.NET 7» — все сборки плагина под .NET (Core) старше среды цели (0.4.19, FR-32); «.NET Framework» — только .NET Framework,
    /// а Rhino на .NET 10; иначе (есть подходящая сборка, netstandard, среда не определена) — null.
    /// </summary>
    public static string? BuiltForOld(IReadOnlyCollection<string?> builds, TargetRuntime target)
    {
        if (target.Runtime != DotNetRuntimeKind.NetCore || builds.Count == 0
            || !int.TryParse(target.Version?.Split('.')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major))
            return null;
        var parsed = new List<(DotNetRuntimeKind Kind, Version Version)>();
        foreach (var b in builds)
        {
            if (b is null || GhLinks.ParseFramework(b) is not { } fw || fw.Kind == DotNetRuntimeKind.NetCore && fw.Version.Major >= major)
                return null;
            parsed.Add(fw);
        }

        var core = parsed.Where(p => p.Kind == DotNetRuntimeKind.NetCore).Select(p => p.Version).DefaultIfEmpty().Max();
        if (core is not null)
            return string.Create(CultureInfo.InvariantCulture, $".NET {core.Major}");
        if (major < WarnFrameworkFrom)
            return null;
        var fx = parsed.Max(p => p.Version)!;
        return fx.Minor > 0 ? Framework + " " + fx : Framework; // по ссылкам видно только «Framework»
    }

    /// <summary>FR-32 (0.4.19): в плитке и строке помечается только .NET (Core) старше среды цели; .NET Framework — в подсказке и карточке.</summary>
    public static bool IsMarked(string? builtForOld) => builtForOld is not null && !builtForOld.StartsWith(Framework, StringComparison.Ordinal);
}
