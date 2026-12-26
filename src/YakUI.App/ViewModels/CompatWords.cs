using System.Globalization;
using YakUI.App.Resources;
using YakUI.Core.Archive;
using YakUI.Core.Compat;

namespace YakUI.App.ViewModels;

/// <summary>0.4.19 (FR-32a): совместимость словами — метка дистрибутива, статус в карточке, причина под «Установить».</summary>
public static class CompatWords
{
    /// <summary>«Rhino 8.29 и новее · Windows и Mac»; нераспознанная метка — как есть.</summary>
    public static string Tag(DistributionTag tag) => tag.IsUnknown ? tag.Original : Rhino(tag) + " · " + Os(tag);

    public static string Rhino(DistributionTag tag) => tag.IsVersionUnknown ? tag.Original
        : tag.RhinoMajor is null ? Strings.Tag_RhinoAny : F(Strings.Tag_RhinoFrom, Number(tag));

    public static string Os(DistributionTag tag) => tag.Platform switch
    {
        DistributionPlatform.Any => Strings.Tag_OsAny,
        DistributionPlatform.Win => "Windows",
        DistributionPlatform.Mac => "Mac",
        _ => tag.Original,
    };

    /// <summary>«8» или «8.29».</summary>
    public static string Number(DistributionTag tag) =>
        string.Create(CultureInfo.InvariantCulture, $"{tag.RhinoMajor}") + (tag.RhinoMinor is > 0 and var n ? string.Create(CultureInfo.InvariantCulture, $".{n}") : "");

    /// <summary>Вторая часть строки статуса: «не для Rhino 7», «сделан для Rhino 7, обычно работает в Rhino 8»…</summary>
    public static string? Status(CompatibilityStatus status, DistributionTag? tag, FileVerdict? verdict, RhinoRelease target) => verdict?.Fit switch
    {
        FileFit.WrongRuntime => F(Strings.Fit_NotFor, target.Major),
        FileFit.NewerRhino => F(Strings.Fit_BuiltForNewer, verdict.RhinoMajor),
        _ => status switch
        {
            CompatibilityStatus.Native => F(Strings.Fit_For, target.Major),
            CompatibilityStatus.BackwardCompatible => F(Strings.Fit_Older, tag?.RhinoMajor, target.Major),
            CompatibilityStatus.Unrestricted => Strings.Fit_Any,
            CompatibilityStatus.Incompatible when tag is { Platform: DistributionPlatform.Mac } => Strings.Fit_MacOnly,
            CompatibilityStatus.Incompatible when tag is { RhinoMajor: { } m } && m == target.Major => F(Strings.Fit_NeedMinor, Number(tag)),
            CompatibilityStatus.Incompatible => F(Strings.Fit_NotFor, target.Major),
            _ => null,
        },
    };

    /// <summary>Почему не ставится — под серой «Установить»; null — препятствия по метке и файлу нет.</summary>
    public static string? Blocked(CompatibilityStatus? status, DistributionTag? tag, FileVerdict? verdict, RhinoRelease target) =>
        verdict is { Fit: FileFit.WrongRuntime } v ? F(Strings.Fit_BlockedRuntime, v.Runtime, target.Major)
        : status != CompatibilityStatus.Incompatible ? null
        : tag is { Platform: DistributionPlatform.Mac } ? Strings.Status_TipMac
        : tag is { RhinoMajor: { } m } && m == target.Major
            ? F(Strings.Fit_BlockedMinor, Number(tag), string.Create(CultureInfo.InvariantCulture, $"{target.Major}.{target.Minor}"))
            : F(Strings.Fit_BlockedRhino, tag?.RhinoMajor, target.Major);

    private static string F(string text, params object?[] args) => string.Format(CultureInfo.CurrentCulture, text, args);
}
