using Avalonia.Media;

namespace YakUI.App.Controls;

/// <summary>
/// Значки Lucide (ISC, текст лицензии — <c>licenses\Lucide-LICENSE.txt</c>; FR-110h, п. 12): контуры viewBox 24, рисуются
/// линией 1.6 со скруглёнными концами и стыками, без заливки.
/// </summary>
public static class LucideIcons
{
    /// <summary>Lucide <c>settings</c>: шестерёнка и круг r 3 в центре.</summary>
    public const string SettingsData =
        "M12.22 2h-.44a2 2 0 0 0-2 2v.18a2 2 0 0 1-1 1.73l-.43.25a2 2 0 0 1-2 0l-.15-.08a2 2 0 0 0-2.73.73l-.22.38a2 2 0 0 0 .73 2.73l.15.1a2 2 0 0 1 1 1.72v.51a2 2 0 0 1-1 1.74l-.15.09a2 2 0 0 0-.73 2.73l.22.38a2 2 0 0 0 2.73.73l.15-.08a2 2 0 0 1 2 0l.43.25a2 2 0 0 1 1 1.73V20a2 2 0 0 0 2 2h.44a2 2 0 0 0 2-2v-.18a2 2 0 0 1 1-1.73l.43-.25a2 2 0 0 1 2 0l.15.08a2 2 0 0 0 2.73-.73l.22-.39a2 2 0 0 0-.73-2.73l-.15-.08a2 2 0 0 1-1-1.74v-.5a2 2 0 0 1 1-1.74l.15-.09a2 2 0 0 0 .73-2.73l-.22-.38a2 2 0 0 0-2.73-.73l-.15.08a2 2 0 0 1-2 0l-.43-.25a2 2 0 0 1-1-1.73V4a2 2 0 0 0-2-2z"
        + " M15 12a3 3 0 1 1-6 0a3 3 0 1 1 6 0z";

    /// <summary>Lucide <c>refresh-cw</c>: две стрелки по кругу.</summary>
    public const string RefreshData =
        "M3 12a9 9 0 0 1 9-9 9.75 9.75 0 0 1 6.74 2.74L21 8 M21 3v5h-5 M21 12a9 9 0 0 1-9 9 9.75 9.75 0 0 1-6.74-2.74L3 16 M8 16H3v5";

    public static Geometry Settings { get; } = Geometry.Parse(SettingsData);

    public static Geometry Refresh { get; } = Geometry.Parse(RefreshData);
}
