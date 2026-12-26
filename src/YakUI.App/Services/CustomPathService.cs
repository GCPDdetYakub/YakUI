using System.Globalization;
using YakUI.App.Resources;
using YakUI.App.ViewModels;
using YakUI.Core.Api;
using YakUI.Core.Compat;
using YakUI.Core.Downloads;
using YakUI.Core.Install;
using YakUI.Core.Logging;
using YakUI.Core.Platform;
using YakUI.Core.Settings;
using YakUI.Core.Targets;

namespace YakUI.App.Services;

/// <summary>Зависимости службы пользовательского пути (в приложении — AppHost; в тестах — фейки).</summary>
public sealed record CustomPathDeps(
    CustomInstaller Installer,
    StandardInstaller Standard,
    InstallRegistry Registry,
    ProfileScanner Scanner,
    IPackageFiles Files,
    IFileSystem FileSystem,
    IMarkOfTheWeb Motw,
    IRhinoInstallerEngine RhinoInstaller,
    IDialogService Dialogs,
    AppSettings Settings,
    Action Save,
    Func<IReadOnlyList<RhinoTarget>> Targets,
    Func<InstallOptionsViewModel, Task<InstallChoice?>> ShowOptions,
    Func<Func<CancellationToken, Task>, string, Task> RunInBackground,
    Action Rescan,
    Func<string, bool> OpenFolder,
    Func<Task<string?>>? PickFolder = null,
    Func<string, Task>? CopyToClipboard = null)
{
    /// <summary>Сборка и установка стороннего плагина как пакета (FR-101b); null — режим недоступен (тесты).</summary>
    public ThirdPartyPackageInstaller? Packages { get; init; }

    /// <summary>0.4.16: в Корзину (части колоды при удалении плагина); null — тесты.</summary>
    public Action<string>? Recycle { get; init; }

    /// <summary>0.4.19: одинаковые компоненты, часть для Grasshopper 2, версии Rhino для Libraries; null — тесты.</summary>
    public PluginSwitches? Switches { get; init; }

    /// <summary>0.4.19 (FR-32a): самая новая версия, подходящая и по файлу; null — только по метке (тесты).</summary>
    public Func<IReadOnlyList<YakUI.Core.Api.PackageVersionInfo>, RhinoTarget, CancellationToken, Task<(YakUI.Core.Api.PackageVersionInfo Version, YakUI.Core.Api.PackageDistribution Distribution)?>>? Suitable { get; init; }

    /// <summary>yak для версии Rhino (FR-13); null — нет.</summary>
    public Func<int, YakUI.Core.Tools.YakTool?> YakFor { get; init; } = _ => null;

    /// <summary>Есть ли пакет с таким именем в каталоге Rhino Packages (предупреждение FR-101b).</summary>
    public Func<string, bool> InCatalog { get; init; } = _ => false;

    /// <summary>Распознавание .yak пакета каталога (FR-101c); null — не распознаётся (тесты).</summary>
    public YakFileRecognizer? Recognizer { get; init; }

    /// <summary>Журнал ошибок импорта и установки (в тестах — null).</summary>
    public YakUI.Core.Logging.IAppLog? Log { get; init; }

    /// <summary>Временная папка разбора импорта.</summary>
    public string WorkDirectory { get; init; } = Path.Combine(Path.GetTempPath(), "YakUI-import");
}

/// <summary>
/// Пользовательский путь в приложении (этап 3): окно режима установки (FR-40, FR-45), установка из каталога в свою папку
/// (FR-42…FR-44), импорт файла (FR-101…FR-103, 13a), удаление по реестру (FR-46) и смена версии (FR-49), двойная
/// установка (FR-47). Последняя папка цели запоминается (FR-40).
/// Вызывается из потока интерфейса: после ожиданий продолжение возвращается в него (окна, диалоги, сообщения), поэтому
/// <c>ConfigureAwait(false)</c> здесь не используется; тяжёлая работа идёт внутри <c>RunInBackground</c> (Task.Run).
/// </summary>
public sealed class CustomPathService
{
    private readonly CustomPathDeps _d;

    public CustomPathService(CustomPathDeps deps) => _d = deps;

    public IReadOnlyList<CustomRoot> Roots => _d.Settings.CustomRoots ?? [];

    public string? LastRoot(RhinoTarget t) => (_d.Settings.LastCustomRoot ?? []).GetValueOrDefault(StandardInstaller.TargetKey(t));

    private void RememberRoot(RhinoTarget t, string root)
    {
        (_d.Settings.LastCustomRoot ??= [])[StandardInstaller.TargetKey(t)] = root;
        _d.Save();
    }

