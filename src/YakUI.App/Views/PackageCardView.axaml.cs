using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Media;

namespace YakUI.App.Views;

public partial class PackageCardView : UserControl
{
    /// <summary>Колонка названий строк паспорта — не шире этой доли карточки (FR-110e).</summary>
    internal const double MaxLabelShare = 0.45;

    public PackageCardView()
    {
        InitializeComponent();

        // Блок кнопок закреплён внизу (DockPanel) — прокрутка заканчивается над ним.
        // Видимость строк (инспекция, домашняя страница) меняется после загрузки — пересчёт после раскладки, только при изменении.
        LayoutUpdated += (_, _) => FitLabels();
    }

    /// <summary>Ширина колонки названий — по самой длинной подписи, но не шире 45 % карточки; длинные переносятся.</summary>
    private void FitLabels()
    {
        var labels = this.GetLogicalDescendants().OfType<SelectableTextBlock>().Where(t => t.Classes.Contains("k")).ToList();
        var visible = labels.Where(t => t.IsEffectivelyVisible).ToList();
        if (visible.Count == 0 || Bounds.Width <= 0)
            return;
        var longest = visible.Max(t => new FormattedText(t.Text ?? "", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(t.FontFamily, t.FontStyle, t.FontWeight), t.FontSize, null).Width);
        var width = Math.Min(Math.Ceiling(longest) + 1, Math.Max(60, Bounds.Width * MaxLabelShare));
        foreach (var t in labels)
        {
            if (double.IsNaN(t.Width) || Math.Abs(t.Width - width) > 0.5)
                t.Width = width;
        }
    }
}
