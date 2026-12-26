using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using YakUI.Core.Compat;
using YakUI.Core.Localization;
using YakUI.Core.Logging;
using YakUI.Core.Platform;
using YakUI.Core.Targets;
using YakUI.Core.Tools;

namespace YakUI.Core.Install;

/// <summary>Итог установки стороннего плагина как пакета в одну версию Rhino (FR-101b).</summary>
public sealed record ThirdPartyTargetResult(RhinoTarget Target, InstallResult? Result, string? Error);

/// <summary>
/// «В Rhino как пакет» (FR-101b, решение владельца 2026-12-13): YakUI раскладывает пакет сам, без yak — файлы по
/// <see cref="PluginLayout"/> (все подпапки сред) и <c>manifest.yml</c> из паспорта во временную папку, атомарный перенос в
/// <c>packages\&lt;N.0&gt;\&lt;Имя&gt;\&lt;Версия&gt;\</c> и <c>&lt;Имя&gt;\manifest.txt</c>, как встроенный установщик (FR-50);
/// <c>.py</c> — ещё и в <c>scripts</c> (FR-57d). Код плагина не выполняется ни на одном шаге. Готовый <c>.yak</c> (импорт
/// файла <c>.yak</c>) ставится стандартной установкой (AD-03). В реестре — источник «собран из архива» и исходный файл.
/// </summary>
public sealed class ThirdPartyPackageInstaller
{
    private readonly StandardInstaller _standard;
    private readonly InstallRegistry _registry;
    private readonly IMarkOfTheWeb _motw;
    private readonly OperationJournal? _journal;
    private readonly TimeProvider _time;

    public ThirdPartyPackageInstaller(StandardInstaller standard, InstallRegistry registry, IMarkOfTheWeb motw, OperationJournal? journal = null, TimeProvider? time = null)
    {
        _motw = motw;
        _standard = standard;
        _registry = registry;
        _journal = journal;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Запущен ли Rhino цели (пакет ставится с пометкой «ожидает перезапуска»); задаёт приложение.</summary>
    public Func<RhinoTarget, bool>? IsRunning { get; init; }

    /// <summary>Перезаписывать чужие файлы с тем же именем в <c>scripts</c> (пользователь согласился, FR-57d).</summary>
    public bool OverwriteScripts { get; set; }

    /// <summary>
    /// Метка пакета по ссылке на RhinoCommon/Grasshopper в <c>.gha</c>/<c>.rhp</c> (самая новая; как делал yak build — 21.9,
    /// 21.10: Elk → <c>rh5_1</c>). Нет ссылки — без ограничений (<c>any-any</c>).
    /// </summary>
    public static DistributionTag PredictTag(string pluginFolder)
    {
        Version? best = null;
        foreach (var f in Directory.EnumerateFiles(pluginFolder, "*", SearchOption.AllDirectories)
                     .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".gha" or ".rhp"))
        {
            try
            {
                using var stream = File.OpenRead(f);
                using var pe = new PEReader(stream);
                if (!pe.HasMetadata)
                    continue;
                var md = pe.GetMetadataReader();
                foreach (var h in md.AssemblyReferences)
                {
                    var r = md.GetAssemblyReference(h);
                    var refName = md.GetString(r.Name);
                    if ((refName.Equals("RhinoCommon", StringComparison.OrdinalIgnoreCase) || (refName.Equals("Grasshopper", StringComparison.OrdinalIgnoreCase) && r.Version.Major >= 6))
                        && (best is null || r.Version > best))
                        best = r.Version;
                }
            }
            catch (Exception e) when (e is BadImageFormatException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // не сборка .NET — пропускается
            }
        }

        return DistributionTag.Parse(best is null ? null : $"rh{best.Major}_{best.Minor}-any");
    }

    /// <summary>Метка из имени собранного файла <c>&lt;имя&gt;-&lt;версия&gt;-&lt;метка&gt;.yak</c>.</summary>
    public static DistributionTag TagOfYakFile(string file)
    {
        var parts = Path.GetFileNameWithoutExtension(file).Split('-');
        return DistributionTag.Parse(parts.Length >= 3 ? string.Join('-', parts[^2..]) : null);
    }

    /// <summary>FR-14b: сохранено для совместимости окна (пакет из архива yak больше не требует).</summary>
    public string? YakInternetProblem { get; set; }

    /// <summary>Почему версия Rhino неактивна в списке (несовместима по метке); null — можно ставить.</summary>
    public string? ProblemFor(RhinoTarget target, DistributionTag tag, bool needsYak = false)
    {
        var c = CompatibilityRules.Evaluate(tag, target.Release);
        if (c.PlatformMismatch || c.Status == CompatibilityStatus.Incompatible)
            return L.T("ThirdParty.Incompatible", $"несовместим по метке {tag.Original}");
        return null;
    }

