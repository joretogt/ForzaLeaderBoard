using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ForzaLeaderBoard.App.Infrastructure;
using ForzaLeaderBoard.App.ViewModels;
using ForzaLeaderBoard.Core.Catalog;
using ForzaLeaderBoard.Core.Data;
using ForzaLeaderBoard.Core.Telemetry;
using static ForzaLeaderBoard.App.Infrastructure.TextFormat;

namespace ForzaLeaderBoard.App.Compare;

/// <summary>
/// Two laps side by side: a track map with a moving marker per lap, and charts of the chosen
/// channels over distance. Playback runs on a lap clock; in "Race" mode each marker shows where
/// its lap was at that time, in "Same spot" mode lap B follows lap A's position.
/// </summary>
public partial class CompareWindow : Window
{
    private const string DeltaKey = "delta";
    private static readonly Brush BrushA = Frozen(Color.FromRgb(0x4F, 0xC3, 0xF7));
    private static readonly Brush BrushB = Frozen(Color.FromRgb(0xFF, 0x5A, 0x36));
    private static readonly double[] Speeds = [0.25, 0.5, 1, 2, 4];

    private readonly CompareRequest _request;
    private readonly HashSet<string> _channels;
    private readonly List<(string Key, TelemetryChart Chart)> _charts = [];

    private LapTelemetry? _a, _b;
    private LapComparison? _cmp;
    private double _t;           // playback clock: seconds into the laps
    private double _speed = 1;
    private bool _playing;
    private TimeSpan? _lastFrame;
    private bool _byDistance;
    private double _viewStart, _viewEnd;
    private bool _settingSlider;

    public CompareWindow(CompareRequest request)
    {
        _request = request;
        _channels = request.Channels.ToHashSet();
        InitializeComponent();
        SwatchA.Fill = BrushA;
        SwatchB.Fill = BrushB;

        var track = request.Catalog.GetTrack(request.TrackOrdinal);
        TitleText.Text = track.DisplayName;

        var laps = request.Store.GetLapsWithTelemetry(request.TrackOrdinal).Select(l => new LapOption(l, request.Catalog)).ToList();
        LapABox.ItemsSource = laps;
        LapBBox.ItemsSource = laps;
        LapABox.SelectedItem = laps.FirstOrDefault(l => l.Lap.Id == request.LapA);
        LapBBox.SelectedItem = laps.FirstOrDefault(l => l.Lap.Id == request.LapB);

        SpeedBox.ItemsSource = Speeds.Select(s => s.ToString("0.##×", CultureInfo.InvariantCulture)).ToList();
        SpeedBox.SelectedIndex = Array.IndexOf(Speeds, 1.0);

        BuildChannelToggles();
        LoadLaps();

        PreviewKeyDown += OnKey;
        Closed += (_, _) => Pause();
    }

    private sealed class LapOption(StoredLap lap, GameCatalog catalog)
    {
        public StoredLap Lap { get; } = lap;
        public string Car { get; } = catalog.GetCar(lap.CarOrdinal).DisplayName;
        public override string ToString() =>
            $"{LapTimeFormat.Format(Lap.LapTime)}   {Car}  ·  {PerformanceClass.Label(Lap.CarPerformanceIndex)}  ·  {Date(Lap.RecordedAt)}" +
            (Lap.IsInvalid ? "  ·  invalid" : "");
    }

    // ───────────── Loading ─────────────

    private bool _swapping;

