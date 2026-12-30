using System.Globalization;
using System.Windows;
using System.Windows.Media;
using ForzaLeaderBoard.Core.Telemetry;

namespace ForzaLeaderBoard.App.Compare;

/// <summary>
/// Top-down map drawn from the laps' recorded positions (X right, Z forward; seen from above),
/// with a marker per lap. Markers move by transform only, so moving them every frame is cheap.
/// </summary>
public sealed class TrackMap : FrameworkElement
{
    private const double Pad = 18, MarkerRadius = 8;

    private readonly DrawingVisual _track = new();
    private readonly List<(DrawingVisual Visual, TranslateTransform Move)> _markers = [];
    private readonly VisualCollection _visuals;
    private IReadOnlyList<(LapTelemetry Lap, Brush Brush, string Label)> _laps = [];
    private double _minX, _maxZ, _scale = 1, _offX, _offY;
    private readonly List<(double X, double Z)?> _positions = [];

    public TrackMap()
    {
        _visuals = new VisualCollection(this) { _track };
        ClipToBounds = true;
    }

    public void SetLaps(IReadOnlyList<(LapTelemetry Lap, Brush Brush, string Label)> laps)
    {
        _laps = laps;
        foreach (var (v, _) in _markers) _visuals.Remove(v);
        _markers.Clear();
        _positions.Clear();
        foreach (var (_, brush, label) in laps)
        {
            var move = new TranslateTransform();
            var v = new DrawingVisual { Transform = move };
            using (var dc = v.RenderOpen()) DrawMarker(dc, brush, label);
            _visuals.Add(v);
            _markers.Add((v, move));
            _positions.Add(null);
        }
        Layout();
    }

    /// <summary>World position (X, Z) of each lap's marker, in the order of <see cref="SetLaps"/>.</summary>
    public void SetPositions(IReadOnlyList<(double X, double Z)?> positions)
    {
        for (int i = 0; i < _markers.Count && i < positions.Count; i++)
        {
            _positions[i] = positions[i];
            PlaceMarker(i);
        }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        Layout();
    }

    private void Layout()
    {
        double w = ActualWidth, h = ActualHeight;
        var drawn = _laps.Where(l => l.Lap.HasPositions).ToList();
        using (var dc = _track.RenderOpen())
        {
            if (w <= 0 || h <= 0) return;
            if (drawn.Count == 0)
            {
                var msg = new FormattedText("No position data in these laps", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 12, (Brush)Application.Current.FindResource("Muted"), VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawText(msg, new Point((w - msg.Width) / 2, (h - msg.Height) / 2));
                return;
            }

            double minX = double.MaxValue, maxX = double.MinValue, minZ = double.MaxValue, maxZ = double.MinValue;
            foreach (var (lap, _, _) in drawn)
                for (int i = 0; i < lap.Count; i++)
                {
                    minX = Math.Min(minX, lap.X[i]); maxX = Math.Max(maxX, lap.X[i]);
                    minZ = Math.Min(minZ, lap.Z[i]); maxZ = Math.Max(maxZ, lap.Z[i]);
                }
            double spanX = Math.Max(1, maxX - minX), spanZ = Math.Max(1, maxZ - minZ);
            _scale = Math.Min((w - 2 * Pad) / spanX, (h - 2 * Pad) / spanZ);
            _minX = minX;
            _maxZ = maxZ;
            _offX = (w - spanX * _scale) / 2;
            _offY = (h - spanZ * _scale) / 2;

            // Wide "tarmac" under the first lap, then each lap's own line on top.
            var tarmac = new Pen((Brush)Application.Current.FindResource("Line"), 9) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            dc.DrawGeometry(null, tarmac, Path(drawn[0].Lap));
            foreach (var (lap, brush, _) in drawn)
                dc.DrawGeometry(null, new Pen(brush, 1.4) { LineJoin = PenLineJoin.Round }, Path(lap));

            // Start / finish line across the track at the first lap's first sample.
            var first = drawn[0].Lap;
            if (first.Count > 1)
            {
                var p0 = ToScreen(first.X[0], first.Z[0]);
                int j = Math.Min(first.Count - 1, 5);
                var p1 = ToScreen(first.X[j], first.Z[j]);
                var dir = p1 - p0;
                if (dir.Length > 0)
                {
                    dir.Normalize();
                    var n = new Vector(-dir.Y, dir.X) * 9;
                    dc.DrawLine(new Pen(Brushes.White, 2.5), p0 - n, p0 + n);
                }
            }
        }
        for (int i = 0; i < _markers.Count; i++) PlaceMarker(i);
    }

    private StreamGeometry Path(LapTelemetry lap)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            if (lap.Count > 0)
            {
                ctx.BeginFigure(ToScreen(lap.X[0], lap.Z[0]), false, false);
                Point last = ToScreen(lap.X[0], lap.Z[0]);
                for (int i = 1; i < lap.Count; i++)
                {
                    var p = ToScreen(lap.X[i], lap.Z[i]);
                    if ((p - last).LengthSquared < 0.25) continue; // sub-pixel steps add nothing
                    ctx.LineTo(p, true, true);
                    last = p;
                }
            }
        }
        g.Freeze();
        return g;
    }

    private Point ToScreen(double x, double z) => new(_offX + (x - _minX) * _scale, _offY + (_maxZ - z) * _scale);

    private void PlaceMarker(int i)
    {
        var (visual, move) = _markers[i];
        if (_positions[i] is { } pos && _laps[i].Lap.HasPositions && ActualWidth > 0)
        {
            var p = ToScreen(pos.X, pos.Z);
            move.X = p.X;
            move.Y = p.Y;
            visual.Opacity = 1;
        }
        else
        {
            visual.Opacity = 0;
        }
    }

    private void DrawMarker(DrawingContext dc, Brush brush, string label)
    {
        dc.DrawEllipse(brush, new Pen(Brushes.White, 2), new Point(0, 0), MarkerRadius, MarkerRadius);
        var ft = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 10.5, Brushes.White,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(ft, new Point(-ft.Width / 2, -ft.Height / 2));
    }

    protected override int VisualChildrenCount => _visuals.Count;
    protected override Visual GetVisualChild(int index) => _visuals[index];
}
