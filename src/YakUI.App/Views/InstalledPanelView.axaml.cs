using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using YakUI.App.Controls;
using YakUI.App.ViewModels;

namespace YakUI.App.Views;

/// <summary>Панель «Установленных» (FR-55b): плитки или список, шкала прокрутки, щелчки с Ctrl / Shift.</summary>
public partial class InstalledPanelView : UserControl
{
    private ScrollViewer? _tilesScroll;
    private ScrollViewer? _listScroll;
    private bool _syncingScale;

    public InstalledPanelView()
    {
        InitializeComponent();

        // Число колонок плиток — по ширине панели (FR-110a); панель уже окна — колонок меньше.
        InstalledTiles.SizeChanged += (_, e) =>
        {
            if (DataContext is InstalledPanelViewModel vm)
                vm.Columns = Math.Max(1, CatalogViewModel.ColumnsFor(e.NewSize.Width - 16));
        };

        // Шкала (FR-110d) — единственная полоса прокрутки: доля прокрутки, клик/перетаскивание — переход.
        // Обновление списка не сдвигает прокрутку (FR-110d).
        var tilesAnchor = ScrollAnchor.Attach(InstalledTiles, row => row is InstalledTileRow { Items.Count: > 0 } r ? Key(r.Items[0]) : null);
        var listAnchor = ScrollAnchor.Attach(InstalledList, item => item is InstalledRowViewModel r ? Key(r) : null);
        InstalledTiles.TemplateApplied += (_, e) => tilesAnchor.Scroll = Hook(ref _tilesScroll, e.NameScope.Find<ScrollViewer>("PART_ScrollViewer"));
        InstalledList.TemplateApplied += (_, e) => listAnchor.Scroll = Hook(ref _listScroll, e.NameScope.Find<ScrollViewer>("PART_ScrollViewer"));
        Scale.Scrubbed += OnScaleScrubbed;
        // FR-110d: буквы — при сортировке по имени, щелчок — к первому пакету.
        DataContextChanged += (_, _) =>
        {
            HookMarks();
            SetupColumns();
        };
        ListHeader.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && ListHeader.IsVisible)
                RefitColumns(fresh: true); // вид «список» открыт
        };
        AttachedToVisualTree += (_, _) => RefitColumns(fresh: true);
        Scale.LetterPicked += index =>
        {
            if (DataContext is not InstalledPanelViewModel vm)
                return;
            if (InstalledTiles.IsVisible)
                AzScale.ScrollToTop(InstalledTiles, _tilesScroll, index / Math.Max(1, vm.Columns));
            else
                AzScale.ScrollToTop(InstalledList, _listScroll, index);
        };
        // Список: щелчок — выбор, Ctrl / Shift — несколько строк (FR-55a), как у плиток. Щелчок по галочке — только галочка.
        InstalledList.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.Source is Control { DataContext: InstalledRowViewModel row } && DataContext is InstalledPanelViewModel vm
                && e.Source is not CheckBox && (e.Source as Control)?.FindAncestorOfType<CheckBox>() is null
                && (e.Source as Control)?.FindAncestorOfType<Button>() is null)
            {
                vm.ClickRow(row, e.KeyModifiers.HasFlag(KeyModifiers.Control), e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                e.Handled = true; // выделение ведёт строка (FR-110g, п. 7); ListBox сам не выделяет
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        // FR-57c, 0.4.16: перетащить карточку (строку) объектов на плагин — привязка.
        AddHandler(PointerPressedEvent, OnDragPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnDragMoved, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, _) => _dragRow = null, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        Scale.PointerWheelChanged += (_, e) =>
        {
            if (Current is { } sv)
                e.Handled = CatalogView.WheelScroll(sv, e.Delta.Y);
        };
    }

    private static readonly DataFormat<string> DragFormat = DataFormat.CreateStringApplicationFormat("yakui-objects-row");
    private InstalledRowViewModel? _dragRow;
    private Point _dragStart;
    private static InstalledRowViewModel? _dragged; // DataObject несёт только ключ; сама строка — здесь

    private static InstalledRowViewModel? RowOf(object? source) =>
        (source as Control)?.FindAncestorOfType<Control>(includeSelf: true) is { } c
            ? c.GetSelfAndVisualAncestors().OfType<Control>().Select(x => x.DataContext).OfType<InstalledRowViewModel>().FirstOrDefault()
            : null;

    private void OnDragPressed(object? sender, PointerPressedEventArgs e)
    {
        _dragRow = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && RowOf(e.Source) is { IsObjectsOnly: true } row
                   && (e.Source as Control)?.FindAncestorOfType<Button>() is null && (e.Source as Control)?.FindAncestorOfType<CheckBox>() is null
            ? row
            : null;
        _dragStart = e.GetPosition(this);
    }

    private async void OnDragMoved(object? sender, PointerEventArgs e)
    {
        if (_dragRow is not { } row || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        var d = e.GetPosition(this) - _dragStart;
        if (Math.Abs(d.X) + Math.Abs(d.Y) < 8)
            return;
        _dragRow = null;
        _dragged = row;
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(DragFormat, row.BindKey ?? ""));
        try
        {
            await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Link);
        }
        finally
        {
            _dragged = null;
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(DragFormat))
            return; // файлы — импорт главного окна
        e.DragEffects = _dragged is { } g && RowOf(e.Source) is { CanHostObjects: true } host && !ReferenceEquals(g, host)
            ? DragDropEffects.Link
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(DragFormat))
            return;
        e.Handled = true;
        if (_dragged is { } g && RowOf(e.Source) is { } host && DataContext is InstalledPanelViewModel vm)
            vm.DropOn(g, host);
    }

    /// <summary>Клик по плитке — выбор пакета для кнопок панели; по галочке — только галочка.</summary>
    private void OnTilePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: InstalledRowViewModel row } && DataContext is InstalledPanelViewModel vm
            && e.Source is not CheckBox && (e.Source as Control)?.FindAncestorOfType<CheckBox>() is null
            && e.Source is not Button && (e.Source as Control)?.FindAncestorOfType<Button>() is null)
            vm.ClickRow(row, e.KeyModifiers.HasFlag(KeyModifiers.Control), e.KeyModifiers.HasFlag(KeyModifiers.Shift));
    }

    private InstalledPanelViewModel? _marksVm;

    private void HookMarks()
    {
        if (_marksVm is not null)
        {
            _marksVm.PropertyChanged -= OnPanelChanged;
            _marksVm.Owner.PropertyChanged -= OnOwnerChanged;
        }

        _marksVm = DataContext as InstalledPanelViewModel;
        if (_marksVm is not null)
        {
            _marksVm.PropertyChanged += OnPanelChanged;
            _marksVm.Owner.PropertyChanged += OnOwnerChanged;
        }

        UpdateMarks();
    }

    private void OnPanelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(InstalledPanelViewModel.Rows))
            return;
        UpdateMarks();
        RefitColumns(fresh: _fitWasEmpty);
    }

    private void OnOwnerChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InstalledViewModel.IsSortedByName))
            UpdateMarks();
    }

    // ---- Столбцы списка по содержимому (FR-110g, п. 10) ----

    private bool _fitWasEmpty = true;

    private void SetupColumns()
    {
        if (DataContext is not InstalledPanelViewModel vm)
            return;
        TableColumns.Fit(ListHeader, vm.ColumnsKey, column => ContentWidth(vm, column), 3, 2); // тесно — прячутся «Обновление», «Места»
        TableColumns.SetKey(ListHeader, vm.ColumnsKey);
    }

    private void RefitColumns(bool fresh)
    {
        if (DataContext is not InstalledPanelViewModel vm)
            return;
        _fitWasEmpty = vm.Rows.Count == 0;
        TableColumns.Refit(ListHeader, fresh);
    }

    private double ContentWidth(InstalledPanelViewModel vm, int column) => 12 + column switch
    {
        1 => TextWidth.Max(this, vm.Rows.Select(r => r.Version), "MonoFont", 12),
        2 => vm.Rows.Select(r => r.Places.Sum(t => TextWidth.Max(this, [t.Text], "MonoFont", 10) + 12) + 4 * Math.Max(0, r.Places.Count - 1)).DefaultIfEmpty(0).Max(),
        _ => TextWidth.Max(this, vm.Rows.Select(r => r.UpdateCell), "MonoFont", 12),
    };

    private void UpdateMarks() =>
        Scale.Marks = _marksVm is { Owner.IsSortedByName: true } vm ? AzMarks.Build(vm.Rows.Select(r => r.Title).ToList()) : null;

    private ScrollViewer? Current => InstalledTiles.IsVisible ? _tilesScroll : _listScroll;

    private static string Key(InstalledRowViewModel row) => row.Name + "|" + row.Item.Target.InstallPath;

    private ScrollViewer? Hook(ref ScrollViewer? field, ScrollViewer? scroll)
    {
        if (field is not null)
            field.ScrollChanged -= OnScrollChanged;
        field = scroll;
        if (field is not null)
            field.ScrollChanged += OnScrollChanged;
        AutoScroll.Attach(scroll);
        return scroll;
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_syncingScale || sender is not ScrollViewer sv || sv != Current)
            return;
        var max = sv.Extent.Height - sv.Viewport.Height;
        Scale.Position = max > 0 ? sv.Offset.Y / max : 0;
    }

    private void OnScaleScrubbed(double fraction)
    {
        if (Current is not { } sv)
            return;
        _syncingScale = true;
        try
        {
            sv.Offset = new Vector(0, Math.Max(0, sv.Extent.Height - sv.Viewport.Height) * fraction);
        }
        finally
        {
            _syncingScale = false;
        }
    }
}
