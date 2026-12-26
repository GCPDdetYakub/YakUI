using System.Collections;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace YakUI.App.Controls;

/// <summary>
/// Позиция прокрутки при обновлении списка (FR-110d): список пересоздаётся целиком (догрузка каталога, новые пакеты,
/// иконки), а первая видимая строка остаётся на месте; стоял в начале — остаётся в начале. Строки одинаковой высоты
/// (ряды плиток, строки списка) — высота строки берётся из прокрутки до обновления.
/// </summary>
public sealed class ScrollAnchor
{
    private readonly ItemsControl _list;
    private readonly Func<object, string?> _keyOf;
    private ScrollViewer? _scroll;
    private int _restoreVersion;

    private ScrollAnchor(ItemsControl list, Func<object, string?> keyOf)
    {
        _list = list;
        _keyOf = keyOf;
        list.PropertyChanged += OnListPropertyChanged;
    }

    /// <summary>Подключить к списку; <paramref name="keyOf"/> — ключ строки (имя первого пакета ряда).</summary>
    public static ScrollAnchor Attach(ItemsControl list, Func<object, string?> keyOf) => new(list, keyOf);

    /// <summary>Область прокрутки списка (PART_ScrollViewer шаблона).</summary>
    public ScrollViewer? Scroll
    {
        get => _scroll;
        set => _scroll = value;
    }

    /// <summary>Индекс строки, куда встать после обновления: та же строка по ключу, иначе — та же позиция.</summary>
    internal static int NewIndex(IList oldItems, IList newItems, int firstVisible, Func<object, string?> keyOf)
    {
        if (firstVisible <= 0 || oldItems.Count == 0)
            return 0;
        firstVisible = Math.Min(firstVisible, oldItems.Count - 1);
        if (oldItems[firstVisible] is { } anchor && keyOf(anchor) is { } key)
        {
            for (var i = 0; i < newItems.Count; i++)
            {
                if (newItems[i] is { } row && keyOf(row) == key)
                    return i;
            }
        }

        return Math.Min(firstVisible, Math.Max(0, newItems.Count - 1));
    }

    private void OnListPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != ItemsControl.ItemsSourceProperty || _scroll is not { } sv)
            return;
        var oldItems = e.OldValue as IList ?? Array.Empty<object>();
        var newItems = e.NewValue as IList ?? Array.Empty<object>();
        var offset = sv.Offset.Y;
        var rowHeight = oldItems.Count > 0 && sv.Extent.Height > 0 ? sv.Extent.Height / oldItems.Count : 0;

        int index;
        double remainder;
        if (rowHeight <= 0 || offset < 0.5)
        {
            index = 0;
            remainder = 0;
        }
        else
        {
            var first = (int)(offset / rowHeight);
            remainder = offset - first * rowHeight;
            index = NewIndex(oldItems, newItems, first, _keyOf);
        }

        var target = index * rowHeight + remainder;
        var version = ++_restoreVersion;
        sv.Offset = new Vector(sv.Offset.X, target);

        // Виртуализация пересчитывает высоту после раскладки — повторно ставим ту же позицию.
        Dispatcher.UIThread.Post(() =>
        {
            if (version != _restoreVersion)
                return;
            var max = Math.Max(0, sv.Extent.Height - sv.Viewport.Height);
            sv.Offset = new Vector(sv.Offset.X, Math.Min(target, max));
        }, DispatcherPriority.Loaded);
    }
}
