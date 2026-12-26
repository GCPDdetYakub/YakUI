using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using YakUI.App.Controls;
using YakUI.App.ViewModels;

namespace YakUI.App.Views;

public partial class CatalogView : UserControl
{
    private ScrollViewer? _tilesScroll;
    private ScrollViewer? _listScroll;
    private bool _syncingScale;

    public CatalogView()
    {
        InitializeComponent();

        // Ширина карточки: из настроек при показе, сохраняется по окончании перетаскивания разделителя.
        DataContextChanged += (_, _) => ApplyCardWidth();
        CatalogSplit.SizeChanged += (_, _) => ApplyCardWidth();
        CardSplitter.AddHandler(PointerReleasedEvent, (_, _) => StoreCardWidth(), handledEventsToo: true);
        CardSplitter.AddHandler(KeyUpEvent, (_, _) => StoreCardWidth(), handledEventsToo: true);

        // FR-110g (10): столбцы списка — по содержимому всех строк при открытии; ширины пользователя остаются.
        TableColumns.Fit(ListHeader, ColumnsKey, ContentWidth, 4, 3); // тесно — прячутся «Обновление», «Установлено»
        TableColumns.SetKey(ListHeader, ColumnsKey);
        DataContextChanged += (_, _) =>
        {
            if (_vm is not null)
                _vm.PropertyChanged -= OnCatalogChanged;
            _vm = DataContext as CatalogViewModel;
            if (_vm is not null)
                _vm.PropertyChanged += OnCatalogChanged;
            RefitColumns(fresh: true);
        };
        AttachedToVisualTree += (_, _) => RefitColumns(fresh: true);

        // Число колонок плиток — по ширине области (2…6, FR-110a).
        ListHost.SizeChanged += (_, e) =>
        {
            if (DataContext is CatalogViewModel vm)
                vm.Columns = CatalogViewModel.ColumnsFor(e.NewSize.Width - 16);
        };

        // Шкала A–Z (FR-110d): позиция следует за прокруткой, клик/перетаскивание — переход.
        // Обновление списка не сдвигает прокрутку: первая видимая строка остаётся на месте (FR-110d).
        var tilesAnchor = ScrollAnchor.Attach(Tiles, row => row is TileRow { Items.Count: > 0 } r ? r.Items[0].Name : null);
        var listAnchor = ScrollAnchor.Attach(Packages, item => (item as CatalogItemViewModel)?.Name);
        Tiles.TemplateApplied += (_, e) => tilesAnchor.Scroll = Hook(ref _tilesScroll, e.NameScope.Find<ScrollViewer>("PART_ScrollViewer"));
        Packages.TemplateApplied += (_, e) => listAnchor.Scroll = Hook(ref _listScroll, e.NameScope.Find<ScrollViewer>("PART_ScrollViewer"));
        // FR-110g (7): список — щелчок / Ctrl / Shift только подсвечивают; галочку и кнопки строки не перехватываем.
        Packages.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.Source is Control { DataContext: CatalogItemViewModel item } src && DataContext is CatalogViewModel vm && !IsInteractive(src))
            {
                vm.ClickItem(item, e.KeyModifiers.HasFlag(KeyModifiers.Control), e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                e.Handled = true; // подсветку ведёт модель, ListBox сам не выделяет
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        Scale.Scrubbed += OnScaleScrubbed;
        Scale.LetterPicked += index =>
        {
            if (DataContext is not CatalogViewModel vm)
                return;
            if (vm.IsTiles)
                AzScale.ScrollToTop(Tiles, _tilesScroll, vm.RowOf(index));
            else
                AzScale.ScrollToTop(Packages, _listScroll, index);
        };
        // Колесо над шкалой прокручивает каталог так же, как над плитками.
        Scale.PointerWheelChanged += (_, e) =>
        {
            if ((DataContext is CatalogViewModel { IsTiles: true } ? _tilesScroll : _listScroll) is { } sv)
                e.Handled = WheelScroll(sv, e.Delta.Y);
        };
    }

    internal const string ColumnsKey = "catalog.v4";

    private CatalogViewModel? _vm;
    private bool _fitWasEmpty = true;

    private void OnCatalogChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CatalogViewModel.IsList) && _vm is { IsList: true })
            RefitColumns(fresh: true);
        else if (e.PropertyName == nameof(CatalogViewModel.Items))
            RefitColumns(fresh: _fitWasEmpty);
    }

    private void RefitColumns(bool fresh)
    {
        _fitWasEmpty = _vm is not { Items.Count: > 0 };
        if (_vm is { IsList: true })
            TableColumns.Refit(ListHeader, fresh);
    }

    private double ContentWidth(int column)
    {
        if (_vm is not { } vm)
            return 0;
        return 12 + column switch
        {
            1 => TextWidth.Max(this, vm.Items.Select(i => i.Version), "MonoFont", 12),
            2 => 14 + TextWidth.Max(this, vm.Items.Select(i => i.StatusText), "UiFont", 12),
            3 => TextWidth.Max(this, vm.Items.Select(i => i.InstalledText), "MonoFont", 12),
            _ => TextWidth.Max(this, vm.Items.Select(i => i.UpdateText), "MonoFont", 12),
        };
    }

    private ColumnDefinition CardColumn => CatalogSplit.ColumnDefinitions[2];

    /// <summary>Минимальная ширина области плиток/списка (колонка 0 сетки).</summary>
    private const double MinListWidth = 420;

    /// <summary>
    /// Ширина карточки — из настроек, но в узком окне уже, чтобы карточка не уходила за край (design 7): не меньше
    /// <see cref="CatalogViewModel.MinCardWidth"/>, сохранённое значение не меняется.
    /// </summary>
    private void ApplyCardWidth()
    {
        if (DataContext is not CatalogViewModel vm)
            return;
        var width = CatalogViewModel.ClampCardWidth(vm.CardWidth);
        if (CatalogSplit.Bounds.Width > 0)
            width = Math.Max(CatalogViewModel.MinCardWidth, Math.Min(width, CatalogSplit.Bounds.Width - MinListWidth - CardSplitter.Bounds.Width));
        if (Math.Abs(CardColumn.Width.Value - width) > 0.5)
            CardColumn.Width = new GridLength(width);
    }

    private void StoreCardWidth()
    {
        if (DataContext is CatalogViewModel vm)
            vm.CardWidth = CatalogViewModel.ClampCardWidth(CardColumn.ActualWidth);
    }

    /// <summary>Клик по плитке — выбор пакета (рамка Accent и карточка справа).</summary>
    private void OnTilePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: CatalogItemViewModel item } && DataContext is CatalogViewModel vm
            && !(e.Source is Control src && IsInteractive(src)))
            vm.ClickItem(item, e.KeyModifiers.HasFlag(KeyModifiers.Control), e.KeyModifiers.HasFlag(KeyModifiers.Shift));
    }

    /// <summary>Щелчок пришёлся на галочку или кнопку строки — это не выделение.</summary>
    private static bool IsInteractive(Control source) =>
        source is CheckBox or Button || source.FindAncestorOfType<CheckBox>() is not null || source.FindAncestorOfType<Button>() is not null;

    private void OnFiltersDone(object? sender, RoutedEventArgs e) => FiltersButton.Flyout?.Hide();

    /// <summary>Прокрутка колесом, как у ScrollViewer: 50 px на щелчок колеса.</summary>
    internal static bool WheelScroll(ScrollViewer sv, double deltaY)
    {
        var max = Math.Max(0, sv.Extent.Height - sv.Viewport.Height);
        sv.Offset = new Vector(sv.Offset.X, Math.Clamp(sv.Offset.Y - deltaY * 50, 0, max));
        return true;
    }

    private ScrollViewer? Hook(ref ScrollViewer? field, ScrollViewer? scroll)
    {
        if (field is not null)
            field.ScrollChanged -= OnScrollChanged;
        field = scroll;
        if (field is not null)
            field.ScrollChanged += OnScrollChanged;
        AutoScroll.Attach(scroll); // FR-110d: средняя кнопка
        return scroll;
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_syncingScale || DataContext is not CatalogViewModel vm || sender is not ScrollViewer sv)
            return;
        var max = sv.Extent.Height - sv.Viewport.Height;
        Scale.Position = max > 0 ? sv.Offset.Y / max : 0;
    }

    private void OnScaleScrubbed(double fraction)
    {
        if (DataContext is not CatalogViewModel vm)
            return;
        var sv = vm.IsTiles ? _tilesScroll : _listScroll;
        if (sv is null)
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
