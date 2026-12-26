using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using YakUI.App.Resources;
using YakUI.Core.Api;
using YakUI.Core.Compat;
using YakUI.Core.Versioning;

namespace YakUI.App.ViewModels;

/// <summary>Действия над несколькими пакетами каталога (FR-110g, п. 5): установка и скачивание по очереди.</summary>
public sealed partial class PackageCardViewModel
{
    [ObservableProperty]
    private bool _isBulkRunning;

    /// <summary>Итог «Установить выбранные» / «Скачать выбранные» — по строке на пакет.</summary>
    [ObservableProperty]
    private string? _bulkMessage;

    /// <summary>Версия для текущей Rhino (как в каталоге) и лучший дистрибутив (раздел 17); null — подходящего нет.</summary>
    private Task<(PackageVersionInfo Info, PackageDistribution Best)?> PickAsync(CatalogItemViewModel item, RhinoRelease target) =>
        PickAsync(item.Name, item.Entry.TargetVersion, target);

    /// <summary>Нужная версия, если есть на сервере; иначе самая новая по номеру (не пре-релиз).</summary>
    private async Task<(PackageVersionInfo Info, PackageDistribution Best)?> PickAsync(string name, string? version, RhinoRelease target)
    {
        var versions = (await _source.GetVersionsAsync(name, CancellationToken.None)).Value;
        var info = versions.FirstOrDefault(v => version is not null && YakUI.Core.Install.BuiltInInstaller.SameVersion(v.Version, version))
                   ?? versions.Where(v => !v.Prerelease).MaxBy(v => PackageVersion.TryParse(v.Version, out var p) ? p : null,
                       Comparer<PackageVersion?>.Create((a, b) => a is null ? (b is null ? 0 : -1) : a.CompareTo(b)));
        if (info is null)
            return null;
        // 0.4.19 (FR-32a): файл не подходит цели — следующая версия вниз.
        if (CompatibilityRules.SelectBest(info.Distributions, d => d.Tag, target)?.Url is null)
            return null;
        static PackageVersion? Number(PackageVersionInfo v) => PackageVersion.TryParse(v.Version, out var p) ? p : null;
        var lower = Number(info) is not { } top ? []
            : versions.Where(v => !v.Prerelease && Number(v) is { } p && p < top).OrderByDescending(v => Number(v)!).ToList();
        foreach (var v in lower.Prepend(info).Take(15))
        {
            if (CompatibilityRules.SelectBest(v.Distributions, d => d.Tag, target) is { Url: { } url } best
                && await _source.CheckFileAsync(url, best.Filename, best.Tag, target, CancellationToken.None) is not { Fit: YakUI.Core.Archive.FileFit.WrongRuntime })
                return (v, best);
        }

        return null;
    }

    /// <summary>
    /// FR-106: пакет из списка «Поделиться» — из каталога; версии на сервере нет — самая новая (в итоге — пометка).
    /// Возвращает строку итога.
    /// </summary>
    internal async Task<string> InstallByNameAsync(string name, string? version, RhinoRelease target)
    {
        try
        {
            if (await PickAsync(name, version, target) is not { } pick)
                return string.Format(CultureInfo.CurrentCulture, Strings.Cat_BulkSkipped, name);
            var r = await _source.InstallAsync(new CardInstallRequest(name, pick.Info.Version, pick.Best, pick.Info.CreatedAt, target), CancellationToken.None);
            var line = FormatInstall(r);
            return version is not null && !YakUI.Core.Install.BuiltInInstaller.SameVersion(version, pick.Info.Version)
                ? line + " " + string.Format(CultureInfo.CurrentCulture, Strings.Share_VersionReplaced, version)
                : line;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return name + ": " + string.Format(CultureInfo.CurrentCulture, Strings.Card_InstallFailed, e.Message);
        }
    }

    /// <summary>Подтверждение установки отмеченных (заголовок, текст); null — без окна (тесты).</summary>
    public Func<string, string, Task<bool>>? ConfirmMany { get; set; }

