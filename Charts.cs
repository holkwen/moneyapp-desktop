using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace MoneyAppDesktop;

public sealed record Series(string Name, string Color, IReadOnlyList<decimal> Values);

/// <summary>Shared axes, hover handling and tooltip for charts with one slot per month.</summary>
public abstract class MonthChart : FrameworkElement
{
    /// <summary>Only the line, without axes, on the green card.</summary>
    public bool Plain { get; set; }
    /// <summary>What is expected after the last month; shown as a dotted end of the line.</summary>
    public decimal? Ahead { get; set; }
    protected double Left => Plain ? 6 : 58;
    protected double Right => Plain ? 6 : 16;
    protected double Top => Plain ? 8 : 12;
    protected double Bottom => Plain ? 4 : 26;
    private static readonly Typeface Face = new("Segoe UI");
    private static readonly Typeface Strong = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    protected IReadOnlyList<DateOnly> Months = [];
    protected IReadOnlyList<Series> Data = [];
    protected int Hover = -1;
    protected double Lo, Hi, Step;

    public event Action<DateOnly>? MonthClicked;

    public void Show(IReadOnlyList<DateOnly> months, params Series[] data)
    {
        (Months, Data, Hover) = (months, data, -1);
        double min = 0, max = 0;
        foreach (var v in data.SelectMany(s => s.Values)) { min = Math.Min(min, (double)v); max = Math.Max(max, (double)v); }
        if (Plain && data.Any(s => s.Values.Count > 0))
        {
            var all = data.SelectMany(s => s.Values).Concat(Ahead is { } a ? [a] : Array.Empty<decimal>()).Select(v => (double)v).ToList();
            (Lo, Hi) = (all.Min(), all.Max());
            if (Hi == Lo) (Lo, Hi) = (Lo - 1, Hi + 1);
            InvalidateVisual();
            return;
        }
        if (max == min) max = 100;
        double raw = (max - min) / 4, pow = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        Step = new[] { 1, 2, 2.5, 5, 10 }.First(m => m * pow >= raw * 0.999) * pow;
        (Lo, Hi) = (Math.Floor(min / Step) * Step, Math.Ceiling(max / Step) * Step);
        InvalidateVisual();
    }

    protected double PlotW => Math.Max(1, ActualWidth - Left - Right);
    protected double PlotH => Math.Max(1, ActualHeight - Top - Bottom);
    protected double Slot => PlotW / Math.Max(1, Months.Count);
    private int Last => Math.Max(1, Months.Count - (Ahead == null ? 1 : 0)); // the number of steps of a line from edge to edge
    protected double X(int i) => Plain ? Left + PlotW * i / Last : Left + Slot * (i + 0.5);
    protected double Y(double v) => Top + PlotH * (Hi - v) / (Hi - Lo);

    protected override void OnRender(DrawingContext dc)
    {
        // a transparent fill makes the whole area respond to the mouse
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (Months.Count == 0 || ActualWidth < 120 || ActualHeight < (Plain ? 24 : 80)) return;
        if (Plain)
        {
            DrawMarks(dc);
            if (Hover >= 0 && Hover < Months.Count) DrawTooltip(dc);
            return;
        }

        bool compact = Math.Max(Math.Abs(Lo), Math.Abs(Hi)) >= 10000;
        for (double v = Lo; v <= Hi + Step / 2; v += Step)
        {
            double y = Math.Round(Y(v)) + 0.5;
            dc.DrawLine(new Pen(Theme.Get(Math.Abs(v) < Step / 2 ? "Axis" : "Grid"), 1), new(Left, y), new(ActualWidth - Right, y));
            var t = Text(Money.Axis(v, compact), "Ink2");
            dc.DrawText(t, new(Left - 8 - t.Width, y - t.Height / 2));
        }
        double free = 0;
        for (int i = 0; i < Months.Count; i++)
        {
            var m = Months[i];
            string label = Months.Count > 14
                ? (m.Month == 1 ? m.Year.ToString(CultureInfo.InvariantCulture) : "")
                : m.ToString(i == 0 || m.Month == 1 ? "MMM yy" : "MMM", CultureInfo.InvariantCulture);
            if (label.Length == 0) continue;
            var t = Text(label, "Ink2");
            double x = X(i) - t.Width / 2;
            if (x < free || x + t.Width > ActualWidth) continue;
            dc.DrawText(t, new(x, ActualHeight - Bottom + 7));
            free = x + t.Width + 6;
        }
        DrawMarks(dc);
        if (Hover >= 0 && Hover < Months.Count) DrawTooltip(dc);
    }

    protected abstract void DrawMarks(DrawingContext dc);

