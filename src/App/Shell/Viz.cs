using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TimeTracker.App.Shell;

/// <summary>Small chart and layout pieces for the app pages, built from Grids with star sizes so
/// they scale with the window without measuring. Themed brushes are resource references, so a
/// theme switch repaints them live. (ADR 0009: custom controls, no chart library.)</summary>
public static class Viz
{
    public sealed record Seg(double Value, Brush Fill, string Label);

    public static T Themed<T>(this T el, DependencyProperty p, string key) where T : FrameworkElement
    {
        el.SetResourceReference(p, key);
        return el;
    }

    public static TextBlock Text(string text, double size = 13, string brush = "Text", bool bold = false, bool mono = false)
    {
        var tb = new TextBlock { Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis };
        if (mono) System.Windows.Documents.Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
        return tb.Themed(TextBlock.ForegroundProperty, brush);
    }

    public static Border Swatch(Brush fill, double w = 10, double h = 10) =>
        new() { Width = w, Height = h, CornerRadius = new CornerRadius(3), Background = fill, VerticalAlignment = VerticalAlignment.Center };

    public static Border Card(UIElement child, Thickness? padding = null) =>
        new() { Child = child, Padding = padding ?? new Thickness(20, 18, 20, 18), Style = (Style)Application.Current.FindResource("Card") };

    /// <summary>KPI tile: label, big value, one line of context.</summary>
    public static Border StatTile(string label, string value, string sub, string subBrush = "TextDim")
    {
        var sp = new StackPanel();
        sp.Children.Add(Text(label, 12, "TextDim"));
        sp.Children.Add(Text(value, 26, bold: true, mono: true));
        sp.Children.Add(Text(sub, 12, subBrush));
        var b = Card(sp, new Thickness(16, 12, 16, 14));
        System.Windows.Automation.AutomationProperties.SetName(b, $"{label}: {value}, {sub}");
        return b;
    }

