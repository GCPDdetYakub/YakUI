using YakUI.Core.Platform;

namespace YakUI.Platform.Windows;

/// <summary>Mark-of-the-Web — альтернативный поток NTFS <c>Zone.Identifier</c> (FR-15).</summary>
public sealed class WindowsMarkOfTheWeb : IMarkOfTheWeb
{
    private static string Stream(string path) => path + ":Zone.Identifier";

    public bool Has(string path)
    {
        try
        {
            return File.Exists(Stream(path));
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public string? Read(string path)
    {
        try
        {
            return File.Exists(Stream(path)) ? File.ReadAllText(Stream(path)) : null;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Remove(string path)
    {
        try
        {
            if (!File.Exists(Stream(path)))
                return;
            // У файла «только чтение» поток удалить нельзя: атрибут снимается на время и возвращается.
            var attributes = File.GetAttributes(path);
            var readOnly = (attributes & FileAttributes.ReadOnly) != 0;
            if (readOnly)
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            try
            {
                File.Delete(Stream(path));
            }
            finally
            {
                if (readOnly)
                    File.SetAttributes(path, attributes);
            }
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException)
        {
            // не NTFS или нет потока — метки нет
        }
    }
}