    public bool InStandardProfile(RhinoTarget t, string name) =>
        _d.Scanner.Scan(t.UserPackagesDirectory).Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public bool InCustomPath(RhinoTarget t, string name) =>
        _d.Registry.Custom().Any(r => r.Mode == InstallMode.Custom && r.TargetKey == StandardInstaller.TargetKey(t) && r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Окно установки; null — отмена.</summary>
    public Task<InstallChoice?> ChooseAsync(RhinoTarget target, string package, string version, DistributionTag? tag, bool standardAllowed,
        IReadOnlyList<string>? runtimeFolders = null) =>
        _d.ShowOptions(new InstallOptionsViewModel(new InstallOptionsContext(target, package, version, tag, standardAllowed,
            InStandardProfile(target, package), InCustomPath(target, package), _d.Targets(), Roots, LastRoot(target))
        {
            RuntimeFolders = runtimeFolders ?? [],
        }, _d.PickFolder));

    /// <summary>Пакет из каталога — в свою папку или «только распаковать».</summary>
    public async Task<UninstallOutcome> InstallFromCatalogAsync(RhinoTarget target, CardInstallRequest req, InstallChoice choice)
    {
        RememberRoot(target, choice.Root!);
        var d = req.Distribution;
        CustomInstallResult? r = null;
        await _d.RunInBackground(ct => WithProgress(req.Package, ct, async (progress, downloadToken) =>
        {
            var file = await _d.Files.GetFileAsync(new DownloadRequest(d.Url!, d.Filename ?? Path.GetFileName(new Uri(d.Url!).LocalPath),
                req.Package, req.Version, d.Tag.Original, d.Size, req.PublishedAt), progress?.AsDownloadProgress(), downloadToken);
            progress?.Installing();
            r = _d.Installer.Install(new CustomInstallRequest(target, choice.Root!, req.Package, req.Version, choice.Mode, YakFile: file.Path, Sha256: file.Sha256,
                Runtime: choice.Runtime, ScriptTargets: choice.ScriptTargets ?? _d.Targets()) { SkipMajors = choice.SkipMajors });
            _d.Files.Release(file); // FR-37c
        }), string.Format(CultureInfo.CurrentCulture, Strings.Card_Installing, req.Package, req.Version));
        RememberMajors(choice, r!);
        _d.Rescan();
        await ShowRhpInstructionAsync(r!);
        return new UninstallOutcome(true, Format(r!));
    }

    /// <summary>Импорт файла (FR-101): цель — выбранная установленная версия Rhino.</summary>
    public async Task<UninstallOutcome?> ImportAsync(string file, RhinoTarget? target)
    {
        var plan = FileImport.Plan(file, _d.FileSystem, _d.Motw);
        if (plan.Kind == ImportKind.RhinoInstaller)
        {
            if (_d.RhinoInstaller.Find() is not { } rhiexec)
                return new UninstallOutcome(false, Strings.Imp_NoRhiexec);
            if (!await _d.Dialogs.ConfirmAsync(Strings.Imp_Title, string.Format(CultureInfo.CurrentCulture, Strings.Imp_RhiConfirm, Path.GetFileName(file), rhiexec), Strings.Imp_RhiButton))
                return null;
            return _d.RhinoInstaller.Launch(file)
                ? new UninstallOutcome(true, string.Format(CultureInfo.CurrentCulture, Strings.Imp_RhiLaunched, Path.GetFileName(file)))
                : new UninstallOutcome(false, Strings.Imp_NoRhiexec);
        }

        if (plan.Problem is { } problem)
            return new UninstallOutcome(false, string.Format(CultureInfo.CurrentCulture, Strings.Imp_Failed, Path.GetFileName(file), problem));
        if (target is null)
            return new UninstallOutcome(false, Strings.Imp_NeedTarget);

        // FR-101c: .yak пакета каталога — как пакет каталога (выбор версий Rhino, источник Package Manager), без трёх режимов.
        if (plan.Kind == ImportKind.Yak && _d.Packages is not null && _d.Recognizer is not null
            && await CatalogYakImportAsync(plan, file, target) is { } recognized)
            return recognized.Outcome;

        // FR-101e: любой другой источник — одно окно стороннего плагина, в том числе без сборок (houGh) и одиночный файл.
        return (await ThirdPartyImportAsync(plan, file, target)).Outcome;
    }

    /// <summary>Итог стороннего импорта; null внутри — отмена пользователем.</summary>
    private sealed record Handled(UninstallOutcome? Outcome);

    /// <summary>
    /// FR-101c: .yak распознан как пакет каталога (SHA-256 загрузки YakUI или имя, версия и размер дистрибутива на сервере;
    /// без сети — по кэшу каталога, «не проверено с сервером»). null — не распознан: сторонний импорт.
    /// </summary>
    private async Task<Handled?> CatalogYakImportAsync(ImportPlan plan, string file, RhinoTarget target)
    {
        RecognizedYak? found = null;
        try
        {
            await _d.RunInBackground(async ct => found = await _d.Recognizer!.RecognizeAsync(file, plan.Name, plan.Version, ct),
                string.Format(CultureInfo.CurrentCulture, Strings.Imp_Recognizing, Path.GetFileName(file)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _d.Log?.Error($"Распознавание .yak {file}: {e.Message}", e);
            return null;
        }

        if (found is null)
            return null;
        _d.Log?.Info($"{Path.GetFileName(file)}: пакет каталога {found.Name} {found.Version} ({found.How}).");
        var tag = found.Tag ?? TagOfYak(file) ?? DistributionTag.Parse(null);
        var options = _d.Targets().Select(t => new TargetOption(t, _d.Packages!.ProblemFor(t, tag, needsYak: false))).ToList();
        var unverified = found.How == YakRecognition.Unverified;
        var choice = await _d.ShowOptions(new InstallOptionsViewModel(new InstallOptionsContext(target, found.Name, found.Version, tag, true,
            InStandardProfile(target, found.Name), InCustomPath(target, found.Name), _d.Targets(), Roots, LastRoot(target))
        {
            GhLibrariesAllowed = true, // FR-101c: все три режима
            HasRhp = Contains(file, ".rhp"),
            HasUserObjects = Contains(file, ".ghuser"),
            IsMarked = ThirdPartyPlugin.IsMarked(file, _d.Motw),
            ThirdParty = new ThirdPartyInfo(null, options, found.Name) { IsYak = true, IsCatalog = true, IsUnverified = unverified },
        }, _d.PickFolder));
        if (choice is null)
            return new Handled(null);

        // FR-101c: Libraries или своя папка — как любой .yak, без проверки обновлений (manual).
        if (choice.Mode is InstallMode.GhLibraries or InstallMode.Custom)
        {
            try
            {
                if (choice.Mode == InstallMode.Custom)
                    RememberRoot(target, choice.Root!);
                CustomInstallResult? r = null;
                await _d.RunInBackground(ct =>
                {
                    r = _d.Installer.Install(new CustomInstallRequest(target, choice.Root!, found.Name, found.Version, choice.Mode,
                        YakFile: file, Source: InstallSource.File, SourceFile: file, Runtime: choice.Runtime, ScriptTargets: choice.ScriptTargets ?? _d.Targets()) { SkipMajors = choice.SkipMajors });
                    return Task.CompletedTask;
                }, string.Format(CultureInfo.CurrentCulture, Strings.Imp_Running, Path.GetFileName(file)));
                RememberMajors(choice, r!);
                _d.Rescan();
                return new Handled(new UninstallOutcome(true, Format(r!)));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                _d.Log?.Error($"Пакет каталога из файла не как пакет: {e.Message}", e);
                return new Handled(new UninstallOutcome(false, string.Format(CultureInfo.CurrentCulture, Strings.Imp_Failed, Path.GetFileName(file), e.Message)));
            }
        }

        try
        {
            var passport = new PluginPassport(found.Name, found.Version, PluginVersionSource.Grasshopper, null, [], null);
            if (await AskSwitchesAsync(choice.Targets, found.Name, file) is not { } decisions)
                return new Handled(null);
            IReadOnlyList<ThirdPartyTargetResult>? results = null;
            await _d.RunInBackground(async ct => results = await _d.Packages!.InstallAsync(null, file, passport, choice.Targets,
                    unverified ? InstallSource.CatalogUnverified : InstallSource.Catalog, file, ct),
                string.Format(CultureInfo.CurrentCulture, Strings.Card_Installing, found.Name, found.Version));
            _d.Rescan();
            var lines = results!.Select(r => r.Result is { } ir
                ? string.Format(CultureInfo.CurrentCulture, Strings.Imp_PackageInstalled, ir.Name, ir.Version, r.Target.DisplayName, ir.VersionDirectory)
                  + (ir.PendingRestart ? " " + Strings.Inst_StatusPendingRestart : "") + ApplySwitches(decisions, r.Target, ir)
                : string.Format(CultureInfo.CurrentCulture, Strings.Imp_PackageFailed, r.Target.DisplayName, r.Error, found.Name)).ToList();
            return new Handled(new UninstallOutcome(results!.All(r => r.Result is not null), string.Join(Environment.NewLine, lines)));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _d.Log?.Error($"Установка пакета каталога из файла: {e.Message}", e);
            return new Handled(new UninstallOutcome(false, string.Format(CultureInfo.CurrentCulture, Strings.Imp_Failed, Path.GetFileName(file), e.Message)));
        }
    }

    /// <summary>
    /// FR-101c: при запуске с сетью — проверить установки «не проверено с сервером»: размер совпал — пакет каталога,
    /// не совпал (или файла нет) — сторонний; сети по-прежнему нет — оставить до следующего запуска.
    /// </summary>
    public async Task<int> RecheckUnverifiedAsync(CancellationToken ct = default)
    {
        if (_d.Recognizer is null)
            return 0;
        var changed = 0;
        foreach (var rec in _d.Registry.All().Where(r => r.Source == InstallSource.CatalogUnverified))
        {
            var ok = rec.SourceFile is null ? false : await _d.Recognizer.RecheckAsync(rec.SourceFile, rec.Name, rec.Version, ct);
            if (ok is null)
                continue;
            _d.Registry.Add(rec with { Source = ok.Value ? InstallSource.Catalog : InstallSource.File });
            _d.Log?.Info($"{rec.Name} {rec.Version}: проверка с сервером — {(ok.Value ? "пакет каталога" : "не совпал, сторонний")}.");
            changed++;
        }

        return changed;
    }

    /// <summary>
    /// Сторонний плагин (FR-101b): разбор (папка плагина, <c>yak spec</c> yak-ом текущей цели, паспорт, предсказанная метка),
    /// окно с тремя режимами (FR-101e), ОВ-20 (тот же <c>.gha</c> уже стоит), установка. Сборок может не быть (houGh: только
    /// <c>.ghuser</c> и <c>.py</c>) — имя и версия тогда по имени архива.
    /// </summary>
    private async Task<Handled> ThirdPartyImportAsync(ImportPlan plan, string file, RhinoTarget target)
    {
        string? prepared = null;
        try
        {
            string? pluginFolder = null;
            PluginPassport? passport = null;
            DistributionTag tag;
            var isYak = plan.Kind == ImportKind.Yak;
            if (!isYak)
            {
                prepared = FileImport.Prepare(plan, _d.WorkDirectory);
                pluginFolder = ThirdPartyPlugin.PluginFolder(prepared);
                // FR-101b, безопасность: паспорт — только чтением файлов (имя, версия и дата сборки из заголовка, литералы IL);
                // код плагина не выполняется ни на одном шаге, yak spec / yak build не вызываются.
                passport = ThirdPartyPlugin.PassportOf(plan, prepared, DateTime.Today, _d.FileSystem.GetFileVersion);
                tag = ThirdPartyPackageInstaller.PredictTag(prepared);
            }
            else
            {
                tag = TagOfYak(file) ?? DistributionTag.Parse(null);
            }

            // Имя (FR-101b): тот же .gha уже стоит пакетом под другим именем — предложить то же имя; совпадение с каталогом — предупреждение.
            var ghaNames = pluginFolder is null ? [] : ThirdPartyPlugin.GhaFiles(pluginFolder).Select(Path.GetFileName).OfType<string>().ToList();
            var notes = new List<string>();
            string? installedVersion = null;
            if (passport is not null)
            {
                // FR-101b: тот же .gha уже стоит пакетом в этой версии Rhino — его версия (для «меньше установленной»).
                installedVersion = ThirdPartyPlugin.FindSameGha(ghaNames, target, _d.Scanner, _d.Registry)
                    .FirstOrDefault(l => l.Mode == InstallMode.Standard)?.Version;
                var installedPackage = _d.Targets()
                    .SelectMany(t => ThirdPartyPlugin.FindSameGha(ghaNames, t, _d.Scanner, _d.Registry))
                    .FirstOrDefault(l => l.Mode == InstallMode.Standard);
                if (installedPackage is not null)
                {
                    if (!installedPackage.Package.Equals(passport.Name, StringComparison.OrdinalIgnoreCase))
                        notes.Add(string.Format(CultureInfo.CurrentCulture, Strings.Imp_SameGhaName, installedPackage.Package, installedPackage.GhaFile, passport.Name));
                    // Новая версия того же пакета: пустые поля — из установленной версии, найденные у этой — не затираются.
                    passport = ThirdPartyPlugin.FillFrom(passport with { Name = installedPackage.Package }, ThirdPartyPlugin.ReadManifest(installedPackage.Path));
                }

                if (_d.InCatalog(passport.Name))
                    notes.Add(string.Format(CultureInfo.CurrentCulture, Strings.Imp_CatalogName, passport.Name));
            }

            var options = _d.Targets().Select(t => new TargetOption(t, _d.Packages!.ProblemFor(t, tag))).ToList();
            var librariesName = pluginFolder is null ? plan.Name : ThirdPartyPlugin.NameFromFiles(pluginFolder, plan.Name);
            var name = passport?.Name ?? plan.Name;
            var version = passport?.Version ?? plan.Version;
            var choice = await _d.ShowOptions(new InstallOptionsViewModel(new InstallOptionsContext(target, name, version, isYak ? tag : null, isYak,
                InStandardProfile(target, name), InCustomPath(target, name), _d.Targets(), Roots, LastRoot(target))
            {
                RuntimeFolders = plan.RuntimeFolders,
                Dependencies = plan.Dependencies,
                GhLibrariesAllowed = true, // FR-101a: и для .yak — файлы прямо в Libraries\<Имя>\, без .ghlink
                HasRhp = Contains(prepared ?? file, ".rhp"),
                HasUserObjects = Contains(prepared ?? file, ".ghuser"),
                IsMarked = ThirdPartyPlugin.IsMarked(file, _d.Motw),
                ThirdParty = new ThirdPartyInfo(passport, options, librariesName)
                {
                    Notes = notes,
                    IsYak = isYak,
                    InstalledVersion = installedVersion,
                    BuildDateVersion = pluginFolder is null ? null : ThirdPartyPlugin.VersionFromFiles(pluginFolder, plan.Kind is ImportKind.GhAssembly or ImportKind.RhinoPlugin, DateTime.Today).Version,
                },
            }, _d.PickFolder));
            if (choice is null)
                return new Handled(null);

            // 13a: найденные рядом сборки пользователь решил не копировать.
            if (!choice.IncludeDependencies && prepared is not null)
            {
                foreach (var dep in plan.Dependencies.Found)
                    File.Delete(Path.Combine(prepared, Path.GetFileName(dep)));
            }

            // ОВ-20: тот же .gha уже стоит в цели — где и какая версия; «Всё равно установить» / «Отмена» (по умолчанию «Отмена»).
            var checkTargets = choice.Mode == InstallMode.Standard ? choice.Targets : [target];
            var already = checkTargets.SelectMany(t => ThirdPartyPlugin.FindSameGha(ghaNames, t, _d.Scanner, _d.Registry).Select(l => (t, l)))
                .GroupBy(x => x.l.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            if (already.Count > 0)
            {
                var text = string.Format(CultureInfo.CurrentCulture, Strings.Imp_AlreadyInstalled, string.Join(", ", ghaNames))
                           + Environment.NewLine + string.Join(Environment.NewLine, already.Select(x => string.Format(CultureInfo.CurrentCulture, Strings.Imp_AlreadyLine,
                               x.l.Package, x.l.Version ?? "?", ModeName(x.l.Mode), x.t.DisplayName, x.l.Path)));
                if (await _d.Dialogs.ChooseAsync(Strings.Imp_AlreadyTitle, text, [Strings.Dlg_Cancel, Strings.Imp_InstallAnyway]) != 1)
                    return new Handled(null);
            }

            if (choice.Mode == InstallMode.Standard)
            {
                var p = choice.Passport ?? new PluginPassport(plan.Name, plan.Version, PluginVersionSource.Grasshopper, null, [], null);
                if (!isYak && prepared is not null && !await ConfirmScriptsAsync(prepared, LayoutKind.Package, choice.Targets))
                    return new Handled(null);
                if (await AskSwitchesAsync(choice.Targets, p.Name, isYak ? file : prepared!) is not { } decisions)
                    return new Handled(null);
                _d.Packages!.OverwriteScripts = _overwriteScripts;
                IReadOnlyList<ThirdPartyTargetResult>? results = null;
                await _d.RunInBackground(async ct => results = await _d.Packages!.InstallAsync(prepared, isYak ? file : null, p, choice.Targets, plan.Source, file, ct),
                    string.Format(CultureInfo.CurrentCulture, Strings.Card_Installing, p.Name, p.Version));
                _d.Rescan();
                var lines = results!.Select(r => r.Result is { } ir
                    ? string.Format(CultureInfo.CurrentCulture, Strings.Imp_PackageInstalled, ir.Name, ir.Version, r.Target.DisplayName, ir.VersionDirectory)
                      + (ir.PendingRestart ? " " + Strings.Inst_StatusPendingRestart : "") + ApplySwitches(decisions, r.Target, ir)
                    : string.Format(CultureInfo.CurrentCulture, Strings.Imp_PackageFailed, r.Target.DisplayName, r.Error, p.Name)).ToList();
                return new Handled(new UninstallOutcome(results!.All(r => r.Result is not null), string.Join(Environment.NewLine, lines)));
            }

            if (choice.Mode == InstallMode.GhLibraries)
            {
                if (!isYak && prepared is not null && !await ConfirmScriptsAsync(prepared, LayoutKind.Shared, choice.ScriptTargets ?? _d.Targets()))
                    return new Handled(null);
                CustomInstallResult? r = null;
                var folder = prepared;
                prepared = null; // папку забирает установщик (FR-101a)
                var overwrite = _overwriteScripts;
                await _d.RunInBackground(ct =>
                {
                    r = _d.Installer.Install(new CustomInstallRequest(target, choice.Root!, librariesName, version, InstallMode.GhLibraries,
                        YakFile: isYak ? file : null, PreparedDirectory: folder, Source: plan.Source, SourceFile: file, Runtime: choice.Runtime, OverwriteScripts: overwrite, ScriptTargets: choice.ScriptTargets ?? _d.Targets()) { SkipMajors = choice.SkipMajors });
                    return Task.CompletedTask;
                }, string.Format(CultureInfo.CurrentCulture, Strings.Imp_Running, Path.GetFileName(file)));
                RememberMajors(choice, r!);
                _d.Rescan();
                return new Handled(new UninstallOutcome(true, Format(r!)));
            }

            // (3) «Пользовательская папка» (FR-40, FR-43; раскладка FR-101a).
            if (!isYak && prepared is not null && !await ConfirmScriptsAsync(prepared, LayoutKind.Shared, choice.ScriptTargets ?? _d.Targets()))
                return new Handled(null);
            RememberRoot(target, choice.Root!);
            CustomInstallResult? cr = null;
            var overwriteCustom = _overwriteScripts;
            await _d.RunInBackground(ct =>
            {
                var folder = isYak ? null : FileImport.Prepare(plan, choice.Root!, includeDependencies: choice.IncludeDependencies);
                cr = _d.Installer.Install(new CustomInstallRequest(target, choice.Root!, name, version, choice.Mode,
                    YakFile: isYak ? file : null, PreparedDirectory: folder, Source: plan.Source, SourceFile: file, Runtime: choice.Runtime, OverwriteScripts: overwriteCustom, ScriptTargets: choice.ScriptTargets ?? _d.Targets()) { SkipMajors = choice.SkipMajors });
                return Task.CompletedTask;
            }, string.Format(CultureInfo.CurrentCulture, Strings.Imp_Running, Path.GetFileName(file)));
            RememberMajors(choice, cr!);
            _d.Rescan();
            await ShowRhpInstructionAsync(cr!);
            return new Handled(new UninstallOutcome(true, Format(cr!)));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _d.Log?.Error($"Пользовательский путь / импорт: {e.Message}", e);
            return new Handled(new UninstallOutcome(false, string.Format(CultureInfo.CurrentCulture, Strings.Imp_Failed, Path.GetFileName(file), e.Message)));
        }
        finally
        {
            if (prepared is not null)
                DeleteQuietly(prepared);
        }
    }

    /// <summary>0.4.19 (FR-57g): версии Rhino на момент выбора — появившаяся позже загрузит плагин, это видно в строке.</summary>
    private void RememberMajors(InstallChoice choice, CustomInstallResult r)
    {
        if (choice.SkipMajors.Count > 0)
            _d.Switches?.Remember(r.VersionDirectory, _d.Targets().Select(t => t.Major).Distinct().Order().ToList());
    }

    /// <summary>Вопросы перед установкой пакетом в отмеченные версии Rhino (0.4.19); null — не ставить.</summary>
    private async Task<Dictionary<RhinoTarget, InstallDecision>?> AskSwitchesAsync(IReadOnlyList<RhinoTarget> targets, string package, string source)
    {
        var result = new Dictionary<RhinoTarget, InstallDecision>();
        foreach (var t in _d.Switches is null ? [] : targets)
        {
            if (await _d.Switches!.AskAsync(t, package, source, CancellationToken.None) is not { } decision)
                return null;
            result[t] = decision;
        }

        return result;
    }

    private string ApplySwitches(Dictionary<RhinoTarget, InstallDecision> decisions, RhinoTarget target, InstallResult result) =>
        decisions.TryGetValue(target, out var d) ? string.Concat(_d.Switches!.Apply(target, d, result).Select(l => Environment.NewLine + l)) : "";

    private bool _overwriteScripts;

    /// <summary>Смена версии: модули — в те версии Rhino, где лежали копии прежней (по реестру); нет копий — во все.</summary>
    private IReadOnlyList<RhinoTarget> ScriptTargetsOf(InstallRecord record)
    {
        var dirs = record.Links.Where(l => l.EndsWith(".py", StringComparison.OrdinalIgnoreCase)).Select(Path.GetDirectoryName).OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var all = _d.Targets();
        var chosen = all.Where(t => dirs.Contains(PythonModules.ScriptsDirectory(t))).ToList();
        return chosen.Count > 0 ? chosen : all;
    }

    /// <summary>В папке, архиве или <c>.yak</c> (это zip) есть файлы с расширением <paramref name="ext"/>.</summary>
    internal static bool Contains(string source, string ext)
    {
        try
        {
            if (Directory.Exists(source))
                return Directory.EnumerateFiles(source, "*" + ext, SearchOption.AllDirectories).Any();
            using var zip = System.IO.Compression.ZipFile.OpenRead(source);
            return zip.Entries.Any(e => e.FullName.EndsWith(ext, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>
    /// FR-57d: модуль Python с тем же именем уже есть в <c>scripts</c> и он не этого плагина — спросить: перезаписать,
    /// оставить чужой или отменить установку. false — отмена.
    /// </summary>
    private async Task<bool> ConfirmScriptsAsync(string prepared, LayoutKind kind, IReadOnlyList<RhinoTarget> targets)
    {
        _overwriteScripts = false;
        var modules = PluginLayout.Plan(prepared, kind).PythonModules;
        if (modules.Count == 0)
            return true;
        var ours = _d.Registry.All().SelectMany(r => r.Links).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var conflicts = targets.SelectMany(t => PythonModules.Conflicts(t, modules, ours).Select(f => Path.Combine(PythonModules.ScriptsDirectory(t), f))).ToList();
        if (conflicts.Count == 0)
            return true;
        var answer = await _d.Dialogs.ChooseAsync(Strings.Imp_ScriptsTitle,
            string.Format(CultureInfo.CurrentCulture, Strings.Imp_ScriptsText, string.Join(Environment.NewLine, conflicts)),
            [Strings.Imp_ScriptsKeep, Strings.Imp_ScriptsOverwrite, Strings.Dlg_Cancel]);
        if (answer is < 0 or 2)
            return false;
        _overwriteScripts = answer == 1;
        return true;
    }

    private static void DeleteQuietly(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // временная папка разбора — удалится при следующем импорте
        }
    }

    private static string ModeName(InstallMode mode) => mode switch
    {
        InstallMode.GhLibraries => Strings.Inst_ModeGhLibraries,
        InstallMode.Custom => Strings.Inst_ModeCustom,
        InstallMode.Unpack => Strings.Inst_ModeUnpack,
        _ => Strings.Inst_ModeStandard,
    };

    /// <summary>Удаление установки по пользовательскому пути (FR-46, FR-85).</summary>
    public async Task<UninstallOutcome?> UninstallAsync(RhinoTarget target, InstallRecord record, bool confirmed = false, IReadOnlyList<string>? parts = null)
    {
        parts ??= [];
        // 0.4.16 (п. 6): «Удаление плагина», пути группами, полный список — по кнопке.
        var (groups, files) = RemovalSummary.Of([record.Path, .. parts], record.Links);
        if (!confirmed && !await _d.Dialogs.ConfirmFilesAsync(Strings.Un_TitlePlugin,
                string.Format(CultureInfo.CurrentCulture, Strings.Un_ConfirmPlugin, record.Name, record.Version), groups, files, Strings.Un_Button))
            return null;
        try
        {
            CustomUninstallResult? r = null;
            await _d.RunInBackground(ct =>
            {
                r = _d.Installer.Uninstall(target, record.Name, record.Root, record.TargetKey); // запись — за своей версией Rhino
                // FR-57c, 0.4.16: части колоды (привязанные объекты не из реестра) — в Корзину вместе с плагином.
                foreach (var part in parts.Where(p => Directory.Exists(p) || File.Exists(p)))
                    _d.Recycle?.Invoke(part);
                return Task.CompletedTask;
            }, string.Format(CultureInfo.CurrentCulture, Strings.Un_Removing, record.Name, target.DisplayName));
            _d.Rescan();
            return new UninstallOutcome(true, string.Format(CultureInfo.CurrentCulture, Strings.Cp_Uninstalled, r!.Name, string.Join(", ", r.Versions), r.RemovedLinks.Count));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _d.Log?.Error($"Пользовательский путь / импорт: {e.Message}", e);
            return new UninstallOutcome(false, string.Format(CultureInfo.CurrentCulture, Strings.Un_Failed, e.Message));
        }
    }

    /// <summary>Одно подтверждение со списком (массовое удаление «Сторонних», FR-55a, FR-85).</summary>
    public Task<bool> ConfirmAsync(string text) => _d.Dialogs.ConfirmAsync(Strings.Un_TitlePlugin, text, Strings.Un_Button);

    /// <summary>Обновление или откат по пользовательскому пути (FR-49): только пакеты из каталога.</summary>
    public async Task<UninstallOutcome?> ChangeVersionAsync(RhinoTarget target, InstallRecord record, string? version)
    {
        if (record.Source != InstallSource.Catalog)
            return new UninstallOutcome(false, Strings.Cp_ImportNoUpdate);
        try
        {
            var versions = await _d.Files.GetVersionsAsync(record.Name, CancellationToken.None);
            var pick = version is null
                ? _d.Suitable is { } suitable ? await suitable(versions, target, CancellationToken.None) : PackageLifecycle.BestFor(versions, target.Release)
                : versions.FirstOrDefault(v => BuiltInInstaller.SameVersion(v.Version, version)) is { } vi && PackageLifecycle.Pick(vi, target.Release) is { } pd ? (vi, pd) : null;
            if (pick is not { } p)
                return new UninstallOutcome(false, string.Format(CultureInfo.CurrentCulture, Strings.Cp_NoVersion, record.Name, target.DisplayName));
            if (BuiltInInstaller.SameVersion(p.Version.Version, record.Version))
                return new UninstallOutcome(true, Strings.Lc_NothingToUpdate);

            var text = string.Format(CultureInfo.CurrentCulture, Strings.Lc_ConfirmChange, record.Name, record.Version, p.Version.Version, target.DisplayName)
                       + Environment.NewLine + string.Format(CultureInfo.CurrentCulture, Strings.Lc_OldRemoved, record.Version);
            if (!await _d.Dialogs.ConfirmAsync(Strings.Lc_ChangeTitle, text, Strings.Lc_ChangeButton))
                return null;

            CustomInstallResult? r = null;
            await _d.RunInBackground(ct => WithProgress(record.Name, ct, async (progress, downloadToken) =>
            {
                var d = p.Distribution;
                var file = await _d.Files.GetFileAsync(new DownloadRequest(d.Url!, d.Filename ?? Path.GetFileName(new Uri(d.Url!).LocalPath),
                    record.Name, p.Version.Version, d.Tag.Original, d.Size, p.Version.CreatedAt), progress?.AsDownloadProgress(), downloadToken);
                progress?.Installing();
                r = _d.Installer.ChangeVersion(record, new CustomInstallRequest(target, record.Root!, record.Name, p.Version.Version, record.Mode,
                    YakFile: file.Path, Sha256: file.Sha256, ScriptTargets: ScriptTargetsOf(record)) { SkipMajors = GhNoLoad.MajorsOf(record.Links) });
                _d.Files.Release(file); // FR-37c
            }), string.Format(CultureInfo.CurrentCulture, Strings.Lc_Changing, record.Name, p.Version.Version));
            _d.Rescan();
            var lines = new List<string> { string.Format(CultureInfo.CurrentCulture, Strings.Lc_Changed, record.Name, record.Version, r!.Version, Strings.Cp_ModeCustom) };
            lines.AddRange(r.Warnings);
            return new UninstallOutcome(true, string.Join(Environment.NewLine, lines));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _d.Log?.Error($"Пользовательский путь / импорт: {e.Message}", e);
            return new UninstallOutcome(false, string.Format(CultureInfo.CurrentCulture, Strings.Lc_ChangeFailed, e.Message));
        }
    }

    /// <summary>Ход установки в свою папку полосой в строке пакета и в карточке (FR-84a); null — без отчёта (тесты).</summary>
    public YakUI.Core.Install.IInstallProgress? Progress { get; init; }

    private async Task WithProgress(string package, CancellationToken ct, Func<YakUI.Core.Install.IInstallProgressScope?, CancellationToken, Task> work)
    {
        using var scope = Progress?.Begin(package, ct);
        try
        {
            await work(scope, scope?.DownloadToken ?? ct);
            scope?.Succeeded();
        }
        catch (Exception e) when (scope is not null && e is not OutOfMemoryException)
        {
            scope.Failed(e is OperationCanceledException ? "" : e.Message);
            throw;
        }
    }

    internal static string Format(CustomInstallResult r)
    {
        var lines = new List<string>
        {
            string.Format(CultureInfo.CurrentCulture, r.Mode == InstallMode.Unpack ? Strings.Cp_Unpacked : Strings.Cp_Installed, r.Name, r.Version, r.VersionDirectory),
            // FR-101a: объекты и сборки — прямо в Libraries\<Имя>.
        };
        if (r.GhLink is not null)
            lines.Add(string.Format(CultureInfo.CurrentCulture, Strings.Cp_GhLink, r.GhLink));
        if (r.UserObjects.Count > 0)
            lines.Add(string.Format(CultureInfo.CurrentCulture, Strings.Cp_UserObjects, r.UserObjects.Count));
        lines.AddRange(r.Warnings);
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>FR-44: .rhp распакованы — инструкция, «Открыть папку» и «Копировать путь» (полный путь к .rhp).</summary>
    private async Task ShowRhpInstructionAsync(CustomInstallResult r)
    {
        if (r.Mode != InstallMode.Custom || r.RhinoPlugins.Count == 0)
            return;
        var text = string.Format(CultureInfo.CurrentCulture, Strings.Cp_RhpInstruction, string.Join(Environment.NewLine, r.RhinoPlugins));
        var paths = RhpPaths(r);
        var choice = await _d.Dialogs.ChooseAsync(Strings.Cp_RhpTitle, text, [Strings.Cp_OpenFolder, Strings.Cp_CopyPath], keepOpen: i =>
        {
            if (i != 1)
                return false;
            _ = _d.CopyToClipboard?.Invoke(paths); // окно остаётся открытым: можно ещё открыть папку
            return true;
        });
        if (choice == 0)
            _d.OpenFolder(Path.GetDirectoryName(r.RhinoPlugins[0])!);
    }

    /// <summary>Текст для «Копировать путь» (FR-44): полные пути к .rhp, по одному в строке.</summary>
    internal static string RhpPaths(CustomInstallResult r) => string.Join(Environment.NewLine, r.RhinoPlugins);

    private static DistributionTag? TagOfYak(string file)
    {
        // Метка — из имени файла <name>-<ver>-<tag>.yak (FR-61); нет — «любая» (17).
        var stem = Path.GetFileNameWithoutExtension(file);
        var parts = stem.Split('-');
        return parts.Length >= 3 ? DistributionTag.Parse(string.Join('-', parts[^2..])) : null;
    }
}
