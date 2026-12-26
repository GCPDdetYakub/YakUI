using System.Globalization;

namespace YakUI.Core.Install;

/// <summary>
/// 0.4.19 (FR-57g): отключение ручного плагина в одной версии Rhino — пустой файл <c>&lt;имя&gt;.no&lt;N&gt;</c> рядом с
/// <c>.gha</c>. Rhino 8 и новее проверяет свой номер; Grasshopper в Rhino 7 — только <c>.no6</c> (<c>.no7</c> не действует).
/// Проверено вызовом кода Grasshopper 7.39 и 8.38 на временной папке: и для <c>Libraries</c>, и для папок <c>.ghlink</c>.
/// </summary>
public static class GhNoLoad
{
    /// <summary>С этой версии номер в имени файла — номер Rhino; раньше — всегда 6.</summary>
    private const int FirstOwnNumber = 8;

    public static bool CanSwitch(int major) => major >= 6;

    public static string FileFor(string gha, int major) =>
        Path.ChangeExtension(gha, string.Create(CultureInfo.InvariantCulture, $".no{(major >= FirstOwnNumber ? major : 6)}"));

    public static bool IsDisabled(string gha, int major) => File.Exists(FileFor(gha, major));

    /// <summary>Отключён целиком: файл есть у каждой сборки плагина.</summary>
    public static bool IsDisabled(IReadOnlyCollection<string> gha, int major) => gha.Count > 0 && gha.All(f => IsDisabled(f, major));

    /// <summary>Создать недостающие файлы; возвращает созданные.</summary>
    public static IReadOnlyList<string> Disable(IEnumerable<string> gha, int major)
    {
        if (!CanSwitch(major))
            throw new ArgumentOutOfRangeException(nameof(major));
        var created = new List<string>();
        foreach (var file in gha.Select(f => FileFor(f, major)).Distinct(StringComparer.OrdinalIgnoreCase).Where(f => !File.Exists(f)))
        {
            File.Create(file).Dispose();
            created.Add(file);
        }

        return created;
    }

    /// <summary>Удалить файлы <c>.no&lt;N&gt;</c> этих сборок; возвращает удалённые.</summary>
    public static IReadOnlyList<string> Enable(IEnumerable<string> gha, int major)
    {
        if (!CanSwitch(major))
            throw new ArgumentOutOfRangeException(nameof(major));
        var removed = new List<string>();
        foreach (var file in gha.Select(f => FileFor(f, major)).Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists))
        {
            File.Delete(file);
            removed.Add(file);
        }

        return removed;
    }

    /// <summary>Версии Rhino из записанных в реестре файлов <c>.no&lt;N&gt;</c> — повторяются при обновлении плагина.</summary>
    public static IReadOnlyList<int> MajorsOf(IEnumerable<string> links) => links.Select(Path.GetExtension)
        .Select(e => e is { Length: > 3 } && e.StartsWith(".no", StringComparison.OrdinalIgnoreCase)
                     && int.TryParse(e.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)
        .Where(CanSwitch).Distinct().ToList();

    /// <summary>Файлы <c>.no&lt;N&gt;</c> рядом со сборкой — удаляются вместе с ней.</summary>
    public static IReadOnlyList<string> CompanionsOf(string gha)
    {
        var dir = Path.GetDirectoryName(gha);
        if (dir is null || !Directory.Exists(dir))
            return [];
        var name = Path.GetFileNameWithoutExtension(gha);
        return Directory.EnumerateFiles(dir).Where(f =>
            Path.GetFileNameWithoutExtension(f).Equals(name, StringComparison.OrdinalIgnoreCase)
            && Path.GetExtension(f) is { Length: > 3 } e && e.StartsWith(".no", StringComparison.OrdinalIgnoreCase) && e.Skip(3).All(char.IsAsciiDigit)).ToList();
    }
}
