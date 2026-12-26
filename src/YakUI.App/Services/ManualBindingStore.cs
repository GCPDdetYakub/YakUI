using YakUI.Core.Settings;

namespace YakUI.App.Services;

/// <summary>
/// 0.4.16 (FR-57c): ручная привязка объектов к плагину в settings.json — ключ группы → ключ плагина, «» — «Отвязать».
/// Одна на все версии Rhino; запись снимается, если папки объектов больше нет.
/// </summary>
public sealed class ManualBindingStore(AppSettings settings, Action save)
{
    private readonly object _lock = new();

    /// <summary>Текущие привязки; записи групп-папок UserObjects, которых нет на диске, снимаются.</summary>
    public IReadOnlyDictionary<string, string> Current(string userObjectsDirectory)
    {
        lock (_lock)
        {
            var map = settings.ManualBindings ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var gone = map.Keys.Where(k => k.StartsWith("UserObjects|", StringComparison.OrdinalIgnoreCase)
                                           && !Directory.Exists(Path.Combine(userObjectsDirectory, k["UserObjects|".Length..]))
                                           && !File.Exists(Path.Combine(userObjectsDirectory, k["UserObjects|".Length..] + ".ghuser"))).ToList();
            foreach (var k in gone)
                map.Remove(k);
            if (gone.Count > 0)
                save();
            return new Dictionary<string, string>(map, StringComparer.OrdinalIgnoreCase);
        }
    }

    public void Bind(string groupKey, string pluginKey) => Set(groupKey, pluginKey);

    /// <summary>«Отвязать»: часть — снова отдельной карточкой, автоматика её не привязывает.</summary>
    public void Unbind(string groupKey) => Set(groupKey, "");

    private void Set(string groupKey, string value)
    {
        lock (_lock)
        {
            (settings.ManualBindings ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase))[groupKey] = value;
            save();
        }
    }
}
