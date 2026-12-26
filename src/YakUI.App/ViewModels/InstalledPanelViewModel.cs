using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YakUI.App.Resources;

namespace YakUI.App.ViewModels;

/// <summary>
/// Панель «Установленных» (FR-55b): слева «Package Manager», справа «Сторонние». У каждой — заголовок со счётчиком, своя строка
/// кнопок, своя прокрутка и выделение. Выделение — объединение галочек и выбранной строки: одна — доступны действия с одной
/// строкой, несколько — только «Удалить».
/// </summary>
public sealed partial class InstalledPanelViewModel : ObservableObject
{
    private readonly InstalledViewModel _owner;
    private InstalledRowViewModel? _anchor;

    public InstalledPanelViewModel(InstalledViewModel owner, InstalledGroup kind)
    {
        _owner = owner;
        Kind = kind;
        Name = kind == InstalledGroup.RhinoPackages ? Strings.Inst_PanelPackages : Strings.Inst_PanelThirdParty;
        _title = TitleFor(0);
    }

    public InstalledGroup Kind { get; }

    /// <summary>Ключ ширин столбцов (FR-110g): у каждой панели свои — панели разной ширины.</summary>
    public string ColumnsKey => IsPackages ? "installed.packages.v2" : "installed.thirdparty.v2";

    public InstalledViewModel Owner => _owner;

    public bool IsPackages => Kind == InstalledGroup.RhinoPackages;

    public bool IsThirdParty => Kind == InstalledGroup.ThirdParty;

    /// <summary>«Package Manager» / «Сторонние».</summary>
    public string Name { get; }

    /// <summary>«PACKAGE MANAGER · 21».</summary>
    [ObservableProperty]
    private string _title;

    [ObservableProperty]
    private ObservableCollection<InstalledRowViewModel> _rows = [];

    [ObservableProperty]
    private InstalledRowViewModel? _selectedRow;

    [ObservableProperty]
    private int _columns = 2;

    [ObservableProperty]
    private ObservableCollection<InstalledTileRow> _tileRows = [];

    /// <summary>FR-57a: сколько плагинов с .ghuser не на месте — видно без открытия плагина.</summary>
    [ObservableProperty]
    private string? _problemsText;

    /// <summary>«Пусто» — в панели нет строк (после загрузки).</summary>
    [ObservableProperty]
    private bool _isEmpty;

    /// <summary>0.4.14: строк нет, идёт первый скан — «Сканирую…» вместо «Пусто».</summary>
    [ObservableProperty]
    private bool _isScanningEmpty;

    private string TitleFor(int count) => string.Format(CultureInfo.CurrentCulture, Strings.Inst_PanelTitle, Name.ToUpper(CultureInfo.CurrentCulture), count);

    /// <summary>Ключ строки для переноса выделения и галочек при перечитывании (п. 13 0.4.8).</summary>
    internal static string KeyOf(InstalledRowViewModel r) =>
        r.Name + "|" + r.Item.Target.InstallPath + "|" + (r.Item.VersionDirectory ?? r.Item.PackageDirectory);

