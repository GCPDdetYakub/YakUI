using YakUI.Core.Cli;
using YakUI.Core.Targets;
using YakUI.Core.Tools;
using YakUI.Core.Localization;

namespace YakUI.Core.Install;

public enum InstalledScope
{
    /// <summary>Профиль текущего пользователя: <c>%APPDATA%\McNeel\Rhinoceros\packages\&lt;N.0&gt;</c>.</summary>
    User,

    /// <summary>Профиль «для всех пользователей»: <c>%ProgramData%\McNeel\Rhinoceros\&lt;N.0&gt;\Packages</c>, только чтение.</summary>
    AllUsersReadOnly,

    /// <summary>Пользовательская папка с регистрацией (FR-42…FR-44).</summary>
    Custom,

    /// <summary>«Только распаковать» (FR-45).</summary>
    Unpacked,
}

public enum DiscrepancyKind
{
    /// <summary>Есть в профиле, нет в <c>yak list</c>.</summary>
    MissingInYakList,

    /// <summary>Есть в <c>yak list</c>, нет в профиле пользователя.</summary>
    MissingInProfile,

    /// <summary>Активная версия в <c>manifest.txt</c> отличается от <c>yak list</c>.</summary>
    VersionMismatch,
}

public sealed record Discrepancy(string Name, DiscrepancyKind Kind, string? ProfileVersion, string? YakVersion);

/// <summary>Установленное для одной цели (FR-55, этап 1 — только чтение).</summary>
public sealed record InstalledReport(
    RhinoTarget Target,
    IReadOnlyList<ProfilePackage> UserPackages,
    IReadOnlyList<ProfilePackage> AllUsersPackages,
    YakTool? Yak,
    YakListResult? YakList,
    string? YakListProblem,
    IReadOnlyList<Discrepancy> Discrepancies);

/// <summary>
/// Сводит сканирование профилей и <c>yak list</c> yak-а цели и подсвечивает расхождения (FR-55).
/// Без подходящего yak работает только сканирование (AD-10).
/// </summary>
public sealed class InstalledPackagesService
{
    private readonly ProfileScanner _scanner;
    private readonly YakToolLibrary _library;

    public InstalledPackagesService(ProfileScanner scanner, YakToolLibrary library)
    {
        _scanner = scanner;
        _library = library;
    }

    public async Task<InstalledReport> GetAsync(RhinoTarget target, CancellationToken ct = default)
    {
        var folders = Folders(target);
        var (yak, list, problem) = await ListAsync(target, null, ct).ConfigureAwait(false);
        return folders with { Yak = yak, YakList = list, YakListProblem = problem, Discrepancies = list is null ? [] : Compare(folders.UserPackages, list) };
    }

    /// <summary>0.4.17: только папки профилей — без yak, сразу.</summary>
    public InstalledReport Folders(RhinoTarget target) =>
        new(target, _scanner.Scan(target.UserPackagesDirectory), _scanner.Scan(target.AllUsersPackagesDirectory), null, null, null, []);

    /// <summary><c>yak list</c> yak-а цели; <paramref name="timeout"/> — предел ожидания (null — по умолчанию).</summary>
    public async Task<(YakTool? Yak, YakListResult? List, string? Problem)> ListAsync(RhinoTarget target, TimeSpan? timeout, CancellationToken ct)
    {
        var yak = _library.SelectFor(target.Major);
        YakListResult? list = null;
        string? problem = null;
        if (yak is null)
        {
            problem = L.T("InstalledPackagesService.81", $"Нет пригодного yak, привязанного к Rhino {target.Major}: показано только содержимое профиля.");
        }
        else
        {
            try
            {
                list = await _library.ListInstalledAsync(yak, target, ct, timeout).ConfigureAwait(false);
            }
            catch (Exception e) when (e is YakCliException or YakBindingException)
            {
                problem = e.Message;
            }
        }

        return (yak, list, problem);
    }

    /// <summary>
    /// Сверка папок профиля с <c>yak list</c>. Пакет ищется по имени папки, затем по имени из <c>manifest.yml</c>
    /// (<see cref="ProfilePackage.YakName"/>): yak показывает имя из манифеста, иначе одна установка давала две строки (0.4.18).
    /// </summary>
    internal static IReadOnlyList<Discrepancy> Compare(IReadOnlyList<ProfilePackage> profile, YakListResult list)
    {
        var result = new List<Discrepancy>();
        var left = list.Packages.ToList();

        YakListEntry? Take(string? name, string? version)
        {
            var same = left.Where(y => string.Equals(y.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            var found = same.FirstOrDefault(y => string.Equals(y.Version, version, StringComparison.OrdinalIgnoreCase)) ?? same.FirstOrDefault();
            if (found is not null)
                left.Remove(found);
            return found;
        }

        // Сначала точные имена папок — чтобы псевдоним не забрал чужую строку.
        var matched = profile.Select(p => (Package: p, Yak: Take(p.Name, p.ActiveVersion))).ToList();
        foreach (var (p, exact) in matched)
        {
            var y = exact ?? Take(p.YakName, p.ActiveVersion);
            if (y is null)
                result.Add(new Discrepancy(p.Name, DiscrepancyKind.MissingInYakList, p.ActiveVersion, null));
            else if (!string.Equals(p.ActiveVersion, y.Version, StringComparison.OrdinalIgnoreCase))
                result.Add(new Discrepancy(p.Name, DiscrepancyKind.VersionMismatch, p.ActiveVersion, y.Version));
        }

        // Имя, которое носит хоть одна папка (сама или по манифесту), — не «нет в профиле», даже если yak перечислил его дважды.
        var known = new HashSet<string>(profile.SelectMany(p => new[] { p.Name, p.YakName }).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        foreach (var y in left.Where(y => !known.Contains(y.Name)))
            result.Add(new Discrepancy(y.Name, DiscrepancyKind.MissingInProfile, null, y.Version));

        return result;
    }
}
