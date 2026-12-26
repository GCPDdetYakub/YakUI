using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YakUI.App.Resources;

namespace YakUI.App.ViewModels;

/// <summary>
/// Выделение и отметки в каталоге (FR-110g, п. 7): щелчок / Ctrl / Shift только подсвечивают, карточка — по последней
/// подсвеченной. Галочки — отдельно: сохраняются при поиске, фильтрах, сортировке, смене вида и раздела — до установки,
/// «Снять все» или закрытия YakUI. «Установить / Скачать отмеченные» — по всем галочкам, в том числе скрытым.
/// </summary>
public sealed partial class CatalogViewModel
{
    private CatalogItemViewModel? _anchor;

    /// <summary>Отмеченные галочкой пакеты по имени — последняя известная строка каждого (скрытые фильтром тоже).</summary>
    private readonly Dictionary<string, CatalogItemViewModel> _checked = new(StringComparer.OrdinalIgnoreCase);

    private bool _propagating;

    /// <summary>Все отмеченные галочкой, в порядке имени.</summary>
    public IReadOnlyList<CatalogItemViewModel> Marked =>
        _checked.Values.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Подсвеченные строки (щелчок, Ctrl, Shift).</summary>
    public IReadOnlyList<CatalogItemViewModel> Highlighted => Items.Where(i => i.IsSelected).ToList();

    public bool HasMarked => _checked.Count > 0;

    /// <summary>«Отмечено: N» — все галочки, включая скрытые фильтром.</summary>
    public string MarkedText => string.Format(CultureInfo.CurrentCulture, Strings.Cat_Marked, _checked.Count);

    /// <summary>Причина неактивности «… отмеченные»; null — активны.</summary>
    public string? MarkedReason => _checked.Count == 0 ? Strings.Lc_NothingChecked : null;

    /// <summary>«Показать отмеченные»: в списке только отмеченные (поверх поиска и фильтров).</summary>
    [ObservableProperty]
    private bool _showOnlyMarked;

    partial void OnShowOnlyMarkedChanged(bool value) => Refresh(immediate: true);

    internal bool IsMarked(string name) => _checked.ContainsKey(name);

    /// <summary>Новая строка после обновления списка: галочка из набора, подписка на её изменения.</summary>
    private void Track(CatalogItemViewModel item)
    {
        if (_checked.ContainsKey(item.Name))
        {
            item.IsChecked = true;
            _checked[item.Name] = item; // свежая строка — актуальная версия для текущей Rhino
        }

        item.PropertyChanged += OnItemPropertyChanged;
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CatalogItemViewModel.IsChecked) || sender is not CatalogItemViewModel item || !Items.Contains(item))
            return;
        SetChecked(item, item.IsChecked);
        if (!_propagating && item.IsSelected)
        {
            // Галочка у подсвеченной строки — та же у всех подсвеченных (FR-110g, п. 7).
            _propagating = true;
            try
            {
                foreach (var other in Items.Where(i => i.IsSelected && !ReferenceEquals(i, item)))
                    other.IsChecked = item.IsChecked;
            }
            finally
            {
                _propagating = false;
            }
        }

        NotifyMarked();
    }

    private void SetChecked(CatalogItemViewModel item, bool on)
    {
        if (on)
            _checked[item.Name] = item;
        else
            _checked.Remove(item.Name);
    }

    /// <summary>Щелчок по плитке или строке: только подсветка, галочки не меняются.</summary>
    public void ClickItem(CatalogItemViewModel item, bool ctrl, bool shift)
    {
        _clicking = true;
        try
        {
            if (shift && _anchor is not null && Items.IndexOf(_anchor) is var a and >= 0 && Items.IndexOf(item) is var b and >= 0)
            {
                var from = Math.Min(a, b);
                var to = Math.Max(a, b);
                for (var i = 0; i < Items.Count; i++)
                {
                    if (i >= from && i <= to)
                        Items[i].IsSelected = true;
                    else if (!ctrl)
                        Items[i].IsSelected = false; // Shift без Ctrl — диапазон вместо прежней подсветки
                }

                SelectedItem = item;
            }
            else if (ctrl)
            {
                item.IsSelected = !item.IsSelected;
                SelectedItem = item.IsSelected ? item : Items.LastOrDefault(i => i.IsSelected);
                _anchor = item;
            }
            else
            {
                foreach (var i in Items.Where(i => i.IsSelected && !ReferenceEquals(i, item)))
                    i.IsSelected = false;
                SelectedItem = item;
                _anchor = item;
            }
        }
        finally
        {
            _clicking = false;
        }

        NotifyMarked();
    }

    /// <summary>Идёт обработка щелчка — смена SelectedItem не сбрасывает остальную подсветку.</summary>
    private bool _clicking;

    /// <summary>«Снять все» — все галочки, в том числе скрытые.</summary>
    [RelayCommand]
    private void ClearMarked()
    {
        _propagating = true;
        try
        {
            foreach (var i in Items.Where(i => i.IsChecked))
                i.IsChecked = false;
        }
        finally
        {
            _propagating = false;
        }

        _checked.Clear();
        if (ShowOnlyMarked)
            ShowOnlyMarked = false;
        NotifyMarked();
    }

    private void NotifyMarked()
    {
        OnPropertyChanged(nameof(Marked));
        OnPropertyChanged(nameof(HasMarked));
        OnPropertyChanged(nameof(MarkedText));
        OnPropertyChanged(nameof(MarkedReason));
        InstallMarkedCommand.NotifyCanExecuteChanged();
        DownloadMarkedCommand.NotifyCanExecuteChanged();
    }

    private bool CanActOnMarked() => _checked.Count > 0 && !Card.IsBulkRunning;

    /// <summary>
    /// «Установить отмеченные»: окно со списком (версия для выбранной Rhino; несовместимые — пропуск с причиной), затем
    /// по очереди в стандартный профиль. Установленные снимаются с отметки.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanActOnMarked))]
    private async Task InstallMarked()
    {
        var done = await Card.InstallManyAsync(Marked, _target.CurrentRelease);
        foreach (var name in done)
        {
            if (_checked.Remove(name, out var item))
            {
                _propagating = true;
                try
                {
                    item.IsChecked = false;
                }
                finally
                {
                    _propagating = false;
                }
            }
        }

        NotifyMarked();
        if (done.Count > 0 && ShowOnlyMarked)
            Refresh(immediate: true);
    }

    /// <summary>«Скачать отмеченные» — в папку загрузок (FR-36).</summary>
    [RelayCommand(CanExecute = nameof(CanActOnMarked))]
    private async Task DownloadMarked()
    {
        await Card.DownloadManyAsync(Marked, _target.CurrentRelease);
        NotifyMarked();
    }
}