    private void DrawTooltip(DrawingContext dc)
    {
        var title = Text(Months[Hover].ToString("MMMM yyyy", CultureInfo.InvariantCulture), "Ink2");
        var rows = Data.Select(s => (s, value: Text(Money.Full(s.Values[Hover]), "Ink", true), name: Text(s.Name, "Ink2"))).ToList();
        double valueW = rows.Max(r => r.value.Width);
        double w = Math.Max(title.Width, rows.Max(r => 18 + valueW + 8 + r.name.Width)) + 20, h = 16 + 18 * (rows.Count + 1);
        double x = X(Hover) + 14;
        if (x + w > ActualWidth) x = Math.Max(0, X(Hover) - 14 - w);
        dc.DrawRoundedRectangle(Theme.Get("Surface"), new Pen(Theme.Get("Axis"), 1), new Rect(x, Top, w, h), 6, 6);
        dc.DrawText(title, new(x + 10, Top + 7));
        double y = Top + 25;
        foreach (var (s, value, name) in rows)
        {
            dc.DrawLine(new Pen(Theme.Get(s.Color), 2), new(x + 10, y + 8), new(x + 22, y + 8));
            dc.DrawText(value, new(x + 28 + valueW - value.Width, y));
            dc.DrawText(name, new(x + 36 + valueW, y));
            y += 18;
        }
    }

    protected FormattedText Text(string s, string ink, bool strong = false) => new(s, CultureInfo.CurrentCulture,
        FlowDirection.LeftToRight, strong ? Strong : Face, 12, Theme.Get(ink), VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        double x = e.GetPosition(this).X;
        int i = Months.Count == 0 || x < Left || x > ActualWidth - Right ? -1 : Math.Min(Months.Count - 1, Plain ? (int)Math.Round((x - Left) / PlotW * Last) : (int)((x - Left) / Slot));
        if (i == Hover) return;
        Hover = i;
        Cursor = i >= 0 && MonthClicked != null ? Cursors.Hand : null;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e) { Hover = -1; InvalidateVisual(); }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (Hover >= 0) MonthClicked?.Invoke(Months[Hover]);
    }
}

public sealed class ColumnChart : MonthChart
{
    protected override void DrawMarks(DrawingContext dc)
    {
        double gap = Slot < 10 ? 1 : 2;
        double w = Math.Clamp((Slot * 0.62 - gap * (Data.Count - 1)) / Data.Count, 1, 14);
        double group = w * Data.Count + gap * (Data.Count - 1);
        for (int i = 0; i < Months.Count; i++)
        {
            if (Hover >= 0 && Hover != i) dc.PushOpacity(0.55);
            for (int k = 0; k < Data.Count; k++)
            {
                double v = (double)Data[k].Values[i];
                if (v == 0) continue;
                double x = X(i) - group / 2 + k * (w + gap), y0 = Y(0), y = Math.Min(Y(0) - Math.Abs(Y(v) - Y(0)), y0 - 1), r = Math.Min(w / 2, y0 - y);
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    c.BeginFigure(new(x, y0), true, true);
                    c.LineTo(new(x, y + r), false, false);
                    c.ArcTo(new(x + r, y), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false);
                    c.LineTo(new(x + w - r, y), false, false);
                    c.ArcTo(new(x + w, y + r), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false);
                    c.LineTo(new(x + w, y0), false, false);
                }
                if (v < 0) dc.PushTransform(new ScaleTransform(1, -1, 0, y0)); // negative bars hang below zero
                dc.DrawGeometry(Theme.Get(Data[k].Color), null, g);
                if (v < 0) dc.Pop();
            }
            if (Hover >= 0 && Hover != i) dc.Pop();
        }
    }
}

public sealed class LineChart : MonthChart
{
    protected override void DrawMarks(DrawingContext dc)
    {
        var s = Data[0];
        var points = s.Values.Select((v, i) => new Point(X(i), Y((double)v))).ToList();
        var brush = Theme.Get(s.Color);
        double bottom = Plain ? ActualHeight : Y(0);
        if (Ahead is { } ahead)
        {
            var (from, to, ink) = (points[^1], new Point(X(points.Count), Y((double)ahead)), Theme.Get("HeroInk"));
            dc.DrawLine(new Pen(ink, 2.5) { DashStyle = new DashStyle([0.5, 2], 0), DashCap = PenLineCap.Round }, from, to);
            dc.DrawEllipse(ink, null, to, 4.5, 4.5);
        }
        if (points.Count > 1)
        {
            var area = new StreamGeometry();
            using (var c = area.Open())
            {
                c.BeginFigure(new(points[0].X, bottom), true, true);
                c.PolyLineTo(points, false, false);
                c.LineTo(new(points[^1].X, bottom), false, false);
            }
            dc.PushOpacity(Plain ? 0.16 : 0.1); dc.DrawGeometry(brush, null, area); dc.Pop();
            var line = new StreamGeometry();
            using (var c = line.Open()) { c.BeginFigure(points[0], false, false); c.PolyLineTo(points.Skip(1).ToList(), true, true); }
            dc.DrawGeometry(null, new Pen(brush, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, line);
        }
        if (Ahead != null && Hover < 0) return; // the dot is at the expected end
        int dot = Hover >= 0 ? Math.Min(Hover, points.Count - 1) : points.Count - 1;
        if (Hover >= 0) dc.DrawLine(new Pen(Theme.Get("Axis"), 1), new(points[dot].X, Top), new(points[dot].X, Top + PlotH));
        dc.DrawEllipse(brush, new Pen(Theme.Get(Plain ? "Hero" : "Surface"), 2), points[dot], 5, 5);
    }
}
