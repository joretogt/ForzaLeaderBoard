using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ForzaLeaderBoard.App.Compare;

/// <summary>One line of a chart: y over distance (x non-decreasing).</summary>
public sealed record ChartSeries(double[] X, double[] Y, Brush Brush);

/// <summary>
/// A channel over lap distance. The plot is drawn once per size / zoom change; the cursor
/// lines and readout sit on their own layer, cheap to redraw every frame.
/// </summary>
public sealed class TelemetryChart : FrameworkElement
{
    private const double PadTop = 18, PadBottom = 4;

    private readonly DrawingVisual _plot = new(), _cursor = new();
    private readonly VisualCollection _visuals;
    private readonly Brush _grid, _muted, _text;
    private double _min, _max;              // axis range (data range plus some headroom)
    private readonly double _labelMin, _labelMax; // the data's own extremes, labelled at the right
    private readonly string _axisFormat;
    private double _viewStart, _viewEnd = 1;

    public TelemetryChart(string title, string unit, IReadOnlyList<ChartSeries> series,
        double? fixedMin = null, double? fixedMax = null, bool zeroLine = false, string axisFormat = "0.##")
    {
        Title = title;
        Unit = unit;
        Series = series;
        ZeroLine = zeroLine;
        _axisFormat = axisFormat;
        _visuals = new VisualCollection(this) { _plot, _cursor };
        _grid = (Brush)Application.Current.FindResource("Line");
        _muted = (Brush)Application.Current.FindResource("Muted");
        _text = (Brush)Application.Current.FindResource("Text");
        ClipToBounds = true;
        Cursor = Cursors.IBeam;
        MinHeight = 56;

        var ys = series.SelectMany(s => s.Y).Where(double.IsFinite).DefaultIfEmpty(0).ToList();
        _labelMin = fixedMin ?? ys.Min();
        _labelMax = fixedMax ?? ys.Max();
        _min = _labelMin;
        _max = _labelMax;
        if (zeroLine) { _min = Math.Min(_min, 0); _max = Math.Max(_max, 0); }
        if (_max - _min < 1e-6) { _max += 1; _min -= 1; }
        double pad = (_max - _min) * 0.06;
        if (fixedMin == null) _min -= pad;
        if (fixedMax == null) _max += pad;
    }

    public string Title { get; }
    public string Unit { get; }
    public IReadOnlyList<ChartSeries> Series { get; }
    public bool ZeroLine { get; }

    /// <summary>Click / drag on the chart: seek to this distance.</summary>
    public event Action<double>? SeekRequested;
    /// <summary>Wheel: zoom around this distance by a factor (&lt; 1 zooms in).</summary>
    public event Action<double, double>? ZoomRequested;
    /// <summary>Double click: show the whole lap.</summary>
    public event Action? ZoomResetRequested;

    public void SetView(double start, double end)
    {
        _viewStart = start;
        _viewEnd = Math.Max(end, start + 1e-6);
        DrawCursor();
        DrawPlot();
    }

    // ───────────── Cursor layer ─────────────

    /// <summary>Cursor lines and the readout; a null distance hides that line.</summary>
    public void SetCursor(IReadOnlyList<(double? Distance, Brush Brush)> lines, IReadOnlyList<(string Text, Brush Brush)> readout)
    {
        _lastLines = lines;
        _lastReadout = readout;
        DrawCursor();
    }

    private IReadOnlyList<(double? Distance, Brush Brush)> _lastLines = [];
    private IReadOnlyList<(string Text, Brush Brush)> _lastReadout = [];

    private void DrawCursor()
    {
        using var dc = _cursor.RenderOpen();
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        foreach (var (d, brush) in _lastLines)
        {
            if (d is not { } dist || dist < _viewStart || dist > _viewEnd) continue;
            double x = XOf(dist, w);
            dc.DrawLine(new Pen(brush, 1), new Point(x, 0), new Point(x, h));
        }

        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var title = Text(Unit.Length > 0 ? $"{Title.ToUpperInvariant()}  {Unit}" : Title.ToUpperInvariant(), _muted, 10.5, dip, FontWeights.SemiBold);
        double tx = 8;
        dc.DrawText(title, new Point(tx, 2));
        tx += title.Width + 14;
        foreach (var (s, brush) in _lastReadout)
        {
            var ft = Text(s, brush, 12, dip, FontWeights.SemiBold, mono: true);
            dc.DrawText(ft, new Point(tx, 1));
            tx += ft.Width + 12;
        }
    }

