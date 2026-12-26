using System.Text;
using System.Text.RegularExpressions;
using YakUI.Core.Localization;

namespace YakUI.Core.Archive;

/// <summary>Тип содержимого пакета (FR-24; данные собираются уже сейчас, фильтр — позже).</summary>
public enum PackageContentKind
{
    None,
    Rhino,
    Grasshopper,
    Mixed,
}

public sealed record YakArchiveEntry(string Path, long Size, long CompressedSize);

/// <summary>Результат инспекции <c>.yak</c> (FR-31). Сериализуется в кэш.</summary>
public sealed record YakInspection
{
    public string? Filename { get; init; }
    public long ArchiveSize { get; init; }
    public long UncompressedSize { get; init; }
    public bool IsZip64 { get; init; }
    public IReadOnlyList<YakArchiveEntry> Entries { get; init; } = [];

    /// <summary>Rhino-плагины <c>.rhp</c>.</summary>
    public IReadOnlyList<string> RhinoPlugins { get; init; } = [];

    /// <summary>Grasshopper-сборки <c>.gha</c> / <c>.ghpy</c>.</summary>
    public IReadOnlyList<string> GrasshopperAssemblies { get; init; } = [];

    /// <summary>Пользовательские объекты Grasshopper <c>.ghuser</c> (FR-31).</summary>
    public IReadOnlyList<string> GrasshopperUserObjects { get; init; } = [];

    /// <summary>Определения Grasshopper <c>.gh</c> / <c>.ghx</c> (FR-31).</summary>
    public IReadOnlyList<string> GrasshopperDefinitions { get; init; } = [];

    /// <summary>Версия формата результата; кэш старее <see cref="YakInspector.FormatVersion"/> перечитывается.</summary>
    public int FormatVersion { get; init; }

    /// <summary>Таргеты .NET по подпапкам (<c>net48</c>, <c>net7.0</c>, …); <c>root</c> — сборки в корне без подпапки.</summary>
    public IReadOnlyList<string> Frameworks { get; init; } = [];

    /// <summary>
    /// 0.4.18: среды главных сборок (<c>.gha</c>, <c>.rhp</c>) — по подпапке, у сборок в корне — по ссылкам; null в списке —
    /// не определилась.
    /// </summary>
    public IReadOnlyList<string?> Builds { get; init; } = [];

    /// <summary>0.4.19 (FR-32a): главные сборки со средой и версией RhinoCommon.</summary>
    public IReadOnlyList<AssemblyBuild> Assemblies { get; init; } = [];

    public PackageContentKind ContentKind { get; init; }

    public YakManifest? Manifest { get; init; }

    public string? ManifestError { get; init; }

    /// <summary>Пути с <c>..</c>, абсолютные или с диском — признак zip-slip (NFR-04).</summary>
    public IReadOnlyList<string> UnsafePaths { get; init; } = [];

    /// <summary>Сколько байтов пришлось прочитать (частичное чтение, FR-36b).</summary>
    public long BytesRead { get; init; }

    public bool ReadWholeFile { get; init; }
}

/// <summary>
/// Инспекция <c>.yak</c> без загрузки всего архива (FR-31, FR-36b): оглавление ZIP с конца файла,
/// затем только <c>manifest.yml</c>. Иконка читается отдельно (шаг 2.6) через <see cref="ZipDirectory.ReadEntryAsync"/>.
/// </summary>
public static partial class YakInspector
{
    /// <summary>2 — учёт <c>.ghuser</c>, <c>.gh</c>, <c>.ghx</c> (FR-31, ТЗ 0.3.2); 3 — среда главных сборок (0.4.18); 4 — RhinoCommon и Grasshopper 2 (0.4.19);
    /// 5 — часть для Grasshopper 2 ищется во всех <c>.rhp</c> (0.4.22).</summary>
    public const int FormatVersion = 5;

    /// <summary>Результат годен: формат 4 — тоже, если в нём и так были прочитаны все <c>.rhp</c>.</summary>
    public static bool IsCurrent(YakInspection i) => i.FormatVersion >= FormatVersion
        || (i.FormatVersion == FormatVersion - 1 && (i.RhinoPlugins.Count == 0 || (i.RhinoPlugins.Count + i.GrasshopperAssemblies.Count <= MaxPerFolder
                && i.Entries.All(e => e.CompressedSize <= MaxAssemblyRead || !HasExt(e.Path, ".rhp")))));

    /// <summary>Сборки больше (в архиве) ради ссылок не читаются — трафик карточки остаётся небольшим.</summary>
    private const long MaxAssemblyRead = 16 * 1024 * 1024;

    private const long MaxAssemblySize = 64 * 1024 * 1024;

    /// <summary>Сколько сборок читается в одной подпапке среды (или в корне): сначала меньшие.</summary>
    private const int MaxPerFolder = 3;

