using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using YakUI.Core.Settings;

namespace YakUI.App.Services;

/// <summary>Обращения к оболочке Avalonia: тема (FR-83) и диалоги выбора папки/файла.</summary>
public static class AppShell
{
    /// <summary>«Как в системе» — ThemeVariant.Default: Avalonia следует теме Windows и меняет её на лету.</summary>
    public static void ApplyTheme(AppTheme theme)
    {
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = theme switch
            {
                AppTheme.Light => ThemeVariant.Light,
                AppTheme.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
        }
    }

    /// <summary>Мастер первого запуска (FR-18) — модальное окно поверх главного.</summary>
    public static async Task ShowWizardAsync(ViewModels.FirstRunViewModel vm)
    {
        var owner = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        var window = new Window
        {
            Title = Resources.Strings.Wiz_Title,
            Width = 760 + 32,
            Height = 560 + 32 + 48,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        YakDialog.Decorate(window, Resources.Strings.Wiz_Title, new Views.FirstRunView { DataContext = vm });
        vm.CloseRequested += window.Close;
        window.Closed += (_, _) => vm.OnClosed();
        _ = vm.LoadAsync();
        if (owner is not null)
            await window.ShowDialog(owner);
        else
            window.Show();
    }

    /// <summary>Окно установки (FR-40, FR-45); null — отмена.</summary>
    public static async Task<ViewModels.InstallChoice?> ShowInstallOptionsAsync(ViewModels.InstallOptionsViewModel vm)
    {
        var owner = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (owner is null)
            return null;
        var window = new Window
        {
            Title = Resources.Strings.Io_WindowTitle,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        YakDialog.Decorate(window, Resources.Strings.Io_WindowTitle, new Views.InstallOptionsView { DataContext = vm });
        vm.CloseRequested += window.Close;
        await window.ShowDialog(owner);
        return vm.Result;
    }

    private static TopLevel? Top =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    public static async Task<string?> PickFolderAsync(string title)
    {
        if (Top?.StorageProvider is not { CanPickFolder: true } sp)
            return null;
        var result = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return result.FirstOrDefault()?.TryGetLocalPath();
    }

    public static async Task<string?> PickFileAsync(string title, string filterName, string pattern)
    {
        if (Top?.StorageProvider is not { CanOpen: true } sp)
            return null;
        var result = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(filterName) { Patterns = pattern.Split(';', StringSplitOptions.RemoveEmptyEntries) }],
        });
        return result.FirstOrDefault()?.TryGetLocalPath();
    }

    /// <summary>Диалог «Сохранить как» и запись текста в UTF-8 с BOM (FR-06); путь или null — отменено.</summary>
    public static async Task<string?> SaveTextFileAsync(string title, string suggestedName, string text)
    {
        if (Top?.StorageProvider is not { CanSave: true } sp)
            return null;
        var file = await sp.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = "txt",
            FileTypeChoices = [new FilePickerFileType("Text") { Patterns = ["*.txt"] }],
        });
        if (file?.TryGetLocalPath() is not { } path)
            return null;
        await File.WriteAllTextAsync(path, text, new System.Text.UTF8Encoding(true));
        return path;
    }

    /// <summary>Диалог «Сохранить как» для файла с расширением; путь или null — отменено (FR-106).</summary>
    public static async Task<string?> PickSaveFileAsync(string title, string suggestedName, string extension, string filterName)
    {
        if (Top?.StorageProvider is not { CanSave: true } sp)
            return null;
        var file = await sp.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = extension,
            FileTypeChoices = [new FilePickerFileType(filterName) { Patterns = ["*." + extension] }],
        });
        return file?.TryGetLocalPath();
    }

    /// <summary>Окно «Открыть список» (FR-106).</summary>
    public static async Task ShowShareOpenAsync(ViewModels.ShareOpenViewModel vm)
    {
        var owner = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        var window = new Window
        {
            Title = Resources.Strings.Share_OpenWindow,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        YakDialog.Decorate(window, Resources.Strings.Share_OpenWindow, new Views.ShareOpenView { DataContext = vm });
        vm.CloseRequested += window.Close;
        if (owner is not null)
            await window.ShowDialog(owner);
        else
            window.Show();
    }

    /// <summary>Скопировать текст в буфер обмена (FR-06 «Скопировать отчёт»).</summary>
    public static async Task CopyToClipboardAsync(string text)
    {
        if (Top?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(text);
    }
}