    /// <summary>Progress meter; fraction clamps to 0..1.</summary>
    public static Border Meter(double fraction, Brush fill, double height = 8)
    {
        fraction = Math.Clamp(fraction, 0, 1);
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(fraction, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - fraction, GridUnitType.Star) });
        g.Children.Add(new Border { Background = fill, CornerRadius = new CornerRadius(height / 2) });
        return new Border { Height = height, CornerRadius = new CornerRadius(height / 2), Child = g, ClipToBounds = true }
            .Themed(Border.BackgroundProperty, "Surface3");
    }

    /// <summary>Horizontal bar split into segments with 2 px gaps. <paramref name="share"/> (0..1)
    /// is how much of the width the whole bar takes, so rows can be compared.</summary>
    public static Grid SegmentedBar(IReadOnlyList<Seg> segs, double height = 6, double share = 1)
    {
        var g = new Grid { Height = height, VerticalAlignment = VerticalAlignment.Center };
        double total = segs.Sum(s => s.Value);
        for (int i = 0; i < segs.Count; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, segs[i].Value), GridUnitType.Star) });
            var r = new CornerRadius(i == 0 ? height / 2 : 0, i == segs.Count - 1 ? height / 2 : 0, i == segs.Count - 1 ? height / 2 : 0, i == 0 ? height / 2 : 0);
            var b = new Border { Background = segs[i].Fill, CornerRadius = r, Margin = new Thickness(0, 0, i == segs.Count - 1 ? 0 : 2, 0),
                ToolTip = segs[i].Label };
            Grid.SetColumn(b, i);
            g.Children.Add(b);
        }
        if (total > 0 && share < 1)
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(total * (1 - share) / Math.Max(share, 0.001), GridUnitType.Star) });
        System.Windows.Automation.AutomationProperties.SetName(g, string.Join(", ", segs.Select(s => s.Label)));
        return g;
    }

    /// <summary>Vertical bars with values in rows of a Grid: a filler row on top, then one row per
    /// segment (bottom = first). <paramref name="max"/> is the y-axis top.</summary>
    public static Grid Column(IReadOnlyList<Seg> segs, double max, double radius = 4)
    {
        var g = new Grid { Background = Brushes.Transparent };
        double total = segs.Sum(s => s.Value);
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Math.Max(0, max - total), GridUnitType.Star) });
        for (int i = segs.Count - 1; i >= 0; i--)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(segs[i].Value, GridUnitType.Star) });
            bool top = i == segs.Count - 1;
            var b = new Border { Background = segs[i].Fill, Margin = new Thickness(0, 0, 0, i == 0 ? 0 : 2),
                CornerRadius = top ? new CornerRadius(radius, radius, 0, 0) : new CornerRadius(0) };
            Grid.SetRow(b, g.RowDefinitions.Count - 1);
            g.Children.Add(b);
        }
        return g;
    }

    /// <summary>Stacked columns with a y axis, gridlines, an optional dashed target line, x labels
    /// and a tooltip per column listing its segments.</summary>
    public static Grid StackedColumns(IReadOnlyList<(string Label, IReadOnlyList<Seg> Segs, bool Highlight, string Tip)> cols,
        double? target, string unit, double height = 210, double gap = 0.6)
    {
        double peak = cols.Count == 0 ? 0 : cols.Max(c => c.Segs.Sum(s => s.Value));
        double step = NiceStep(Math.Max(peak, target ?? 0));
        double max = Math.Max(step, Math.Ceiling(Math.Max(peak, target ?? 0) / step) * step);

        var outer = new Grid();
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        outer.ColumnDefinitions.Add(new ColumnDefinition());
        outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(height) });
        outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Y axis labels and gridlines share the same star rows, one per step.
        int steps = (int)Math.Round(max / step);
        var axis = new Grid { Margin = new Thickness(0, 0, 8, 0) };
        var grid = new Grid();
        for (int i = 0; i < steps; i++)
        {
            axis.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition());
            var lbl = Text(i == 0 ? $"{max:0.#} {unit}" : $"{max - i * step:0.#}", 11, "TextDim");
            lbl.VerticalAlignment = VerticalAlignment.Top; lbl.HorizontalAlignment = HorizontalAlignment.Right; lbl.Margin = new Thickness(0, -7, 0, 0);
            Grid.SetRow(lbl, i); axis.Children.Add(lbl);
            var line = new Border { BorderThickness = new Thickness(0, 1, 0, 0) }.Themed(Border.BorderBrushProperty, "Border");
            Grid.SetRow(line, i); grid.Children.Add(line);
        }
        var zero = Text("0", 11, "TextDim"); zero.VerticalAlignment = VerticalAlignment.Bottom; zero.HorizontalAlignment = HorizontalAlignment.Right;
        zero.Margin = new Thickness(0, 0, 0, -7);
        Grid.SetRow(zero, steps - 1); axis.Children.Add(zero);
        outer.Children.Add(axis);

        var plot = new Grid();
        Grid.SetColumn(plot, 1);
        plot.Children.Add(grid);
        plot.Children.Add(new Border { BorderThickness = new Thickness(0, 0, 0, 1), VerticalAlignment = VerticalAlignment.Bottom }
            .Themed(Border.BorderBrushProperty, "BorderStrong"));

        var bars = new Grid { Margin = new Thickness(12, 0, 12, 0) };
        var xl = new Grid { Margin = new Thickness(12, 6, 12, 0) };
        for (int i = 0; i < cols.Count; i++)
        {
            if (i > 0) { bars.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap, GridUnitType.Star) });
                         xl.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap, GridUnitType.Star) }); }
            bars.ColumnDefinitions.Add(new ColumnDefinition());
            xl.ColumnDefinitions.Add(new ColumnDefinition());
            var c = cols[i];
            var col = Column(c.Segs, max);
            col.ToolTip = c.Tip;
            ToolTipService.SetInitialShowDelay(col, 100);
            System.Windows.Automation.AutomationProperties.SetName(col, c.Tip.Replace('\n', ','));
            Grid.SetColumn(col, bars.ColumnDefinitions.Count - 1);
            bars.Children.Add(col);
            var x = Text(c.Label, 12, c.Highlight ? "Accent" : "TextDim");
            x.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(x, xl.ColumnDefinitions.Count - 1);
            xl.Children.Add(x);
        }
        plot.Children.Add(bars);

        if (target is { } t && t > 0 && t <= max)
        {
            var tg = new Grid { IsHitTestVisible = false };
            tg.RowDefinitions.Add(new RowDefinition { Height = new GridLength(max - t, GridUnitType.Star) });
            tg.RowDefinitions.Add(new RowDefinition { Height = new GridLength(t, GridUnitType.Star) });
            var dash = new Line { X1 = 0, X2 = 1, Stretch = Stretch.Fill, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 3 },
                VerticalAlignment = VerticalAlignment.Bottom }.Themed(Shape.StrokeProperty, "TextDim");
            tg.Children.Add(dash);
            var tl = Text($"{t:0.##} {unit} target", 11, "TextDim");
            tl.HorizontalAlignment = HorizontalAlignment.Right; tl.VerticalAlignment = VerticalAlignment.Bottom; tl.Margin = new Thickness(0, 0, 0, 3);
            tg.Children.Add(tl);
            plot.Children.Add(tg);
        }
        outer.Children.Add(plot);
        Grid.SetRow(xl, 1); Grid.SetColumn(xl, 1);
        outer.Children.Add(xl);
        return outer;
    }

    /// <summary>Tiny per-day bars (no axis), for a row's daily shape.</summary>
    public static Grid Sparkline(IReadOnlyList<double> values, Brush fill, double max, double height = 22)
    {
        var g = new Grid { Height = height };
        for (int i = 0; i < values.Count; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition());
            UIElement el = values[i] > 0
                ? Column(new[] { new Seg(values[i], fill, "") }, Math.Max(max, values[i]), 2)
                : new Border { Height = 2, VerticalAlignment = VerticalAlignment.Bottom }.Themed(Border.BackgroundProperty, "BorderStrong");
            if (el is FrameworkElement fe) fe.Margin = new Thickness(i == 0 ? 0 : 1, 0, 1, 0);
            Grid.SetColumn(el, i);
            g.Children.Add(el);
        }
        return g;
    }

    /// <summary>A row of neutral segmented options (one RadioButton group).</summary>
    public static Border Segmented(string[] labels, int index, Action<int> changed, string name)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        string group = name + Guid.NewGuid().ToString("N");
        for (int i = 0; i < labels.Length; i++)
        {
            int k = i;
            var rb = new RadioButton { Content = labels[i], GroupName = group, IsChecked = i == index,
                Style = (Style)Application.Current.FindResource("SegItem") };
            rb.Checked += (_, _) => changed(k);
            sp.Children.Add(rb);
        }
        var b = new Border { Child = sp, Style = (Style)Application.Current.FindResource("SegTrack") };
        System.Windows.Automation.AutomationProperties.SetName(b, name);
        return b;
    }

    /// <summary>1/2/2.5/5 × 10ⁿ step giving about 4 gridlines.</summary>
    internal static double NiceStep(double max)
    {
        if (max <= 0) return 1;
        double raw = max / 4, mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        foreach (var m in new[] { 1, 2, 2.5, 5, 10 }) if (raw <= m * mag) return m * mag;
        return 10 * mag;
    }
}