    /// <summary>
    /// FR-32a (0.4.19): главные сборки (<c>.gha</c>, <c>.rhp</c>; нет их — <c>.dll</c> в корне) — среда по подпапке или по
    /// ссылкам, RhinoCommon — по ссылкам. Читается не больше трёх сборок на подпапку среды, остальные — по подпапке;
    /// <c>.rhp</c> — все: часть для Grasshopper 2 видна только по ссылкам (FR-57f, п. 7).
    /// </summary>
    private static async Task<IReadOnlyList<AssemblyBuild>> AssembliesAsync(ZipDirectory dir, List<ZipEntryInfo> files, CancellationToken ct)
    {
        var main = files.Where(f => Install.PluginRuntime.IsMain(f.Name)).ToList();
        if (main.Count == 0)
            main = files.Where(f => HasExt(f.Name, ".dll") && !f.Name.Replace('\\', '/').Contains('/', StringComparison.Ordinal)).ToList();
        var result = new List<AssemblyBuild>();
        foreach (var folder in main.GroupBy(f => Install.PluginRuntime.FromPath(f.Name)))
        {
            var index = 0;
            foreach (var f in folder.OrderBy(f => f.CompressedSize))
            {
                (string? Runtime, int? RhinoMajor, bool IsGrasshopper2) read = default;
                if (((index++ < MaxPerFolder && f.CompressedSize <= MaxAssemblyRead) || HasExt(f.Name, ".rhp")) && f.UncompressedSize <= MaxAssemblySize)
                {
                    try
                    {
                        read = Install.PluginRuntime.ReadBuild(new MemoryStream(await dir.ReadEntryAsync(f, MaxAssemblySize, ct).ConfigureAwait(false)));
                    }
                    catch (Exception e) when (e is InvalidDataException or NotSupportedException)
                    {
                        // повреждённая запись — среда только по подпапке
                    }
                }

                result.Add(new AssemblyBuild(f.Name, folder.Key ?? read.Runtime, read.RhinoMajor, read.IsGrasshopper2));
            }
        }

        return result;
    }

    public static async Task<(YakInspection Inspection, ZipDirectory Directory)> InspectAsync(IRangeSource source, string? filename = null, ZipLimits? limits = null, CancellationToken ct = default)
    {
        var dir = await ZipDirectory.ReadAsync(source, limits, ct).ConfigureAwait(false);
        var files = dir.Entries.Where(e => !e.IsDirectory).ToList();

        YakManifest? manifest = null;
        string? manifestError = null;
        var manifestEntry = dir.Find("manifest.yml");
        if (manifestEntry is null)
        {
            manifestError = L.T("YakInspector.17", $"В архиве нет manifest.yml.");
        }
        else
        {
            try
            {
                var bytes = await dir.ReadEntryAsync(manifestEntry, ct).ConfigureAwait(false);
                manifest = YakManifest.Parse(Encoding.UTF8.GetString(bytes).TrimStart('﻿'));
            }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException)
            {
                manifestError = e.Message;
            }
        }

        var rhp = files.Where(f => HasExt(f.Name, ".rhp")).Select(f => f.Name).ToList();
        var gha = files.Where(f => HasExt(f.Name, ".gha") || HasExt(f.Name, ".ghpy")).Select(f => f.Name).ToList();
        var ghuser = files.Where(f => HasExt(f.Name, ".ghuser")).Select(f => f.Name).ToList();
        var ghDefs = files.Where(f => HasExt(f.Name, ".gh") || HasExt(f.Name, ".ghx")).Select(f => f.Name).ToList();

        // Определения .gh/.ghx — примеры, а не код: тип содержимого по ним не определяется.
        var kind = (rhp.Count > 0, gha.Count > 0 || ghuser.Count > 0) switch
        {
            (true, true) => PackageContentKind.Mixed,
            (true, false) => PackageContentKind.Rhino,
            (false, true) => PackageContentKind.Grasshopper,
            _ => PackageContentKind.None,
        };

        var assemblies = await AssembliesAsync(dir, files, ct).ConfigureAwait(false);
        return (new YakInspection
        {
            Filename = filename,
            ArchiveSize = dir.ArchiveSize,
            UncompressedSize = files.Sum(f => f.UncompressedSize),
            IsZip64 = dir.IsZip64,
            Entries = files.Select(f => new YakArchiveEntry(f.Name, f.UncompressedSize, f.CompressedSize)).ToList(),
            RhinoPlugins = rhp,
            GrasshopperAssemblies = gha,
            GrasshopperUserObjects = ghuser,
            GrasshopperDefinitions = ghDefs,
            FormatVersion = FormatVersion,
            Frameworks = DetectFrameworks(files.Select(f => f.Name)),
            Assemblies = assemblies,
            Builds = assemblies.Where(a => Install.PluginRuntime.IsMain(a.Path) && !a.IsGrasshopper2).Select(a => a.Runtime).Distinct().ToList(),
            ContentKind = kind,
            Manifest = manifest,
            ManifestError = manifestError,
            UnsafePaths = dir.Entries.Where(e => IsUnsafe(e.Name)).Select(e => e.Name).ToList(),
            BytesRead = source.BytesTransferred,
            ReadWholeFile = source is HttpRangeSource { FullDownload: true },
        }, dir);
    }

    /// <summary>
    /// Таргеты .NET: первая папка пути вида <c>net48</c>, <c>net7.0</c>, <c>net8.0-windows</c>, <c>netstandard2.0</c>.
    /// Сборки плагинов в корне архива дают <c>root</c>.
    /// </summary>
    internal static IReadOnlyList<string> DetectFrameworks(IEnumerable<string> paths)
    {
        var result = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in paths)
        {
            var parts = p.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            var tfm = parts.Take(parts.Length - 1).FirstOrDefault(s => TfmRegex().IsMatch(s));
            if (tfm is not null)
                result.Add(tfm.ToLowerInvariant());
            else if (parts.Length == 1 && (HasExt(p, ".rhp") || HasExt(p, ".gha") || HasExt(p, ".dll")))
                result.Add("root");
        }

        return result.ToList();
    }

    internal static bool IsUnsafe(string path)
    {
        var p = path.Replace('\\', '/');
        return p.StartsWith('/') || p.Contains(':') || p.Split('/').Any(s => s == "..");
    }

    private static bool HasExt(string path, string ext) => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^net(\d+(\.\d+)?|standard\d+(\.\d+)?|coreapp\d+(\.\d+)?)(-[a-z]+[\d.]*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex TfmRegex();
}
