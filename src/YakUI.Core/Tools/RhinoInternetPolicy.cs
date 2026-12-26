using YakUI.Core.Localization;
using YakUI.Core.Platform;

namespace YakUI.Core.Tools;

/// <summary>
/// FR-14b: <c>SOFTWARE\McNeel\DisableInternetAccess = 1</c> (HKLM или HKCU) — Rhino запрещает yak выход в интернет,
/// yak отказывает с «Internet access disabled by Rhino». Только чтение; запросы YakUI к серверу ключ не затрагивает.
/// </summary>
public static class RhinoInternetPolicy
{
    private const string KeyPath = @"SOFTWARE\McNeel";
    private const string ValueName = "DisableInternetAccess";

    public static bool IsInternetDisabled(IRegistryReader registry) =>
        new[] { (RegistryRoot.LocalMachine, RegistryViewKind.Registry64), (RegistryRoot.LocalMachine, RegistryViewKind.Registry32),
                (RegistryRoot.CurrentUser, RegistryViewKind.Registry64) }
            .Any(x => IsOn(Safe(() => registry.GetString(x.Item1, KeyPath, ValueName, x.Item2))));

    /// <summary>Текст для «Настроек», журнала и причины у режима «В Rhino как пакет»; null — ключа нет.</summary>
    public static string? Problem(IRegistryReader registry) => IsInternetDisabled(registry)
        ? L.T("RhinoInternetPolicy.Disabled", $"Rhino запрещает yak выходить в интернет (McNeel → DisableInternetAccess). Установка идёт встроенным установщиком; сборка пакетов из архивов недоступна.")
        : null;

    private static bool IsOn(string? v) => v is not null && (v.Trim() == "1" || v.Trim().Equals("true", StringComparison.OrdinalIgnoreCase));

    private static string? Safe(Func<string?> read)
    {
        try
        {
            return read();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }
}
