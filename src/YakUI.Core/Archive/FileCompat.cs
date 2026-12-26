using System.Collections.Concurrent;
using System.Globalization;
using YakUI.Core.Catalog;
using YakUI.Core.Compat;
using YakUI.Core.Install;
using YakUI.Core.Versioning;

namespace YakUI.Core.Archive;

/// <summary>Главная сборка дистрибутива (0.4.19, FR-32a): среда .NET и major RhinoCommon / Grasshopper, на которую она ссылается.</summary>
public sealed record AssemblyBuild(string Path, string? Runtime, int? RhinoMajor, bool IsGrasshopper2 = false);

public enum FileFit
{
    Fits,

    /// <summary>Под .NET (Core), а Rhino на .NET Framework — не загрузит, установка недоступна.</summary>
    WrongRuntime,

    /// <summary>Под более новый Rhino — может не работать, установка разрешена.</summary>
    NewerRhino,
}

/// <summary>Итог проверки по файлу; <see cref="RhinoMajor"/> — для какого Rhino сделан («только для Rhino 8»).</summary>
public sealed record FileVerdict(FileFit Fit, string? Runtime = null, int? RhinoMajor = null);

/// <summary>
/// Проверка совместимости по содержимому <c>.yak</c> поверх метки (FR-32a). Красная метка автора не смягчается; не удалось
/// проверить — null, действует метка. Сборки только читаются (NFR-04).
/// </summary>
public sealed class FileCompat(Func<string, IReadOnlyList<AssemblyBuild>?> cached, Func<string, string?, CancellationToken, Task> inspect, Func<RhinoRelease, TargetRuntime> runtimeOf)
{
    /// <summary>Сколько версий пакета проверяется за раз при поиске обновления.</summary>
    private const int MaxVersions = 15;

    private readonly ConcurrentDictionary<string, bool> _failed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Итог по уже прочитанному файлу; null — не читался или не определить.</summary>
    public FileVerdict? Verdict(string? url, DistributionTag tag, RhinoRelease target) =>
        url is not null && cached(url) is { } builds ? Judge(builds, tag, target, runtimeOf(target)) : null;

    /// <summary>Файл прочитан или прочитать его не удалось — ждать больше нечего.</summary>
    public bool IsSettled(string? url) => url is null || _failed.ContainsKey(url) || cached(url) is not null;

    public async Task<FileVerdict?> CheckAsync(string url, string? filename, DistributionTag tag, RhinoRelease target, CancellationToken ct = default)
    {
        if (cached(url) is null)
        {
            try
            {
                await inspect(url, filename, ct).ConfigureAwait(false);
                _failed.TryRemove(url, out _);
            }
            catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or InvalidOperationException or NotSupportedException
                                          or RangeNotSupportedException or UriFormatException || (e is OperationCanceledException && !ct.IsCancellationRequested))
            {
                _failed[url] = true;
            }
        }

        return Verdict(url, tag, target);
    }

    internal static FileVerdict? Judge(IReadOnlyList<AssemblyBuild> builds, DistributionTag tag, RhinoRelease target, TargetRuntime runtime)
    {
        // Часть для Grasshopper 2 на пригодность остального не влияет (FR-57f).
        var main = builds.Where(b => !b.IsGrasshopper2).ToList();
        if (main.Count == 0)
            return null;
        var loadable = new List<AssemblyBuild>();
        var core = new List<(AssemblyBuild Build, Version Version)>();
        foreach (var b in main)
        {
            if (runtime.Runtime == DotNetRuntimeKind.NetFramework && b.Runtime is { } r && GhLinks.ParseFramework(r) is { Kind: DotNetRuntimeKind.NetCore } fw)
                core.Add((b, fw.Version));
            else
                loadable.Add(b);
        }

        if (loadable.Count == 0)
        {
            var oldest = core.MinBy(c => c.Version);
            return new FileVerdict(FileFit.WrongRuntime, string.Create(CultureInfo.InvariantCulture, $".NET {oldest.Version.Major}"),
                Math.Max(target.Major + 1, core.Min(c => c.Build.RhinoMajor ?? 0)));
        }

        // Метка с номером Rhino точнее ссылки; без номера — смотрим ссылку на RhinoCommon.
        if (tag.RhinoMajor is null && loadable.All(b => b.RhinoMajor > target.Major))
            return new FileVerdict(FileFit.NewerRhino, null, loadable.Min(b => b.RhinoMajor));
        return loadable.All(b => b.Runtime is null && b.RhinoMajor is null) ? null : new FileVerdict(FileFit.Fits);
    }

    /// <summary>
    /// Самая новая версия, подходящая цели и по метке, и по файлу, новее <paramref name="installed"/>; файлы проверяются по
    /// очереди сверху вниз до первой подходящей. null — такой нет.
    /// </summary>
    public async Task<CatalogVersion?> FindUpdateAsync(CatalogPackage package, string installed, RhinoRelease target, CancellationToken ct = default)
    {
        if (!PackageVersion.TryParse(installed, out var current))
            return null;
        foreach (var v in package.Versions.Where(v => !v.Prerelease && v.Parsed is { } p && p > current).OrderByDescending(v => v.Parsed).Take(MaxVersions))
        {
            if (Best(v, target) is not { } file)
                continue;
            var verdict = file.Url is null ? null : await CheckAsync(file.Url, file.Filename, file.Tag, target, ct).ConfigureAwait(false);
            if (verdict is null or { Fit: FileFit.Fits })
                return v;
        }

        return null;
    }

    public static CatalogFile? Best(CatalogVersion v, RhinoRelease target) =>
        v.Files is { } files ? CompatibilityRules.SelectBest(files, f => f.Tag, target) : null;
}
