using YakUI.Core.Settings;

namespace YakUI.App.Services;

/// <summary>
/// Избранное (FR-22b): имена пакетов, для всех версий Rhino сразу. Хранится в <c>settings.json</c>, а не в базе —
/// переживает карантин базы.
/// </summary>
public sealed class FavoritesService
{
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly HashSet<string> _names;
    private readonly object _lock = new();

    public FavoritesService(AppSettings settings, Action save)
    {
        _settings = settings;
        _save = save;
        _names = new HashSet<string>(settings.Favorites ?? [], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Пакет добавлен или убран; аргумент — имя пакета.</summary>
    public event Action<string>? Changed;

    public bool Contains(string name)
    {
        lock (_lock)
            return _names.Contains(name);
    }

    /// <summary>Копия для фильтра каталога (используется в фоновом потоке).</summary>
    public IReadOnlySet<string> Snapshot()
    {
        lock (_lock)
            return new HashSet<string>(_names, StringComparer.OrdinalIgnoreCase);
    }

    public void Toggle(string name)
    {
        lock (_lock)
        {
            if (!_names.Remove(name))
                _names.Add(name);
            _settings.Favorites = _names.Order(StringComparer.OrdinalIgnoreCase).ToList();
        }

        _save();
        Changed?.Invoke(name);
    }
}
