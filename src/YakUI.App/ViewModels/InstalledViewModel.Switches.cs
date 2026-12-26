using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using YakUI.App.Resources;
using YakUI.App.Services;
using YakUI.Core.Install;

namespace YakUI.App.ViewModels;

/// <summary>0.4.19: «Отключён в Rhino 8 · Включить» (FR-57g) и «Grasshopper 2: отключено · Включить» (FR-57f).</summary>
public sealed partial class InstalledRowViewModel
{
    /// <summary>«Отключён в Rhino 8», «Только в Rhino 7» или «Загрузится и в Rhino 9»; null — обычное состояние.</summary>
    public string? LoadText => Item.DisabledIn.Count == 0
        ? (Item.NewMajors.Count == 0 ? null : string.Format(CultureInfo.CurrentCulture, Strings.Sw_NewRhino, Majors(Item.NewMajors)))
        : Item.AllMajors.Count - Item.DisabledIn.Count == 1 && Item.AllMajors.Count > 2
            ? string.Format(CultureInfo.CurrentCulture, Strings.Sw_OnlyIn, Item.AllMajors.Except(Item.DisabledIn).Single())
            : string.Format(CultureInfo.CurrentCulture, Strings.Sw_DisabledIn, Majors(Item.DisabledIn));

    private static string Majors(IReadOnlyList<int> majors) => string.Join(", ", majors.Select(m => m.ToString(CultureInfo.InvariantCulture)));

    /// <summary>Версия Rhino, которую включает ссылка в строке: выбранная, если отключён в ней, иначе первая отключённая; null — нечего.</summary>
    internal int? SwitchMajor => Item.SwitchFiles.Count == 0 ? null
        : Item.DisabledIn.Contains(Item.Target.Major) && GhNoLoad.CanSwitch(Item.Target.Major) ? Item.Target.Major
        : Item.DisabledIn.Where(GhNoLoad.CanSwitch).Select(m => (int?)m).FirstOrDefault();

    internal bool IsSwitchedOff => SwitchMajor is { } m && Item.DisabledIn.Contains(m);

    public bool CanEnable => IsSwitchedOff && !IsBlocked;

    /// <summary>Кнопка панели: «Отключить в Rhino 8» / «Включить в Rhino 8».</summary>
    public string? SwitchButtonText => Item.SwitchFiles.Count == 0 || !GhNoLoad.CanSwitch(Item.Target.Major) ? null
        : string.Format(CultureInfo.CurrentCulture, Item.DisabledIn.Contains(Item.Target.Major) ? Strings.Sw_EnableIn : Strings.Sw_DisableIn, Item.Target.Major);

    /// <summary>0.4.22 (FR-101d): «Файл заблокирован Windows — Rhino 7 его не загрузит»; null — пометки нет.</summary>
    public string? MotwText => Item.MarkedFiles.Count > 0 ? Strings.Motw_Blocked : null;

    /// <summary>«Разблокировать»; профиль «для всех пользователей» — только чтение.</summary>
    public bool CanUnblock => Item.MarkedFiles.Count > 0 && !IsReadOnly && !IsBlocked;

    /// <summary>«Grasshopper 2: отключено» — часть пакета переименована в <c>.rhp.off</c>.</summary>
    public string? Gh2Text => Item.Grasshopper2 == Gh2State.Off ? Strings.Gh2_IsOff : null;

    public bool CanEnableGh2 => Item.Grasshopper2 == Gh2State.Off && IsEditable && !IsBlocked && Gh2Part.IsSupported(Item.Target.Major);

    /// <summary>Кнопка панели для части Grasshopper 2; null — части нет или её нельзя переключить.</summary>
    public string? Gh2ButtonText => !IsEditable || IsBlocked ? null : Item.Grasshopper2 switch
    {
        Gh2State.On => Strings.Gh2_ButtonOff,
        Gh2State.Off when CanEnableGh2 => Strings.Gh2_ButtonOn,
        _ => null,
    };
}

public sealed partial class InstalledViewModel
{
    /// <summary>0.4.19: переключатели плагинов; null — тесты без них.</summary>
    public PluginSwitches? Switches { get; set; }

    /// <summary>Отключить или включить плагин из Libraries в версии Rhino.</summary>
    [RelayCommand]
    internal Task ToggleLoad(InstalledRowViewModel? row) => Switches is { } s && row is { SwitchMajor: { } major, IsBlocked: false }
        ? RunAsync(row, r => s.SetLoadedAsync(r.Item, major, on: r.IsSwitchedOff)) : Task.CompletedTask;

    /// <summary>Кнопка панели — всегда для выбранной версии Rhino.</summary>
    internal Task ToggleLoadInTarget(InstalledRowViewModel? row) => Switches is { } s && row is { SwitchButtonText: not null, IsBlocked: false }
        ? RunAsync(row, r => s.SetLoadedAsync(r.Item, r.Item.Target.Major, on: r.Item.DisabledIn.Contains(r.Item.Target.Major))) : Task.CompletedTask;

    [RelayCommand]
    internal Task Unblock(InstalledRowViewModel? row) => Switches is { } s && row is { CanUnblock: true }
        ? RunAsync(row, r => s.UnblockAsync(r.Item)) : Task.CompletedTask;

    [RelayCommand]
    internal Task ToggleGh2(InstalledRowViewModel? row) => Switches is { } s && row is { Gh2ButtonText: not null }
        ? RunAsync(row, r => s.SetGrasshopper2Async(r.Item, on: r.Item.Grasshopper2 == Gh2State.Off)) : Task.CompletedTask;
}

public sealed partial class InstalledPanelViewModel
{
    public string? SwitchButtonText => Single?.SwitchButtonText;

    public string? Gh2ButtonText => Single?.Gh2ButtonText;

    public bool CanUnblock => Single?.CanUnblock == true;

    [RelayCommand]
    private Task Unblock(InstalledRowViewModel? row) => _owner.Unblock(row ?? Single);

    /// <summary>Ссылка в строке передаёт строку, кнопка панели — выделенную.</summary>
    [RelayCommand]
    private Task ToggleLoad(InstalledRowViewModel? row) => row is not null ? _owner.ToggleLoad(row) : _owner.ToggleLoadInTarget(Single);

    [RelayCommand]
    private Task ToggleGh2(InstalledRowViewModel? row) => _owner.ToggleGh2(row ?? Single);
}