    // ───────────── Plot layer ─────────────

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        DrawCursor();
        DrawPlot();
    }

    private void DrawPlot()
    {
        using var dc = _plot.RenderOpen();
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // hit testing everywhere
        var gridPen = new Pen(_grid, 1);
        dc.DrawLine(gridPen, new Point(0, h - 0.5), new Point(w, h - 0.5));
        if (ZeroLine && _min < 0 && _max > 0)
            dc.DrawLine(new Pen(_muted, 1) { DashStyle = DashStyles.Dash }, new Point(0, YOf(0, h)), new Point(w, YOf(0, h)));

        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        // Min / max of the data at their height, on the right; faint guide lines across.
        var guide = new Pen(_grid, 1) { DashStyle = DashStyles.Dot };
        var maxText = Text(Fmt(_labelMax), _muted, 10, dip, FontWeights.Normal);
        var minText = Text(Fmt(_labelMin), _muted, 10, dip, FontWeights.Normal);
        double yMax = YOf(_labelMax, h), yMin = YOf(_labelMin, h);
        dc.DrawLine(guide, new Point(0, yMax), new Point(w, yMax));
        dc.DrawLine(guide, new Point(0, yMin), new Point(w, yMin));
        dc.DrawText(maxText, new Point(w - maxText.Width - 4, Math.Max(0, yMax - maxText.Height)));
        dc.DrawText(minText, new Point(w - minText.Width - 4, Math.Min(h - minText.Height, yMin + 1)));

        foreach (var s in Series)
            dc.DrawGeometry(null, new Pen(s.Brush, 1.4) { LineJoin = PenLineJoin.Round }, Line(s, w, h));
    }

    /// <summary>
    /// The visible part of a series. Many samples per pixel column are reduced to
    /// first/min/max/last of that column, so the line keeps its peaks.
    /// </summary>
    private StreamGeometry Line(ChartSeries s, double w, double h)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            int n = s.X.Length;
            int from = Math.Max(0, LowerBound(s.X, _viewStart) - 1);
            int to = Math.Min(n - 1, LowerBound(s.X, _viewEnd) + 1);
            bool started = false;
            int col = int.MinValue;
            double first = 0, min = 0, max = 0, last = 0;

            void Point(double x, double y)
            {
                var p = new Point(x, YOf(y, h));
                if (!started) { ctx.BeginFigure(p, false, false); started = true; }
                else ctx.LineTo(p, true, false);
            }
            void FlushColumn()
            {
                if (col == int.MinValue) return;
                Point(col, first);
                if (min != first && min != last) Point(col, min);
                if (max != first && max != last) Point(col, max);
                Point(col + 0.5, last);
            }

            for (int i = from; i <= to && n > 0; i++)
            {
                double y = s.Y[i];
                if (!double.IsFinite(y)) continue;
                int c = (int)Math.Floor(XOf(s.X[i], w));
                if (c != col)
                {
                    FlushColumn();
                    col = c;
                    first = min = max = last = y;
                }
                else
                {
                    min = Math.Min(min, y);
                    max = Math.Max(max, y);
                    last = y;
                }
            }
            FlushColumn();
        }
        g.Freeze();
        return g;
    }

    private static int LowerBound(double[] a, double v)
    {
        int lo = 0, hi = a.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (a[mid] < v) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    private double XOf(double d, double w) => (d - _viewStart) / (_viewEnd - _viewStart) * w;
    private double DistanceOf(double x) => _viewStart + x / Math.Max(1, ActualWidth) * (_viewEnd - _viewStart);
    private double YOf(double v, double h) => PadTop + (1 - (v - _min) / (_max - _min)) * (h - PadTop - PadBottom);

    private string Fmt(double v) => Math.Abs(v) >= 100
        ? v.ToString("0", CultureInfo.InvariantCulture)
        : v.ToString(_axisFormat, CultureInfo.InvariantCulture);

    private static FormattedText Text(string s, Brush brush, double size, double dip, FontWeight weight, bool mono = false) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(mono ? new FontFamily("Cascadia Mono, Consolas") : new FontFamily("Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal),
            size, brush, dip);

    // ───────────── Mouse ─────────────

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.ClickCount == 2)
        {
            ZoomResetRequested?.Invoke();
            return;
        }
        CaptureMouse();
        SeekRequested?.Invoke(DistanceOf(e.GetPosition(this).X));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured) SeekRequested?.Invoke(DistanceOf(e.GetPosition(this).X));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        ReleaseMouseCapture();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        ZoomRequested?.Invoke(DistanceOf(e.GetPosition(this).X), e.Delta > 0 ? 0.8 : 1.25);
        e.Handled = true;
    }

    protected override int VisualChildrenCount => _visuals.Count;
    protected override Visual GetVisualChild(int index) => _visuals[index];
}
