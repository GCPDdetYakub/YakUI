using Microsoft.VisualBasic.FileIO;
using YakUI.Core.Platform;

namespace YakUI.Platform.Windows;

/// <summary>Корзина Windows через оболочку (FR-57): файл или папка целиком, без окон подтверждения оболочки.</summary>
public sealed class WindowsRecycleBin : IRecycleBin
{
    public void Recycle(string path)
    {
        if (Directory.Exists(path))
            FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
        else if (File.Exists(path))
            FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
    }
}
