using System.Globalization;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using YakUI.App.Resources;
using YakUI.Core.Catalog;
using YakUI.Core.Compat;

namespace YakUI.App.ViewModels;

/// <summary>Строка каталога (FR-22, FR-30 — кратко).</summary>
public sealed partial class CatalogItemViewModel : ObservableObject, Controls.IColumnTips
{
    /// <summary>Звёздочка «Избранное» (FR-22b).</summary>
    [ObservableProperty]
    private bool _isFavorite;

    /// <summary>Выбранная плитка — рамка Accent (FR-110a).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHighlighted))]
    private bool _isSelected;

    /// <summary>Галочка (FR-110g, п. 7) — отдельно от подсветки.</summary>
    [ObservableProperty]
    private bool _isChecked;

    /// <summary>Рамка Accent — подсвеченная строка (щелчок, Ctrl, Shift).</summary>
    public bool IsHighlighted => IsSelected;

    /// <summary>Ход установки или обновления (FR-84a); общий с карточкой и «Установленными».</summary>
    public PackageProgress Progress { get; init; } = new();

    private IReadOnlySet<int> _hiddenColumns = new HashSet<int>();

    /// <summary>Подсказка строки списка: имя, ошибка установки и сведения спрятанных столбцов (FR-110g, п. 10).</summary>
    public string RowTip => string.Join(Environment.NewLine, new[]
    {
        Name, Progress.ErrorText, _hiddenColumns.Contains(3) ? InstalledText : null, _hiddenColumns.Contains(4) ? UpdateText : null,
    }.Where(t => !string.IsNullOrEmpty(t)));

    public void SetHiddenColumns(IReadOnlySet<int> columns)
    {
        _hiddenColumns = columns;
        OnPropertyChanged(nameof(RowTip));
    }

    public CatalogItemViewModel(CatalogEntry entry, PackageIconViewModel? icon = null)
    {
        Entry = entry;
        Icon = icon ?? new PackageIconViewModel(entry.Package.Name, null, null);
        var p = entry.Package;

        Name = p.Name;
        Authors = p.Authors ?? "";
        Description = FirstLine(p.Description);
        // FR-110a: пока версии не загружены — «уточняется»; загрузка не удалась — «не удалось уточнить» с причиной (FR-21).
        var failed = entry.IsPending && p.FailReason is not null;
        var pendingText = failed ? Strings.Status_RefineFailed : Strings.Status_Pending;
        Version = entry.TargetVersion ?? (entry.IsPending ? pendingText : "");
        IsPrerelease = entry.TargetVersionIsPrerelease;
        Downloads = string.Format(CultureInfo.CurrentCulture, Strings.Cat_Downloads, p.DownloadCount.ToString("N0", CultureInfo.CurrentCulture));
        IsInstalled = entry.InstalledVersion is not null;
        IsPending = entry.IsPending;
        IsMacOnly = p.IsMacOnly;
        InstalledText = entry.InstalledVersion is { } iv ? string.Format(CultureInfo.CurrentCulture, Strings.Cat_Installed, iv) : null;
        UpdateText = entry.HasUpdate ? string.Format(CultureInfo.CurrentCulture, Strings.Cat_UpdateTo, entry.TargetVersion) : null;

        StatusText = entry.Status is { } s ? StatusName(s, entry.StatusTag) : IsPending ? pendingText : null;
        StatusTip = failed ? string.Format(CultureInfo.CurrentCulture, Strings.Status_FailedTip, p.FailReason)
            : entry.Status is { } st ? StatusReason(st, entry.StatusTag, entry.FileVerdict) ?? StatusText : StatusText;
        IsNative = entry.Status == CompatibilityStatus.Native;
        IsBackward = entry.Status == CompatibilityStatus.BackwardCompatible;
        IsUnrestricted = entry.Status == CompatibilityStatus.Unrestricted;
        IsIncompatible = entry.Status == CompatibilityStatus.Incompatible;
        IsUnknown = entry.Status == CompatibilityStatus.Unknown;

        // FR-34a (до шага 2.6): первая буква имени на цветном фоне, цвет — из хэша имени.
        Initial = Name.Length > 0 ? char.ToUpperInvariant(Name[0]).ToString() : "?";
        InitialBrush = new ImmutableSolidColorBrush(ColorFromName(Name)); // создаётся в фоновом потоке
    }

    public CatalogEntry Entry { get; }

    /// <summary>Иконка пакета (FR-34); пока не загружена — заглушка FR-34a.</summary>
    public PackageIconViewModel Icon { get; }