    private void OnLapChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && !_swapping) LoadLaps();
    }

    private void OnSwap(object sender, RoutedEventArgs e)
    {
        _swapping = true;
        (LapABox.SelectedItem, LapBBox.SelectedItem) = (LapBBox.SelectedItem, LapABox.SelectedItem);
        _swapping = false;
        LoadLaps();
    }

    private void LoadLaps()
    {
        Pause();
        var optA = LapABox.SelectedItem as LapOption;
        var optB = LapBBox.SelectedItem as LapOption;
        _a = optA != null ? _request.Store.GetTelemetry(optA.Lap.Id) : null;
        _b = optB != null ? _request.Store.GetTelemetry(optB.Lap.Id) : null;

        if (_a == null || _b == null || optA == null || optB == null || _a.Count < 2 || _b.Count < 2)
        {
            _cmp = null;
            SubtitleText.Text = "Pick two laps with telemetry above.";
            Charts.Children.Clear();
            Map.SetLaps([]);
            return;
        }

        _cmp = new LapComparison(_a, _b);
        SubtitleText.Text = optA.Car == optB.Car
            ? $"{optA.Car}  ·  lap length {_cmp.Length:N0} m"
            : $"{optA.Car}  vs  {optB.Car}  ·  lap length {_cmp.Length:N0} m";
        double diff = optB.Lap.LapTime - optA.Lap.LapTime;
        LapDiffText.Text = $"Lap B {LapTimeFormat.Format(optB.Lap.LapTime)}: {SignedSeconds(diff)} to A";
        MapLegend.Text = _a.HasPositions && _b.HasPositions ? "" : "One of the laps has no position data, so its marker isn't shown.";

        Map.SetLaps([(_a, BrushA, "A"), (_b, BrushB, "B")]);
        TimeSlider.Maximum = Math.Max(_a.Duration, _b.Duration);
        _viewStart = 0;
        _viewEnd = _cmp.Length;
        _t = 0;
        BuildCharts();
        ApplyView(0, _cmp.Length);
        UpdateCursor();
    }

    // ───────────── Channels / charts ─────────────

    private static IEnumerable<(string Key, string Name)> ChannelChoices() =>
        new[] { (DeltaKey, "Time delta") }.Concat(TelemetryChannel.All.Select(c => (c.Key, c.Name)));

    private void BuildChannelToggles()
    {
        foreach (var (key, name) in ChannelChoices())
        {
            var box = new CheckBox { Content = name, IsChecked = _channels.Contains(key), Margin = new Thickness(0, 0, 14, 4), Tag = key };
            box.Checked += OnChannelToggled;
            box.Unchecked += OnChannelToggled;
            ChannelToggles.Children.Add(box);
        }
    }

    private void OnChannelToggled(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        var key = (string)box.Tag;
        if (box.IsChecked == true) _channels.Add(key); else _channels.Remove(key);
        _request.SaveChannels(ChannelChoices().Select(c => c.Key).Where(_channels.Contains).ToList());
        BuildCharts();
        UpdateCursor();
    }

    private void BuildCharts()
    {
        foreach (var (_, chart) in _charts)
        {
            chart.SeekRequested -= Seek;
            chart.ZoomRequested -= Zoom;
            chart.ZoomResetRequested -= ResetZoom;
        }
        _charts.Clear();
        Charts.Children.Clear();
        NoChartsText.Visibility = _channels.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_cmp is not { } cmp || _a is not { } a || _b is not { } b) return;

        double[] xA = a.Distance;
        double[] xB = Enumerable.Range(0, b.Count).Select(i => cmp.DistanceOf(true, i)).ToArray();

        foreach (var (key, _) in ChannelChoices().Where(c => _channels.Contains(c.Key)))
        {
            TelemetryChart chart;
            if (key == DeltaKey)
            {
                var delta = xA.Select(cmp.DeltaAt).ToArray();
                chart = new TelemetryChart("Time delta B − A", "s", [new ChartSeries(xA, delta, (Brush)FindResource("Text"))], zeroLine: true);
            }
            else
            {
                var ch = TelemetryChannel.All.First(c => c.Key == key);
                chart = new TelemetryChart(ch.Name, ch.Unit,
                [
                    new ChartSeries(xA, Enumerable.Range(0, a.Count).Select(i => ch.Read(a, i)).ToArray(), BrushA),
                    new ChartSeries(xB, Enumerable.Range(0, b.Count).Select(i => ch.Read(b, i)).ToArray(), BrushB),
                ], ch.Min, ch.Max, zeroLine: ch.Min == null || ch.Min < 0, axisFormat: ch.Format == "0" ? "0" : "0.##");
            }
            chart.SetView(_viewStart, _viewEnd);
            chart.SeekRequested += Seek;
            chart.ZoomRequested += Zoom;
            chart.ZoomResetRequested += ResetZoom;
            _charts.Add((key, chart));
            Charts.Children.Add(chart);
        }
    }

    // ───────────── Cursor ─────────────

    private double MaxTime => Math.Max(_a?.Duration ?? 0, _b?.Duration ?? 0);

    /// <summary>Moves markers, chart cursors and readouts to the playback clock <see cref="_t"/>.</summary>
    private void UpdateCursor()
    {
        if (_cmp is not { } cmp || _a is not { } a || _b is not { } b) return;

        double iA = a.IndexAtTime(Math.Min(_t, a.Duration));
        double dA = cmp.DistanceOf(false, iA);
        double iB = _byDistance ? cmp.IndexAtDistance(true, dA) : b.IndexAtTime(Math.Min(_t, b.Duration));
        double dB = cmp.DistanceOf(true, iB);

        Map.SetPositions([a.PositionAt(iA), b.PositionAt(iB)]);

        // While playing zoomed in, scroll the charts along with lap A.
        double span = _viewEnd - _viewStart;
        if (_playing && span < cmp.Length && (dA > _viewEnd || dA < _viewStart))
            ApplyView(dA - span * 0.1, dA + span * 0.9);

        IReadOnlyList<(double?, Brush)> lines = _byDistance
            ? [(dA, (Brush)FindResource("Text"))]
            : [(dA, BrushA), (dB, BrushB)];
        double delta = cmp.DeltaAt(dA);
        foreach (var (key, chart) in _charts)
        {
            if (key == DeltaKey)
            {
                chart.SetCursor(lines, [(SignedSeconds(delta), DeltaBrush(delta))]);
                continue;
            }
            var ch = TelemetryChannel.All.First(c => c.Key == key);
            chart.SetCursor(lines,
            [
                ("A " + a.Value(ch, iA).ToString(ch.Format, CultureInfo.InvariantCulture), BrushA),
                ("B " + b.Value(ch, iB).ToString(ch.Format, CultureInfo.InvariantCulture), BrushB),
            ]);
        }

        DeltaText.Text = SignedSeconds(delta);
        DeltaText.Foreground = DeltaBrush(delta);
        TimeText.Text = $"A {LapTimeFormat.Format(Math.Max(0.0005, a.TimeAt(iA)))}   B {LapTimeFormat.Format(Math.Max(0.0005, b.TimeAt(iB)))}   ·   {dA,6:N0} m";

        _settingSlider = true;
        TimeSlider.Value = _byDistance ? a.TimeAt(iA) : _t;
        _settingSlider = false;
    }

    private Brush DeltaBrush(double delta) =>
        Math.Abs(delta) < 0.0005 ? (Brush)FindResource("Text") : delta > 0 ? BrushA : BrushB; // positive: B behind, A gains

    private static string SignedSeconds(double s) =>
        (s >= 0 ? "+" : "−") + Math.Abs(s).ToString("0.000", CultureInfo.InvariantCulture) + " s";

    /// <summary>Chart click: put lap A at this distance.</summary>
    private void Seek(double distance)
    {
        if (_a == null || _cmp == null) return;
        _t = _a.TimeAt(_cmp.IndexAtDistance(false, Math.Clamp(distance, 0, _cmp.Length)));
        UpdateCursor();
    }

    private void OnSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_settingSlider) return;
        _t = e.NewValue;
        UpdateCursor();
    }

    // ───────────── Zoom ─────────────

    private void Zoom(double center, double factor)
    {
        if (_cmp == null) return;
        ApplyView(center - (center - _viewStart) * factor, center + (_viewEnd - center) * factor);
    }

    private void ResetZoom() => ApplyView(0, _cmp?.Length ?? 1);

    private void ApplyView(double start, double end)
    {
        if (_cmp == null) return;
        double length = _cmp.Length;
        double span = Math.Clamp(end - start, Math.Min(50, length), length);
        start = Math.Clamp(start, 0, length - span);
        _viewStart = start;
        _viewEnd = start + span;
        foreach (var (_, chart) in _charts) chart.SetView(_viewStart, _viewEnd);
        AxisText.Text = span >= length - 0.5 ? $"0 – {length:N0} m" : $"{_viewStart:N0} – {_viewEnd:N0} m of {length:N0} m";
    }

    // ───────────── Playback ─────────────

    private void OnPlayPause(object sender, RoutedEventArgs e)
    {
        if (_playing) Pause(); else Play();
    }

    private void Play()
    {
        if (_cmp == null || _playing) return;
        if (_t >= MaxTime - 0.01) _t = 0; // at the end: start over
        _playing = true;
        _lastFrame = null;
        CompositionTarget.Rendering += OnFrame;
        PlayButton.Content = "❚❚  Pause";
    }

    private void Pause()
    {
        if (!_playing) return;
        _playing = false;
        CompositionTarget.Rendering -= OnFrame;
        PlayButton.Content = "▶  Play";
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (_lastFrame is { } last && now > last)
        {
            _t += (now - last).TotalSeconds * _speed;
            // "Same spot" follows lap A, so it ends with A; "Race" runs until both have finished.
            double end = _byDistance ? _a?.Duration ?? 0 : MaxTime;
            if (_t >= end)
            {
                _t = end;
                Pause();
            }
            UpdateCursor();
        }
        _lastFrame = now;
    }

    private void OnSpeedChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SpeedBox.SelectedIndex >= 0) _speed = Speeds[SpeedBox.SelectedIndex];
    }

    private void OnSyncModeChanged(object sender, SelectionChangedEventArgs e)
    {
        _byDistance = SyncMode.SelectedIndex == 1;
        if (_a != null && _t > _a.Duration && _byDistance) _t = _a.Duration;
        UpdateCursor();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is ComboBox or ComboBoxItem) return;
        switch (e.Key)
        {
            case Key.Space:
                if (_playing) Pause(); else Play();
                break;
            case Key.Left or Key.Right:
                _t = Math.Clamp(_t + (e.Key == Key.Right ? 1 : -1) * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 5 : 0.5), 0, MaxTime);
                UpdateCursor();
                break;
            case Key.Home:
                _t = 0;
                UpdateCursor();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
