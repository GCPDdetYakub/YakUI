namespace YakUI.App.Controls;

/// <summary>Буква шкалы A–Z (FR-110d): подпись, место на шкале 0…1 и индекс первого пакета на эту букву.</summary>
public sealed record AzMark(string Label, double Fraction, int Index);

/// <summary>Буквы шкалы по отсортированному по имени списку: только буквы, с которых начинаются пакеты; цифры и знаки — «#».</summary>
public static class AzMarks
{
    public static string KeyOf(string name)
    {
        var c = name.Length > 0 ? char.ToUpperInvariant(name[0]) : '#';
        return c is >= 'A' and <= 'Z' ? c.ToString() : "#";
    }

    /// <summary>
    /// Буква стоит там, где в списке начинаются её пакеты (доля индекса); повторная буква не добавляется. «#» — всегда
    /// сверху (так её видно при любой сортировке).
    /// </summary>
    public static IReadOnlyList<AzMark> Build(IReadOnlyList<string> names)
    {
        var marks = new List<AzMark>();
        if (names.Count == 0)
            return marks;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < names.Count; i++)
        {
            var key = KeyOf(names[i]);
            if (seen.Add(key))
                marks.Add(new AzMark(key, key == "#" ? 0 : (double)i / names.Count, i));
        }

        return marks.OrderBy(m => m.Fraction).ThenBy(m => m.Label == "#" ? 0 : 1).ToList();
    }
}
