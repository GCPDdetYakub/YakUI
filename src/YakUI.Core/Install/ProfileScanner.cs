using YakUI.Core.Archive;
using YakUI.Core.Cli;
using YakUI.Core.Logging;
using YakUI.Core.Platform;
using YakUI.Core.Versioning;

namespace YakUI.Core.Install;

/// <summary>Пакет в профиле Rhino: <c>&lt;профиль&gt;\&lt;Имя&gt;\&lt;Версия&gt;\</c> + <c>&lt;Имя&gt;\manifest.txt</c> (21.2).</summary>
public sealed record ProfilePackage(
    string Name,
    string Directory,
    string? ActiveVersion,
    IReadOnlyList<string> VersionDirectories,
    bool ManifestTxtMissing)
{
    /// <summary>
    /// 0.4.18: имя из <c>manifest.yml</c> активной версии — его показывает <c>yak list</c>; может отличаться от имени папки
    /// (папка «WiresRenderer 1.4.5», в списке — «WiresRenderer»). null — манифеста нет.
    /// </summary>
    public string? YakName { get; init; }

    /// <summary>Папки версий, кроме активной (FR-55: показывать отдельно).</summary>
    public IEnumerable<string> InactiveVersions =>
        VersionDirectories.Where(v => !string.Equals(v, ActiveVersion, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Сканирование профиля пакетов (FR-55, часть этапа 1 — только чтение).
/// Активная версия (FR-50): строка <c>manifest.txt</c> с обрезкой пробелов — имя папки версии без учёта регистра. Файла нет,
/// он не читается или такой папки нет: папка версии одна — она; несколько — новейшая по номеру и предупреждение в лог.
/// </summary>
public sealed class ProfileScanner
{
    private readonly IFileSystem _fs;
    private readonly IAppLog? _log;

    /// <summary>О каждом пакете предупреждаем один раз за сеанс (сканирование идёт при каждом обновлении списка).</summary>
    private readonly HashSet<string> _warned = new(StringComparer.OrdinalIgnoreCase);

    public ProfileScanner(IFileSystem fs, IAppLog? log = null)
    {
        _fs = fs;
        _log = log;
    }

    public IReadOnlyList<ProfilePackage> Scan(string profileDirectory)
    {
        if (!_fs.DirectoryExists(profileDirectory))
            return [];

        var result = new List<ProfilePackage>();
        foreach (var packageDir in _fs.EnumerateDirectories(profileDirectory))
        {
            // Временные папки встроенного установщика YakUI (FR-50) — не пакеты.
            if (Path.GetFileName(packageDir).StartsWith(".yakui-", StringComparison.OrdinalIgnoreCase))
                continue;

            var versions = _fs.EnumerateDirectories(packageDir)
                .Select(Path.GetFileName)
                .OfType<string>()
                .OrderByDescending(v => PackageVersion.TryParse(v, out var pv) ? pv : null, Comparer<PackageVersion?>.Create(CompareNullable))
                .ToList();

            var manifest = Path.Combine(packageDir, "manifest.txt");
            var hasManifest = _fs.FileExists(manifest);
            string? written = null;
            if (hasManifest)
            {
                try
                {
                    written = YakOutputParser.ParseManifestTxt(_fs.ReadAllText(manifest));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    _log?.Warning($"{manifest}: не читается ({e.Message}).");
                }
            }

            if (versions.Count == 0 && !hasManifest)
                continue; // не пакет

            // Имя папки — как на диске (регистр из manifest.txt не важен).
            var active = written is null ? null : versions.FirstOrDefault(v => string.Equals(v, written, StringComparison.OrdinalIgnoreCase));
            if (active is null && versions.Count == 1)
                active = versions[0];
            else if (active is null && versions.Count > 1)
            {
                active = versions[0]; // новейшая по номеру (список уже отсортирован)
                bool first;
                lock (_warned)
                    first = _warned.Add(packageDir + "|" + written);
                if (first)
                    _log?.Warning($"{Path.GetFileName(packageDir)}: активная версия не определена по manifest.txt ({written ?? "нет файла"}) — взята новейшая {active} из {versions.Count}.");
            }
            else if (active is null)
            {
                active = written; // папок версий нет — только запись в manifest.txt (пакет повреждён)
            }

            result.Add(new ProfilePackage(Path.GetFileName(packageDir), packageDir, active, versions, !hasManifest)
            {
                YakName = active is null ? null : YakName(Path.Combine(packageDir, active, "manifest.yml")),
            });
        }

        return result.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private string? YakName(string manifestYml)
    {
        try
        {
            return _fs.FileExists(manifestYml) ? YakManifest.Parse(_fs.ReadAllText(manifestYml).TrimStart('\uFEFF')).Name : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    private static int CompareNullable(PackageVersion? a, PackageVersion? b) =>
        a is null ? (b is null ? 0 : -1) : a.CompareTo(b);
}