    internal void SetRows(IReadOnlyList<InstalledRowViewModel> rows, bool loading)
    {
        // Те же строки (фильтр не изменил набор) — коллекция не пересоздаётся: прокрутка и выделение остаются.
        if (rows.Count == Rows.Count && rows.Select((r, i) => ReferenceEquals(r, Rows[i])).All(x => x))
        {
            IsEmpty = rows.Count == 0 && !loading;
            IsScanningEmpty = rows.Count == 0 && loading;
            Notify();
            return;
        }

        // Новые строки после перечитывания: выделение, галочки, якорь Shift — по ключу строки.
        var selected = SelectedRow is { } sr ? KeyOf(sr) : null;
        var highlighted = Rows.Where(r => r.IsSelected).Select(KeyOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var checkedKeys = Rows.Where(r => r.IsChecked).Select(KeyOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var anchor = _anchor is { } a ? KeyOf(a) : null;
        foreach (var r in rows.Where(r => !Rows.Contains(r)))
        {
            var key = KeyOf(r);
            if (checkedKeys.Contains(key) && r.IsCheckable)
                r.IsChecked = true; // до выделения — галочка не размножается на другие строки
            if (highlighted.Contains(key))
                r.IsSelected = true;
        }

        Rows = new ObservableCollection<InstalledRowViewModel>(rows);
        SelectedRow = selected is null ? null : Rows.FirstOrDefault(r => string.Equals(KeyOf(r), selected, StringComparison.OrdinalIgnoreCase));
        _anchor = anchor is null ? null : Rows.FirstOrDefault(r => string.Equals(KeyOf(r), anchor, StringComparison.OrdinalIgnoreCase));
        Title = TitleFor(rows.Count);
        var misplaced = rows.Count(r => r.HasMisplaced);
        ProblemsText = misplaced == 0 ? null : string.Format(CultureInfo.CurrentCulture, Strings.Loose_MisplacedCount, misplaced);
        IsEmpty = rows.Count == 0 && !loading;
        IsScanningEmpty = rows.Count == 0 && loading;
        Notify();
    }

    /// <summary>Снять выделение и галочки панели (смена версии Rhino).</summary>
    internal void ClearMarks()
    {
        foreach (var r in Rows)
        {
            r.IsChecked = false;
            r.IsSelected = false;
        }

        SelectedRow = null;
        _anchor = null;
    }

    partial void OnColumnsChanged(int value) => RebuildTileRows();

    partial void OnRowsChanged(ObservableCollection<InstalledRowViewModel> value) => RebuildTileRows();

    /// <summary>Выбранная (последняя выделенная) строка всегда подсвечена; остальные подсветки не трогаются (FR-110g, п. 7).</summary>
    partial void OnSelectedRowChanged(InstalledRowViewModel? value)
    {
        if (value is not null)
            value.IsSelected = true;
        Notify();
    }

    private void RebuildTileRows()
    {
        var columns = Math.Max(1, Columns);
        var rows = new ObservableCollection<InstalledTileRow>();
        for (var i = 0; i < Rows.Count; i += columns)
            rows.Add(new InstalledTileRow(i / columns, Rows.Skip(i).Take(columns).ToList()));
        TileRows = rows;
    }

    /// <summary>Отмеченные галочкой строки панели — для «… отмеченные» и «Поделиться» (FR-110g, п. 7).</summary>
    public IReadOnlyList<InstalledRowViewModel> Marked => Rows.Where(r => r.IsChecked).ToList();

    /// <summary>Выделенные (подсвеченные) строки: щелчок, Ctrl, Shift.</summary>
    public IReadOnlyList<InstalledRowViewModel> Highlighted => Rows.Where(r => r.IsSelected).ToList();

    /// <summary>Последняя выделенная строка — для кнопок одной строки («Удалить», «Открыть папку»…).</summary>
    public InstalledRowViewModel? Single => SelectedRow;

    /// <summary>
    /// Щелчок по строке или плитке только выделяет (галочки не меняются, FR-110g, п. 7): без клавиш — одна строка; Ctrl —
    /// добавить / убрать; Shift — диапазон от прежнего щелчка; Ctrl+Shift — добавить диапазон.
    /// </summary>
    public void ClickRow(InstalledRowViewModel row, bool ctrl, bool shift)
    {
        if (shift && _anchor is not null && Rows.IndexOf(_anchor) is var a and >= 0 && Rows.IndexOf(row) is var b and >= 0)
        {
            var from = Math.Min(a, b);
            var to = Math.Max(a, b);
            for (var i = 0; i < Rows.Count; i++)
            {
                if (i >= from && i <= to)
                    Rows[i].IsSelected = true;
                else if (!ctrl)
                    Rows[i].IsSelected = false;
            }

            SelectedRow = row;
        }
        else if (ctrl)
        {
            row.IsSelected = !row.IsSelected;
            SelectedRow = row.IsSelected ? row : Rows.LastOrDefault(r => r.IsSelected);
            _anchor = row;
        }
        else
        {
            foreach (var r in Rows.Where(r => r.IsSelected && !ReferenceEquals(r, row)))
                r.IsSelected = false;
            SelectedRow = row;
            _anchor = row;
        }

        _owner.Activate(this);
        Notify();
    }

    private bool _propagating;

    /// <summary>
    /// Галочка строки изменилась щелчком: строка в выделении — та же галочка у всех выделенных; вне выделения — только у неё.
    /// </summary>
    internal void OnRowChecked(InstalledRowViewModel row)
    {
        if (_propagating || !row.IsSelected)
            return;
        _propagating = true;
        try
        {
            foreach (var r in Rows.Where(r => r.IsSelected && r.IsCheckable && !ReferenceEquals(r, row)))
                r.IsChecked = row.IsChecked;
        }
        finally
        {
            _propagating = false;
        }
    }

    /// <summary>Без отметок — с причиной (FR-30a): «Отметьте плагины галочками».</summary>
    public string? CheckedReason => Marked.Count == 0 ? Strings.Lc_NothingChecked : null;

    /// <summary>Галочка изменилась (щелчок по ней или код): пересчитать кнопки.</summary>
    internal void Notify()
    {
        OpenFolderCommand.NotifyCanExecuteChanged();
        CopyPathCommand.NotifyCanExecuteChanged();
        OpenSourceFileCommand.NotifyCanExecuteChanged();
        MoveUserObjectsCommand.NotifyCanExecuteChanged();
        BindCommand.NotifyCanExecuteChanged();
        ShowInCatalogCommand.NotifyCanExecuteChanged();
        UpdateCommand.NotifyCanExecuteChanged();
        TogglePinCommand.NotifyCanExecuteChanged();
        UninstallCommand.NotifyCanExecuteChanged();
        UninstallCheckedCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(Marked));
        OnPropertyChanged(nameof(CheckedReason));
        OnPropertyChanged(nameof(SwitchButtonText));
        OnPropertyChanged(nameof(Gh2ButtonText));
        OnPropertyChanged(nameof(CanUnblock));
        _owner.NotifyChecked();
    }

    [RelayCommand]
    private void ToggleFavorite(InstalledRowViewModel? row) => _owner.ToggleFavoriteCommand.Execute(row);

    private bool HasSingle() => Single is not null;

    [RelayCommand(CanExecute = nameof(HasSingle))]
    private void OpenFolder() => _owner.OpenFolderOf(Single);

    /// <summary>«Копировать путь» — путь установки в строке не показывается (FR-55c).</summary>
    [RelayCommand(CanExecute = nameof(HasSingle))]
    private Task CopyPath() => _owner.CopyPathOf(Single);

    private bool CanOpenSourceFile() => Single?.Item.SourceFile is { } f && File.Exists(f);

    /// <summary>«Открыть исходный файл» (FR-55a): архив или файл, из которого поставлен сторонний плагин.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenSourceFile))]
    private void OpenSourceFile() => _owner.RevealSourceOf(Single);

    /// <summary>«Показать в каталоге» — пакет с таким именем есть в каталоге (у сторонних — FR-57).</summary>
    private bool CanShowInCatalog() => Single is { InCatalog: true };

    [RelayCommand(CanExecute = nameof(CanShowInCatalog))]
    private void ShowInCatalog() => _owner.ShowInCatalogOf(Single);

    private bool CanUpdate() => _owner.CanUpdateRow(Single);

    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private Task Update() => _owner.UpdateRowAsync(Single);

    private bool CanTogglePin() => _owner.CanPinRow(Single);

    [RelayCommand(CanExecute = nameof(CanTogglePin))]
    private Task TogglePin() => _owner.TogglePinRowAsync(Single);

    private bool CanMoveUserObjects() => _owner.CanMoveUserObjects(Single);

    /// <summary>FR-57a: «Перенести в UserObjects».</summary>
    [RelayCommand(CanExecute = nameof(CanMoveUserObjects))]
    private Task MoveUserObjects() => _owner.MoveUserObjectsAsync(Single);

    /// <summary>Строка для «Привязать к плагину…»: выделенная, иначе единственная отмеченная галочкой.</summary>
    private InstalledRowViewModel? BindRow => Single ?? (Marked.Count == 1 ? Marked[0] : null);

    private bool CanBind() => _owner.CanBind(BindRow);

    /// <summary>0.4.16 (FR-57c): «Привязать к плагину…».</summary>
    [RelayCommand(CanExecute = nameof(CanBind))]
    private Task Bind() => _owner.BindAsync(BindRow);

    /// <summary>Перетаскивание карточки объектов на плагин.</summary>
    public bool DropOn(InstalledRowViewModel group, InstalledRowViewModel host) => _owner.BindTo(group, host);

    /// <summary>«Отвязать» часть колоды.</summary>
    public IRelayCommand<DeckPartViewModel?> UnbindCommand => _owner.UnbindCommand;

    private bool CanUninstall() => Single is { } row && _owner.CanUninstallRows([row]);

    /// <summary>«Удалить» — последняя выделенная строка (FR-110g, п. 7).</summary>
    [RelayCommand(CanExecute = nameof(CanUninstall))]
    private Task Uninstall() => _owner.UninstallRowsAsync(Single is { } row ? [row] : []);

    private bool CanUninstallChecked() => Marked.Count > 0 && _owner.CanUninstallRows(Marked);

    /// <summary>«Удалить отмеченные» в «Сторонних» — по галочкам, одно подтверждение со списком.</summary>
    [RelayCommand(CanExecute = nameof(CanUninstallChecked))]
    private Task UninstallChecked() => _owner.UninstallRowsAsync(Marked);
}