    /// <summary>
    /// «Установить отмеченные»: подбор версии для выбранной Rhino, окно со списком (несовместимые — пропуск с причиной),
    /// затем по очереди. Возвращает имена установленных пакетов.
    /// </summary>
    internal async Task<IReadOnlyList<string>> InstallManyAsync(IReadOnlyList<CatalogItemViewModel> items, RhinoRelease? target)
    {
        if (target is not { } release || !_source.IsInstallableTarget(release))
        {
            BulkMessage = Strings.Cat_BulkNoTarget;
            return [];
        }

        IsBulkRunning = true;
        var lines = new List<string>();
        var installed = new List<string>();
        try
        {
            var picks = new List<(CatalogItemViewModel Item, PackageVersionInfo Info, PackageDistribution Best)>();
            var skipped = new List<string>();
            foreach (var item in items)
            {
                try
                {
                    if (await PickAsync(item, release) is { } pick)
                        picks.Add((item, pick.Info, pick.Best));
                    else
                        skipped.Add(string.Format(CultureInfo.CurrentCulture, Strings.Cat_BulkSkipped, item.Name));
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    skipped.Add(item.Name + ": " + e.Message);
                }
            }

            if (picks.Count == 0)
            {
                BulkMessage = string.Join(Environment.NewLine, [Strings.Cat_InstallNone, .. skipped]);
                return [];
            }

            if (ConfirmMany is { } confirm)
            {
                var text = new System.Text.StringBuilder();
                text.AppendLine(string.Format(CultureInfo.CurrentCulture, Strings.Cat_InstallConfirm,
                    "Rhino " + string.Create(CultureInfo.InvariantCulture, $"{release.Major}.{release.Minor}")));
                foreach (var p in picks)
                    text.AppendLine("  " + p.Item.Name + " " + p.Info.Version);
                if (skipped.Count > 0)
                {
                    text.AppendLine();
                    text.AppendLine(Strings.Cat_InstallConfirmSkipped);
                    foreach (var line in skipped)
                        text.AppendLine("  " + line);
                }

                if (!await confirm(Strings.Cat_InstallConfirmTitle, text.ToString().TrimEnd()))
                    return [];
            }

            lines.AddRange(skipped);
            foreach (var (item, info, best) in picks)
            {
                try
                {
                    var r = await _source.InstallAsync(new CardInstallRequest(item.Name, info.Version, best, info.CreatedAt, release), CancellationToken.None);
                    lines.Add(FormatInstall(r));
                    // ошибка — исключение; результат — установлено
                    installed.Add(item.Name);
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    lines.Add(item.Name + ": " + string.Format(CultureInfo.CurrentCulture, Strings.Card_InstallFailed, e.Message));
                }
            }
        }
        finally
        {
            IsBulkRunning = false;
        }

        BulkMessage = string.Join(Environment.NewLine, lines);
        return installed;
    }

    internal async Task DownloadManyAsync(IReadOnlyList<CatalogItemViewModel> items, RhinoRelease? target)
    {
        if (target is not { } rel)
        {
            BulkMessage = Strings.Cat_BulkNoTarget;
            return;
        }

        IsBulkRunning = true;
        var lines = new List<string>();
        try
        {
            foreach (var item in items)
            {
                try
                {
                    if (await PickAsync(item, rel) is not { } pick)
                    {
                        lines.Add(string.Format(CultureInfo.CurrentCulture, Strings.Cat_BulkSkipped, item.Name));
                        continue;
                    }

                    var d = pick.Best;
                    var file = d.Filename ?? Path.GetFileName(new Uri(d.Url!).LocalPath);
                    _source.Download(new YakUI.Core.Downloads.DownloadRequest(d.Url!, file, item.Name, pick.Info.Version, d.Tag.Original, d.Size, pick.Info.CreatedAt));
                    lines.Add(string.Format(CultureInfo.CurrentCulture, Strings.Card_DownloadQueued, file));
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    lines.Add(item.Name + ": " + e.Message);
                }
            }
        }
        finally
        {
            IsBulkRunning = false;
        }

        BulkMessage = string.Join(Environment.NewLine, lines);
    }
}
