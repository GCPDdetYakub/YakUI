using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Platform.Storage;
using YakUI.App.ViewModels;

namespace YakUI.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // FR-110f: меню раскрывается при наведении и при фокусе с клавиатуры (Tab); после щелчка мышью фокус остаётся
        // в меню, но раскрытым его держит только наведение — курсор ушёл, меню свернулось.
        NavRail.AddHandler(GotFocusEvent, (_, e) => NavRail.Classes.Set("keyboard", e.NavigationMethod == NavigationMethod.Tab
                                                                                   || e.NavigationMethod == NavigationMethod.Directional && NavRail.Classes.Contains("keyboard")));
        NavRail.AddHandler(LostFocusEvent, (_, _) =>
        {
            if (!NavRail.IsKeyboardFocusWithin)
                NavRail.Classes.Remove("keyboard");
        });

        // FR-110h (1): окно без системной рамки. Рамка Windows остаётся невидимой (ExtendClientArea): размер за любой край
        // и угол, привязка к краям (Win+стрелки, к краю экрана) и развёрнутое окно в пределах рабочей области — силами Windows.
        TitleBar.PointerPressed += OnTitleBarPressed;
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty || e.Property == OffScreenMarginProperty)
                UpdateMaximized();
        };
        UpdateMaximized();
        HeaderGrid.LayoutUpdated += (_, _) => FitHeader();

        // FR-101: перетаскивание файлов в окно — импорт для выбранной версии Rhino.
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
        });
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            if (DataContext is not MainWindowViewModel vm || e.DataTransfer.TryGetFiles() is not { } items)
                return;
            // Файлы и папки пакета целиком (13a).
            var files = items.Select(i => i.TryGetLocalPath()).OfType<string>().Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
            if (files.Count > 0)
                await vm.ImportFilesAsync(files);
        });
    }

    private double _hostsWidth;

    /// <summary>
    /// FR-110h (17): кнопки окна и переключатели языка и темы видны всегда; выбору Rhino тесно — прячется строка
    /// «hosts: активно N …», «Открыть hosts» остаётся.
    /// </summary>
    private void FitHeader()
    {
        var room = HeaderGrid.ColumnDefinitions[1].ActualWidth;
        if (room <= 0)
            return;
        if (HostsSlot.IsVisible)
        {
            _hostsWidth = HostsSlot.DesiredSize.Width;
            if (_hostsWidth > 0 && RhinoPicker.DesiredSize.Width >= room - 0.5)
                HostsSlot.IsVisible = false;
        }
        else if (RhinoPicker.DesiredSize.Width + _hostsWidth + 20 < room)
        {
            HostsSlot.IsVisible = true;
        }
    }

    /// <summary>Перетаскивание за шапку, двойной щелчок — развернуть / вернуть; щелчки по элементам шапки не перехватываются.</summary>
    private void OnTitleBarPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.Source is not Visual source || IsInteractive(source))
            return;
        if (e.ClickCount == 2)
            ToggleMaximized();
        else
            BeginMoveDrag(e);
        e.Handled = true;
    }

    private static bool IsInteractive(Visual source) =>
        source.GetSelfAndVisualAncestors().TakeWhile(v => v is not Border { Name: "TitleBar" })
            .Any(v => v is Button or ComboBox or TextBox or Avalonia.Controls.Primitives.ToggleButton);

    private void ToggleMaximized() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>Развёрнутое окно: поля Windows за краем экрана компенсируются, значок «вернуть».</summary>
    private void UpdateMaximized()
    {
        var maximized = WindowState == WindowState.Maximized;
        Padding = maximized ? OffScreenMargin : default;
        MaximizeIcon.IsVisible = !maximized;
        RestoreIcon.IsVisible = maximized;
        ToolTip.SetTip(MaximizeButton, maximized ? YakUI.App.Resources.Strings.Win_Restore : YakUI.App.Resources.Strings.Win_Maximize);
    }

    private void OnMinimize(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximize(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => ToggleMaximized();

    private void OnClose(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Close();
}