    /// <summary>
    /// Поставить пакет во все отмеченные версии Rhino. Ошибка в одной версии не останавливает остальные.
    /// <paramref name="prepared"/> — распакованный архив (корень); <paramref name="yakFile"/> — готовый <c>.yak</c>.
    /// </summary>
    public async Task<IReadOnlyList<ThirdPartyTargetResult>> InstallAsync(
        string? prepared, string? yakFile, PluginPassport passport, IReadOnlyList<RhinoTarget> targets, InstallSource origin, string sourceFile,
        CancellationToken ct = default)
    {
        var results = new List<ThirdPartyTargetResult>();
        var plan = yakFile is null && prepared is not null ? PluginLayout.Plan(prepared, LayoutKind.Package) : null;
        var tag = prepared is not null ? PredictTag(prepared) : DistributionTag.Parse(null);
        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                InstallResult r;
                IReadOnlyList<string> links = [];
                if (yakFile is not null)
                {
                    r = await _standard.InstallAsync(new InstallRequest(target, passport.Name, passport.Version, yakFile, TagOfYakFile(yakFile)), ct).ConfigureAwait(false);
                    JournalUnblocked(r.Name, r.Version, r.VersionDirectory, ThirdPartyPlugin.Unblock(r.VersionDirectory, _motw));
                }
                else
                {
                    (r, links) = InstallLayout(plan ?? throw new InstallFailedException(L.T("FileImport.72", $"В архиве нет .gha, .ghpy, .rhp или .ghuser.")), passport, target, tag);
                }

                _registry.Add(new InstallRecord(0, StandardInstaller.TargetKey(target), r.Name, r.Version, r.VersionDirectory, r.Method, null, _time.GetUtcNow())
                {
                    Source = yakFile is null ? InstallSource.Built : origin,
                    SourceFile = sourceFile,
                    Links = links,
                });
                results.Add(new ThirdPartyTargetResult(target, r, null));
            }
            catch (Exception e) when (e is InstallFailedException or YakUI.Core.Cli.YakCliException or IOException or UnauthorizedAccessException)
            {
                _journal?.Write("install", $"{passport.Name} {passport.Version} → Rhino {target.Major}", "error", details: new { error = e.Message, sourceFile });
                results.Add(new ThirdPartyTargetResult(target, null, e.Message));
            }
        }

        return results;
    }

    private void JournalUnblocked(string name, string version, string folder, int files)
    {
        if (files > 0)
            _journal?.Write("unblock", $"{name} {version}", "ok", details: new { folder, files, message = L.T("CustomInstaller.Unblocked", $"Метка Mark-of-the-Web снята с {files} файлов.") });
    }

    /// <summary>Пакет из архива в профиль цели — без yak и без выполнения кода плагина (FR-101b).</summary>
    private (InstallResult Result, IReadOnlyList<string> Links) InstallLayout(PluginLayoutPlan plan, PluginPassport passport, RhinoTarget target, DistributionTag tag)
    {
        if (ProblemFor(target, tag) is { } problem)
            throw new InstallFailedException(problem);
        using var rir = RirLock.Enter(); // FR-57b
        var warnings = new List<string>(plan.Warnings);
        var icon = PluginLayout.Icon(plan);
        var unblocked = 0;
        var built = BuiltInInstaller.InstallPrepared(temp =>
        {
            PluginLayout.CopyTo(plan, temp);
            // FR-101d: File.Copy переносит и поток Zone.Identifier — с копий он снимается, исходные файлы не меняются.
            unblocked = ThirdPartyPlugin.Unblock(temp, _motw);
            File.WriteAllText(Path.Combine(temp, "manifest.yml"), ThirdPartyPlugin.ManifestYaml(passport, icon), new System.Text.UTF8Encoding(false));
        }, target.UserPackagesDirectory, passport.Name, passport.Version);
        var ours = _registry.All().SelectMany(x => x.Links).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var scripts = PythonModules.Copy(target, plan.PythonModules, ours, OverwriteScripts, warnings, _motw);
        JournalUnblocked(built.Name, built.Version, built.VersionDirectory, unblocked);
        var running = IsRunning?.Invoke(target) ?? false;
        _journal?.Write("install", $"{built.Name} {built.Version} → Rhino {target.Major}", "package-from-archive",
            details: new { dir = built.VersionDirectory, tag = tag.Original, icon, scripts, warnings });
        return (new InstallResult(InstallMethod.BuiltIn, built.Name, built.Version, built.VersionDirectory, true, running, null, warnings), scripts);
    }
}
