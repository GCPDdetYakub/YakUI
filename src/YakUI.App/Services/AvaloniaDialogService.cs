using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Styling;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using YakUI.App.Resources;

namespace YakUI.App.Services;

/// <summary>Модальные диалоги поверх главного окна (FR-85) — общий вид <see cref="YakDialog"/> (дизайн-код, раздел 5).</summary>
public sealed class AvaloniaDialogService : IDialogService
{
    public async Task<bool> ConfirmAsync(string title, string message, string confirmText)
    {
        var result = false;
        var ok = new Button { Content = confirmText, Classes = { "accent" }, IsDefault = true, Name = "DialogOk" };
        var cancel = new Button { Content = Strings.Dlg_Cancel, Name = "DialogCancel" };
        var dialog = YakDialog.Create(title, Text(message, 480), [cancel, ok], 520);
        ok.Click += (_, _) => { result = true; dialog.Close(); };
        cancel.Click += (_, _) => dialog.Close();
        await YakDialog.ShowAsync(dialog);
        return result;
    }

    public async Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> buttons, Func<int, bool>? keepOpen = null, bool closeButton = true)
    {
        var result = -1;
        await YakDialog.ShowAsync(ChoiceWindow(title, message, buttons, i => result = i, keepOpen, closeButton));
        return result;
    }

    internal static Window ChoiceWindow(string title, string message, IReadOnlyList<string> buttons, Action<int> chosen, Func<int, bool>? keepOpen = null, bool closeButton = true)
    {
        var list = new List<Button>();
        Window? dialog = null;
        if (closeButton)
        {
            var close = new Button { Content = Strings.Dlg_Close, Name = "DialogCancel" };
            close.Click += (_, _) => dialog!.Close();
            list.Add(close);
        }

        // Главное действие (первое) — крайнее справа.
        for (var i = buttons.Count - 1; i >= 0; i--)
        {
            var index = i;
            var b = new Button { Content = buttons[i], IsDefault = i == 0 };
            if (i == 0)
                b.Classes.Add("accent");
            b.Click += (_, _) =>
            {
                if (keepOpen?.Invoke(index) == true)
                    return;
                chosen(index);
                dialog!.Close();
            };
            list.Add(b);
        }

        dialog = YakDialog.Create(title, Text(message, 580, selectable: true), list, 620);
        return dialog;
    }

    public async Task<bool> ConfirmFilesAsync(string title, string message, IReadOnlyList<string> groups, IReadOnlyList<string> files, string confirmText)
    {
        var result = false;
        var body = new StackPanel { Spacing = 8, MaxWidth = 560 };
        body.Children.Add(Text(message, 560));
        foreach (var g in groups)
            body.Children.Add(PathText(g));

        if (files.Count > 0)
        {
            // Полный список — виртуализированный, с прокруткой; каждый путь переносится только по «\».
            var list = new ListBox
            {
                ItemsSource = files,
                MaxHeight = 220,
                Name = "DialogFiles",
                IsVisible = false,
                Background = Brushes.Transparent,
                ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((path, _) => PathText(path ?? "", 520)),
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            list.Styles.Add(new Avalonia.Styling.Style(x => x.OfType<ListBoxItem>())
            {
                Setters = { new Avalonia.Styling.Setter(ListBoxItem.PaddingProperty, new Thickness(0, 1)), new Avalonia.Styling.Setter(ListBoxItem.MinHeightProperty, 0d) },
            });
            var show = new Button { Classes = { "link" }, Content = Strings.Dlg_ShowFiles, Name = "DialogShowFiles", Padding = new Thickness(0), MinHeight = 0 };
            show.Click += (_, _) =>
            {
                list.IsVisible = !list.IsVisible;
                show.Content = list.IsVisible ? Strings.Dlg_HideFiles : Strings.Dlg_ShowFiles;
            };
            body.Children.Add(show);
            body.Children.Add(list);
        }

        var ok = new Button { Content = confirmText, Classes = { "accent" }, IsDefault = true, Name = "DialogOk" };
        var cancel = new Button { Content = Strings.Dlg_Cancel, Name = "DialogCancel" };
        var dialog = YakDialog.Create(title, body, [cancel, ok], 600);
        ok.Click += (_, _) => { result = true; dialog.Close(); };
        cancel.Click += (_, _) => dialog.Close();
        await YakDialog.ShowAsync(dialog);
        return result;
    }

    public async Task<int> PickAsync(string title, string message, IReadOnlyList<string> items, string confirmText)
    {
        var result = -1;
        var list = new ListBox { ItemsSource = items, MaxHeight = 320, MinWidth = 380, Name = "DialogList" };
        var ok = new Button { Content = confirmText, Classes = { "accent" }, IsDefault = true, Name = "DialogOk" };
        var cancel = new Button { Content = Strings.Dlg_Cancel, Name = "DialogCancel" };
        ok.IsEnabled = false;
        list.SelectionChanged += (_, _) => ok.IsEnabled = list.SelectedIndex >= 0;
        var body = new StackPanel { Spacing = 12, Children = { Text(message, 480), list } };
        var dialog = YakDialog.Create(title, body, [cancel, ok], 520);
        ok.Click += (_, _) => { result = list.SelectedIndex; dialog.Close(); };
        list.DoubleTapped += (_, _) => { if (list.SelectedIndex >= 0) { result = list.SelectedIndex; dialog.Close(); } };
        cancel.Click += (_, _) => dialog.Close();
        await YakDialog.ShowAsync(dialog);
        return result;
    }

    private static Control Text(string message, double maxWidth, bool selectable = false) => selectable
        ? new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = maxWidth, FontSize = 14 }
        : new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = maxWidth, FontSize = 14 };

    /// <summary>
    /// Строка с путём: подпись Inter 13 («Папка: »), путь — Plex Mono 12 кусками «Grasshopper\», «Libraries\», … в WrapPanel:
    /// перенос только между кусками, т. е. после «\» («C:» не отрывается).
    /// </summary>
    internal static Control PathText(string line, double maxWidth = 560)
    {
        var panel = new WrapPanel { Orientation = Orientation.Horizontal, MaxWidth = maxWidth };
        var colon = line.IndexOf(": ", StringComparison.Ordinal);
        if (colon > 0 && !line[..colon].Contains('\\'))
        {
            panel.Children.Add(new TextBlock { Text = line[..(colon + 2)], FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            line = line[(colon + 2)..];
        }

        foreach (var segment in Segments(line))
        {
            var tb = new TextBlock { Text = segment, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = maxWidth, VerticalAlignment = VerticalAlignment.Center };
            tb[!TextBlock.FontFamilyProperty] = tb.GetResourceObservable("MonoFont").ToBinding();
            panel.Children.Add(tb);
        }

        return panel;
    }

    /// <summary>Куски пути для переноса: каждый кончается «\» (последний — как есть).</summary>
    internal static IReadOnlyList<string> Segments(string path)
    {
        var result = new List<string>();
        var start = 0;
        for (var i = 0; i < path.Length; i++)
        {
            if (path[i] == '\\')
            {
                result.Add(path[start..(i + 1)]);
                start = i + 1;
            }
        }

        if (start < path.Length)
            result.Add(path[start..]);
        return result;
    }
}