    public string Name { get; }

    public string Authors { get; }

    public string? Description { get; }

    public string Version { get; }

    public bool IsPrerelease { get; }

    public string Downloads { get; }


    public bool IsInstalled { get; }

    public string? StatusText { get; }

    public bool IsNative { get; }

    public bool IsBackward { get; }

    public bool IsUnrestricted { get; }

    public bool IsIncompatible { get; }

    public bool IsUnknown { get; }

    public bool IsPending { get; }

    /// <summary>Подсказка статуса: у «не удалось уточнить» — причина.</summary>
    public string? StatusTip { get; }

    public bool IsMacOnly { get; }

    public string? InstalledText { get; }

    public string? UpdateText { get; }

    public string Initial { get; }

    public IBrush InitialBrush { get; }

    /// <summary>0.4.17 (FR-22): статус называется по метке — «RH8» (major) или «Any»; совместимость показывает цвет точки.</summary>
    public static string StatusName(CompatibilityStatus s, DistributionTag? tag) =>
        s == CompatibilityStatus.Unknown ? Strings.Status_Unknown
        : tag?.RhinoMajor is { } m ? "RH" + m.ToString(CultureInfo.InvariantCulture) : "Any";

    /// <summary>Подсказка к метке: что значит цвет точки и почему версия не ставится.</summary>
    public static string? StatusReason(CompatibilityStatus s, DistributionTag? tag, YakUI.Core.Archive.FileVerdict? verdict = null) => s switch
    {
        CompatibilityStatus.Incompatible when verdict is { Fit: YakUI.Core.Archive.FileFit.WrongRuntime } => Format(Strings.Fit_TipRuntime, verdict.Runtime),
        CompatibilityStatus.BackwardCompatible when verdict is { Fit: YakUI.Core.Archive.FileFit.NewerRhino } => Format(Strings.Fit_TipNewer, verdict.RhinoMajor),
        CompatibilityStatus.Unrestricted => Strings.Status_TipAny,
        CompatibilityStatus.Native => Format(Strings.Status_TipSame, tag?.RhinoMajor),
        CompatibilityStatus.BackwardCompatible => Strings.Status_BackwardHint,
        CompatibilityStatus.Incompatible when tag is { Platform: DistributionPlatform.Mac } => Strings.Status_TipMac,
        CompatibilityStatus.Incompatible => Format(Strings.Status_TipNewer, tag?.RhinoMajor + (tag?.RhinoMinor is > 0 and var n ? "." + n : "")),
        _ => null,
    };

    /// <summary>0.4.19 (FR-32a): статус с учётом проверки по файлу; красная метка автора не смягчается.</summary>
    public static CompatibilityStatus? Effective(CompatibilityStatus? byTag, YakUI.Core.Archive.FileVerdict? verdict) =>
        byTag is null or CompatibilityStatus.Incompatible ? byTag : verdict?.Fit switch
        {
            YakUI.Core.Archive.FileFit.WrongRuntime => CompatibilityStatus.Incompatible,
            YakUI.Core.Archive.FileFit.NewerRhino => CompatibilityStatus.BackwardCompatible,
            _ => byTag,
        };

    private static string Format(string text, object? arg) => string.Format(CultureInfo.CurrentCulture, text, arg);

    private static string? FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var line = text.Trim().Split('\n', 2)[0].Trim();
        return line.Length > 220 ? line[..220] + "…" : line;
    }

    /// <summary>
    /// Стабильный оттенок серого по имени (FNV-1a) для заглушки иконки: макет G — без цветных фонов, белая буква читается
    /// в обеих темах.
    /// </summary>
    internal static Color ColorFromName(string name)
    {
        uint h = 2166136261;
        foreach (var ch in name.ToLowerInvariant())
            h = (h ^ ch) * 16777619;
        return Shades[h % (uint)Shades.Length];
    }

    private static readonly Color[] Shades = [Color.Parse("#1C1C1C"), Color.Parse("#3A3935"), Color.Parse("#55544F"), Color.Parse("#7A7872")];

    private static Color HslToColor(double h, double s, double l)
    {
        var c = (1 - Math.Abs(2 * l - 1)) * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = l - c / 2;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0d),
            < 120 => (x, c, 0d),
            < 180 => (0d, c, x),
            < 240 => (0d, x, c),
            < 300 => (x, 0d, c),
            _ => (c, 0d, x),
        };
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }
}
