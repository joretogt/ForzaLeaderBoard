using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Windows.Threading;
using ForzaLeaderBoard.App.Infrastructure;
using ForzaLeaderBoard.Core.Catalog;
using ForzaLeaderBoard.Core.Data;
using ForzaLeaderBoard.Core.Import;
using ForzaLeaderBoard.Core.Telemetry;

namespace ForzaLeaderBoard.App.ViewModels;

public interface IDialogService
{
    (string Venue, string Layout)? EditTrackName(TrackInfo track);
    (int? Year, string Make, string Model)? EditCarName(CarInfo car);
    bool Confirm(string message);
    string? PickSaveFile(string defaultName, string filter);
    string? PickFolder(string title, string initialFolder);
    void ShowInfo(string message);
    bool EditSettings(AppSettings settings);
    void ShowError(string message);
    void OpenFolder(string path);
}

public enum BrowseMode { Tracks, Cars }

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly LeaderboardStore _store;
    private readonly GameCatalog _catalog;
    private readonly IDialogService _dialogs;
    private readonly Dispatcher _dispatcher;
    private readonly LapDetector _detector = new();
    private readonly DispatcherTimer _uiTimer;
    private AppSettings _settings;
    private TelemetryListener? _listener;

    // Written on the receive thread, read by the UI timer.
    private volatile LiveState? _live;
    private long _lastPacketTick;
    private volatile string? _formatWarning;

    private IReadOnlyList<TrackSummary> _trackSummaries = [];
    private IReadOnlyList<CarSummary> _carSummaries = [];

    public MainViewModel(LeaderboardStore store, GameCatalog catalog, AppSettings settings, IDialogService dialogs)
    {
        _store = store;
        _catalog = catalog;
        _settings = settings;
        _dialogs = dialogs;
        _dispatcher = Dispatcher.CurrentDispatcher;

        ClassFilters = [new ClassFilterOption("All classes", null),
            .. PerformanceClass.All.Select(c => new ClassFilterOption($"{c} class", c))];
        _classFilter = ClassFilters[0];

        _detector.LapCompleted += OnLapCompleted;
        _detector.SessionStarted += OnSessionStarted;

        RenameTrackCommand = new RelayCommand(RenameTrack, () => SelectedLayout != null);
        RenameCarCommand = new RelayCommand(RenameCar, () => SelectedCar != null);
        DeleteLapCommand = new RelayCommand(p => DeleteLap(p as LapHistoryItem), p => p is LapHistoryItem);
        ExportCommand = new RelayCommand(Export);
        ImportCommand = new RelayCommand(Import, () => !IsImporting);
        SettingsCommand = new RelayCommand(EditSettings);
        OpenDataFolderCommand = new RelayCommand(() => _dialogs.OpenFolder(AppSettings.DataFolder));
        GoToLiveCommand = new RelayCommand(GoToLive, () => _live != null);
        ShowEntryInOtherViewCommand = new RelayCommand(p => ShowEntryInOtherView(p as LeaderboardEntry), p => p is LeaderboardEntry);

        _uiTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => UpdateLive(), _dispatcher);

        ReloadSummaries();
        _uiTimer.Start();
        StartListener();
    }

    // ───────────────────────── Browsing ─────────────────────────

    public ObservableCollection<VenueNode> Venues { get; } = [];
    public ObservableCollection<CarItem> CarList { get; } = [];
    public ObservableCollection<LeaderboardEntry> Entries { get; } = [];
    public ObservableCollection<LapHistoryItem> LapHistory { get; } = [];
    public ObservableCollection<LapHistoryItem> SessionLaps { get; } = [];
    public IReadOnlyList<ClassFilterOption> ClassFilters { get; }

    private BrowseMode _mode = BrowseMode.Tracks;
    public int ModeIndex
    {
        get => (int)_mode;
        set
        {
            if (!Set(ref _mode, (BrowseMode)value)) return;
            OnPropertyChanged(nameof(IsTrackMode));
            OnPropertyChanged(nameof(IsCarMode));
            RefreshLeaderboard();
        }
    }
    public bool IsTrackMode => _mode == BrowseMode.Tracks;
    public bool IsCarMode => _mode == BrowseMode.Cars;

    private string _trackSearch = "";
    public string TrackSearch { get => _trackSearch; set { if (Set(ref _trackSearch, value)) RebuildVenues(); } }

    private string _carSearch = "";
    public string CarSearch { get => _carSearch; set { if (Set(ref _carSearch, value)) RebuildCars(); } }

    private bool _onlyDrivenTracks;
    public bool OnlyDrivenTracks { get => _onlyDrivenTracks; set { if (Set(ref _onlyDrivenTracks, value)) RebuildVenues(); } }

    private bool _showAllCars;
    public bool ShowAllCars { get => _showAllCars; set { if (Set(ref _showAllCars, value)) RebuildCars(); } }

    private bool _followLive = true;
    public bool FollowLive { get => _followLive; set => Set(ref _followLive, value); }

    private ClassFilterOption _classFilter;
    public ClassFilterOption ClassFilter { get => _classFilter; set { if (Set(ref _classFilter, value)) RefreshLeaderboard(); } }

    private LayoutNode? _selectedLayout;
    public LayoutNode? SelectedLayout
    {
        get => _selectedLayout;
        set
        {
            if (!Set(ref _selectedLayout, value)) return;
            if (value != null) value.IsSelected = true;
            if (IsTrackMode) RefreshLeaderboard();
        }
    }

    private CarItem? _selectedCar;
    public CarItem? SelectedCar
    {
        get => _selectedCar;
        set { if (Set(ref _selectedCar, value) && IsCarMode) RefreshLeaderboard(); }
    }

    private LeaderboardEntry? _selectedEntry;
    public LeaderboardEntry? SelectedEntry
    {
        get => _selectedEntry;
        set { if (Set(ref _selectedEntry, value)) RefreshHistory(); }
    }

    private string _boardTitle = "";
    public string BoardTitle { get => _boardTitle; private set => Set(ref _boardTitle, value); }

    private string _boardSubtitle = "";
    public string BoardSubtitle { get => _boardSubtitle; private set => Set(ref _boardSubtitle, value); }

    private string _historyTitle = "";
    public string HistoryTitle { get => _historyTitle; private set => Set(ref _historyTitle, value); }

    public bool IsBoardEmpty => Entries.Count == 0;

    public int TotalTracks => _catalog.Tracks.Count;
    public int DrivenLayouts => _trackSummaries.Count;
    public int DrivenCars => _carSummaries.Count;
    public int TotalLaps => _trackSummaries.Sum(t => t.LapCount);

    private void ReloadSummaries()
    {
        _trackSummaries = _store.GetTrackSummaries();
        _carSummaries = _store.GetCarSummaries();
        OnPropertyChanged(nameof(DrivenLayouts));
        OnPropertyChanged(nameof(DrivenCars));
        OnPropertyChanged(nameof(TotalLaps));
        RebuildVenues();
        RebuildCars();
    }

    private void RebuildVenues()
    {
        int? selected = _selectedLayout?.Ordinal;
        var expanded = Venues.Where(v => v.IsExpanded).Select(v => v.Name).ToHashSet();
        var summaries = _trackSummaries.ToDictionary(s => s.TrackOrdinal);

        // Every known track, plus any unknown ordinal that has laps recorded.
        var ordinals = _catalog.Tracks.Select(t => t.Ordinal).Union(summaries.Keys);
        var layouts = ordinals
            .Select(o => new LayoutNode(_catalog.GetTrack(o), summaries.GetValueOrDefault(o)))
            .Where(l => !OnlyDrivenTracks || l.HasTimes)
            .Where(l => Matches(TrackSearch, l.Track.Venue, l.Track.Layout, l.Track.Country));

        var venues = layouts
            .GroupBy(l => l.Track.Venue)
            .Select(g => new VenueNode(g.Key, g.First().Track.Country,
                g.OrderBy(l => l.Track.Ordinal)))
            .OrderBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        Venues.Clear();
        LayoutNode? reselect = null;
        foreach (var v in venues)
        {
            v.IsExpanded = expanded.Contains(v.Name) || !string.IsNullOrWhiteSpace(TrackSearch);
            var match = v.Layouts.FirstOrDefault(l => l.Ordinal == selected);
            if (match != null) { reselect = match; v.IsExpanded = true; }
            Venues.Add(v);
        }

        _selectedLayout = reselect;
        if (reselect != null) reselect.IsSelected = true;
        OnPropertyChanged(nameof(SelectedLayout));
    }

    private void RebuildCars()
    {
        int? selected = _selectedCar?.Ordinal;
        var summaries = _carSummaries.ToDictionary(s => s.CarOrdinal);
        IEnumerable<int> ordinals = ShowAllCars || !string.IsNullOrWhiteSpace(CarSearch)
            ? _catalog.Cars.Select(c => c.Ordinal).Union(summaries.Keys)
            : summaries.Keys;

        var cars = ordinals
            .Select(o => new CarItem(_catalog.GetCar(o), summaries.GetValueOrDefault(o)))
            .Where(c => Matches(CarSearch, c.Name, c.Ordinal.ToString(CultureInfo.InvariantCulture)))
            .OrderByDescending(c => c.HasTimes)
            .ThenByDescending(c => c.LastDriven)
            .ThenBy(c => c.Make, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        CarList.Clear();
        foreach (var c in cars) CarList.Add(c);
        _selectedCar = cars.FirstOrDefault(c => c.Ordinal == selected);
        OnPropertyChanged(nameof(SelectedCar));
    }

    private static bool Matches(string query, params string[] fields)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(term => fields.Any(f => f.Contains(term, StringComparison.CurrentCultureIgnoreCase)));
    }

    private void RefreshLeaderboard()
    {
        int? keepTrack = _selectedEntry?.TrackOrdinal, keepCar = _selectedEntry?.CarOrdinal;
        var (piMin, piMax) = ClassFilter.Class is { } cls ? PerformanceClass.Range(cls) : (int.MinValue, int.MaxValue);
        Entries.Clear();

        if (IsTrackMode && SelectedLayout is { } layout)
        {
            var t = layout.Track;
            BoardTitle = t.Venue;
            BoardSubtitle = string.Join("  ·  ", new[] { t.Layout, layout.Length, t.Country }.Where(s => s.Length > 0));
            var best = _store.GetBestByTrack(t.Ordinal, piMin, piMax);
            double leader = best.Count > 0 ? best[0].Lap.LapTime : 0;
            int rank = 1;
            foreach (var b in best)
            {
                var car = _catalog.GetCar(b.Lap.CarOrdinal);
                Entries.Add(new LeaderboardEntry
                {
                    Rank = rank++,
                    TrackOrdinal = t.Ordinal,
                    CarOrdinal = car.Ordinal,
                    Name = car.DisplayName,
                    SubName = car.IsKnown ? "" : "unknown ordinal – right-click to name it",
                    LapTime = b.Lap.LapTime,
                    Gap = LapTimeFormat.FormatGap(b.Lap.LapTime - leader),
                    AvgSpeed = AvgSpeed(t, b.Lap.LapTime),
                    Pi = b.Lap.CarPerformanceIndex,
                    LapCount = b.LapCount,
                    RecordedAt = b.Lap.RecordedAt,
                });
            }
        }
        else if (IsCarMode && SelectedCar is { } carItem)
        {
            var c = carItem.Car;
            BoardTitle = c.DisplayName;
            BoardSubtitle = $"Personal bests on every layout driven  ·  ordinal {c.Ordinal}";
            int rank = 1;
            foreach (var b in _store.GetBestByCar(c.Ordinal, piMin, piMax)
                         .OrderBy(b => _catalog.GetTrack(b.Lap.TrackOrdinal).DisplayName, StringComparer.CurrentCultureIgnoreCase))
            {
                var t = _catalog.GetTrack(b.Lap.TrackOrdinal);
                Entries.Add(new LeaderboardEntry
                {
                    Rank = rank++,
                    TrackOrdinal = t.Ordinal,
                    CarOrdinal = c.Ordinal,
                    Name = t.Venue,
                    SubName = t.Layout,
                    LapTime = b.Lap.LapTime,
                    AvgSpeed = AvgSpeed(t, b.Lap.LapTime),
                    Pi = b.Lap.CarPerformanceIndex,
                    LapCount = b.LapCount,
                    RecordedAt = b.Lap.RecordedAt,
                });
            }
        }
        else
        {
            BoardTitle = IsTrackMode ? "Select a track" : "Select a car";
            BoardSubtitle = IsTrackMode
                ? "Pick a venue and layout on the left to see the best time of every car you've driven there."
                : "Pick a car on the left to see its best time on every layout.";
        }

        OnPropertyChanged(nameof(IsBoardEmpty));
        SelectedEntry = Entries.FirstOrDefault(e => e.TrackOrdinal == keepTrack && e.CarOrdinal == keepCar)
                        ?? Entries.FirstOrDefault();
        RefreshHistory();
    }

    private static string AvgSpeed(TrackInfo t, double lapTime) =>
        t.LengthKm is { } km && lapTime > 0 ? $"{km / (lapTime / 3600):0.0} km/h" : "";

    private void RefreshHistory()
    {
        LapHistory.Clear();
        if (_selectedEntry is not { } e)
        {
            HistoryTitle = "";
            return;
        }
        var laps = _store.GetLaps(e.TrackOrdinal, e.CarOrdinal);
        double best = laps.Count > 0 ? laps.Min(l => l.LapTime) : 0;
        foreach (var l in laps) LapHistory.Add(new LapHistoryItem(l, best));
        HistoryTitle = $"All laps · {_catalog.GetCar(e.CarOrdinal).DisplayName} @ {_catalog.GetTrack(e.TrackOrdinal).DisplayName}";
    }

    private void ShowEntryInOtherView(LeaderboardEntry? e)
    {
        if (e == null) return;
        if (IsTrackMode)
        {
            ShowAllCars = ShowAllCars || CarList.All(c => c.Ordinal != e.CarOrdinal);
            SelectedCar = CarList.FirstOrDefault(c => c.Ordinal == e.CarOrdinal);
            ModeIndex = (int)BrowseMode.Cars;
        }
        else
        {
            SelectTrack(e.TrackOrdinal);
            ModeIndex = (int)BrowseMode.Tracks;
        }
    }

    private void SelectTrack(int ordinal)
    {
        if (!string.IsNullOrEmpty(TrackSearch)) TrackSearch = "";
        foreach (var v in Venues)
        {
            var l = v.Layouts.FirstOrDefault(x => x.Ordinal == ordinal);
            if (l == null) continue;
            v.IsExpanded = true;
            SelectedLayout = l;
            return;
        }
    }

    // ───────────────────────── Editing ─────────────────────────

    private void RenameTrack()
    {
        if (SelectedLayout is not { } l) return;
        if (_dialogs.EditTrackName(l.Track) is not { } r) return;
        _store.SetTrackName(l.Ordinal, r.Venue, r.Layout);
        _catalog.ApplyTrackOverride(l.Ordinal, r.Venue, r.Layout);
        ReloadSummaries();
        RefreshLeaderboard();
    }

    private void RenameCar()
    {
        if (SelectedCar is not { } c) return;
        RenameCarOrdinal(c.Ordinal);
    }

    public void RenameCarOrdinal(int ordinal)
    {
        if (_dialogs.EditCarName(_catalog.GetCar(ordinal)) is not { } r) return;
        _store.SetCarName(ordinal, r.Year, r.Make, r.Model);
        _catalog.ApplyCarOverride(ordinal, r.Year, r.Make, r.Model);
        ReloadSummaries();
        RefreshLeaderboard();
    }

    private void DeleteLap(LapHistoryItem? item)
    {
        if (item == null) return;
        if (!_dialogs.Confirm($"Delete the {item.LapTimeText} lap from {item.DateText}?\n\nUse this for laps the game invalidated (track limits, collisions) – telemetry can't tell those apart.")) return;
        _store.DeleteLap(item.Id);
        ReloadSummaries();
        RefreshLeaderboard();
    }

    private void Export()
    {
        var path = _dialogs.PickSaveFile($"forza-laps-{DateTime.Now:yyyyMMdd}.csv", "CSV file|*.csv");
        if (path == null) return;
        var sb = new StringBuilder("recorded_at,venue,layout,track_ordinal,car,car_ordinal,class,pi,lap_number,lap_time_s,lap_time\n");
        foreach (var l in _store.GetAllLaps())
        {
            var t = _catalog.GetTrack(l.TrackOrdinal);
            var c = _catalog.GetCar(l.CarOrdinal);
            sb.AppendLine(string.Join(",",
                l.RecordedAt.ToString("O", CultureInfo.InvariantCulture), Csv(t.Venue), Csv(t.Layout), l.TrackOrdinal,
                Csv(c.DisplayName), l.CarOrdinal, PerformanceClass.FromPi(l.CarPerformanceIndex), l.CarPerformanceIndex,
                l.LapNumber, l.LapTime.ToString("0.000", CultureInfo.InvariantCulture), LapTimeFormat.Format(l.LapTime)));
        }
        try { File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true)); }
        catch (Exception ex) { _dialogs.ShowError($"Could not write {path}:\n{ex.Message}"); }
    }

    private bool _isImporting;
    public bool IsImporting { get => _isImporting; private set => Set(ref _isImporting, value); }

    private async void Import()
    {
        var folder = _dialogs.PickFolder("Import telemetry lap logs (.json)", _settings.ImportFolder);
        if (folder == null) return;
        _settings.ImportFolder = folder;
        _settings.Save();

        IsImporting = true;
        try
        {
            var (files, added, existing) = await Task.Run(() =>
            {
                var results = LapLogImporter.ImportFolder(folder);
                var (a, e) = _store.SaveLaps(results.SelectMany(r => r.Laps));
                return (results, a, e);
            });

            ReloadSummaries();
            RefreshLeaderboard();

            var failed = files.Where(f => f.Error != null).ToList();
            var tracks = files.SelectMany(f => f.Laps).Select(l => _catalog.GetTrack(l.TrackOrdinal).DisplayName).Distinct().ToList();
            var sb = new StringBuilder();
            sb.AppendLine($"Read {files.Count} file{(files.Count == 1 ? "" : "s")} from {folder}.");
            sb.AppendLine();
            sb.AppendLine($"{added} new lap{(added == 1 ? "" : "s")} imported" +
                          (existing > 0 ? $", {existing} already in the leaderboard (updated)." : "."));
            if (tracks.Count > 0) sb.AppendLine($"Tracks: {string.Join(", ", tracks.Take(8))}{(tracks.Count > 8 ? ", …" : "")}");
            if (failed.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"{failed.Count} file{(failed.Count == 1 ? "" : "s")} skipped:");
                foreach (var f in failed.Take(10)) sb.AppendLine($"  {Path.GetFileName(f.FilePath)}: {f.Error}");
            }
            _dialogs.ShowInfo(sb.ToString());

            // Show the result: jump to the first imported track if nothing is selected yet.
            if (SelectedLayout == null && files.SelectMany(f => f.Laps).FirstOrDefault() is { } first)
            {
                ModeIndex = (int)BrowseMode.Tracks;
                SelectTrack(first.TrackOrdinal);
            }
        }
        catch (Exception ex)
        {
            _dialogs.ShowError($"Import failed:\n{ex.Message}");
        }
        finally
        {
            IsImporting = false;
        }
    }

    private static string Csv(string s) => s.Contains(',') || s.Contains('"') ? $"\"{s.Replace("\"", "\"\"")}\"" : s;

    private void EditSettings()
    {
        var copy = new AppSettings
        {
            ListenPort = _settings.ListenPort,
            ForwardEnabled = _settings.ForwardEnabled,
            ForwardHost = _settings.ForwardHost,
            ForwardPort = _settings.ForwardPort,
            ImportFolder = _settings.ImportFolder,
        };
        if (!_dialogs.EditSettings(copy)) return;
        _settings = copy;
        _settings.Save();
        StartListener();
    }

    // ───────────────────────── Telemetry ─────────────────────────

    private void StartListener()
    {
        _listener?.Dispose();
        _listener = null;
        _formatWarning = null;

        IPEndPoint? forward = null;
        if (_settings.ForwardEnabled)
        {
            if (IPAddress.TryParse(_settings.ForwardHost, out var ip) && _settings.ForwardPort != _settings.ListenPort)
                forward = new IPEndPoint(ip, _settings.ForwardPort);
            else
                _dialogs.ShowError("Forwarding disabled: the forward address is invalid or uses the listen port.");
        }

        var listener = new TelemetryListener(_settings.ListenPort, forward);
        listener.PacketReceived += OnPacket;
        listener.UnsupportedPacket += (fmt, len) => _formatWarning = fmt == PacketFormat.Sled
            ? "Game is sending 'Sled' packets (no lap times). Set Data Out packet format to 'Car Dash'."
            : $"Unrecognised packet size ({len} bytes).";
        try
        {
            listener.Start();
            _listener = listener;
            ListenerError = null;
        }
        catch (Exception ex)
        {
            listener.Dispose();
            ListenerError = $"Can't listen on UDP port {_settings.ListenPort}: {ex.Message}";
        }
        OnPropertyChanged(nameof(ListenPort));
    }

    public int ListenPort => _settings.ListenPort;

    private string? _listenerError;
    public string? ListenerError { get => _listenerError; private set => Set(ref _listenerError, value); }

    // Receive thread.
    private void OnPacket(ForzaPacket p)
    {
        Interlocked.Exchange(ref _lastPacketTick, Environment.TickCount64);
        if (p.TrackOrdinal == null)
            _formatWarning = "Packets carry no track ID (FM7 format?) – laps are saved under 'Unknown track'.";
        _live = _detector.Process(p);
    }

    // Receive thread.
    private void OnSessionStarted(string sessionId, int track, int car)
    {
        double? pb = _store.GetPersonalBest(track, car);
        _dispatcher.BeginInvoke(() =>
        {
            SessionLaps.Clear();
            LivePb = pb;
            if (FollowLive && IsTrackMode && SelectedLayout?.Ordinal != track)
                SelectTrack(track);
        });
    }

    // Receive thread.
    private void OnLapCompleted(LapRecord lap)
    {
        double? previousPb;
        try
        {
            previousPb = _store.GetPersonalBest(lap.TrackOrdinal, lap.CarOrdinal);
            _store.SaveLap(lap);
        }
        catch (Exception ex)
        {
            _dispatcher.BeginInvoke(() => ListenerError = $"Failed to save lap: {ex.Message}");
            return;
        }

        _dispatcher.BeginInvoke(() =>
        {
            bool isPb = previousPb == null || lap.LapTime < previousPb - 0.0005;
            if (isPb)
            {
                LivePb = lap.LapTime;
                Toast = previousPb == null
                    ? $"First time set: {LapTimeFormat.Format(lap.LapTime)}"
                    : FormattableString.Invariant($"New personal best! {LapTimeFormat.Format(lap.LapTime)}  (−{previousPb - lap.LapTime:0.000}s)");
            }
            else
            {
                Toast = FormattableString.Invariant($"Lap {lap.LapNumber}: {LapTimeFormat.Format(lap.LapTime)}  (+{lap.LapTime - previousPb:0.000}s to PB)");
            }
            ToastIsPb = isPb;
            _toastUntil = DateTime.UtcNow.AddSeconds(8);

            // Rewinds re-report the same lap number: replace it in the session list.
            var stored = new StoredLap(0, lap.SessionId, lap.TrackOrdinal, lap.CarOrdinal, lap.CarClass,
                lap.CarPerformanceIndex, lap.DrivetrainType, lap.LapNumber, lap.LapTime, lap.IsGameSessionBest, lap.RecordedAt);
            var existing = SessionLaps.FirstOrDefault(s => s.LapNumber == lap.LapNumber);
            if (existing != null) SessionLaps.Remove(existing);
            var best = LivePb ?? lap.LapTime;
            SessionLaps.Insert(0, new LapHistoryItem(stored, best));

            ReloadSummaries();
            RefreshLeaderboard();
        });
    }

    // ───────────────────────── Live panel (UI thread) ─────────────────────────

    private string _connection = "Starting…";
    public string Connection { get => _connection; private set => Set(ref _connection, value); }

    private bool _isReceiving;
    public bool IsReceiving { get => _isReceiving; private set => Set(ref _isReceiving, value); }

    private bool _isOnTrack;
    public bool IsOnTrack { get => _isOnTrack; private set => Set(ref _isOnTrack, value); }

    private string _liveTrack = "";
    public string LiveTrack { get => _liveTrack; private set => Set(ref _liveTrack, value); }

    private string _liveCar = "";
    public string LiveCar { get => _liveCar; private set => Set(ref _liveCar, value); }

    private string _liveLap = "";
    public string LiveLap { get => _liveLap; private set => Set(ref _liveLap, value); }

    private string _liveCurrent = "";
    public string LiveCurrent { get => _liveCurrent; private set => Set(ref _liveCurrent, value); }

    private string _liveLast = "";
    public string LiveLast { get => _liveLast; private set => Set(ref _liveLast, value); }

    private string _liveBest = "";
    public string LiveBest { get => _liveBest; private set => Set(ref _liveBest, value); }

    private double? _livePb;
    public double? LivePb { get => _livePb; private set { if (Set(ref _livePb, value)) OnPropertyChanged(nameof(LivePbText)); } }
    public string LivePbText => LapTimeFormat.Format(LivePb);

    private string? _toast;
    public string? Toast { get => _toast; private set => Set(ref _toast, value); }

    private bool _toastIsPb;
    public bool ToastIsPb { get => _toastIsPb; private set => Set(ref _toastIsPb, value); }
    private DateTime _toastUntil;

    private string? _warning;
    public string? Warning { get => _warning; private set => Set(ref _warning, value); }

    public long PacketCount => _listener?.PacketsReceived ?? 0;

    private void UpdateLive()
    {
        OnPropertyChanged(nameof(PacketCount));
        Warning = _formatWarning;
        if (Toast != null && DateTime.UtcNow > _toastUntil) Toast = null;

        long since = Environment.TickCount64 - Interlocked.Read(ref _lastPacketTick);
        bool receiving = _listener != null && _lastPacketTick != 0 && since < 2000;
        IsReceiving = receiving;
        Connection = _listener == null ? "Not listening"
            : receiving ? $"Receiving on UDP {_settings.ListenPort}"
            : $"Waiting for Forza on UDP {_settings.ListenPort}";

        var live = receiving ? _live : null;
        IsOnTrack = live != null;
        if (live == null)
        {
            LiveTrack = receiving ? "In menus / paused" : "Not on track";
            LiveCar = LiveLap = "";
            LiveCurrent = LiveLast = LiveBest = LapTimeFormat.Format(null);
            return;
        }

        LiveTrack = _catalog.GetTrack(live.TrackOrdinal).DisplayName;
        LiveCar = $"{_catalog.GetCar(live.CarOrdinal).DisplayName}  ·  {PerformanceClass.FromPi(live.CarPerformanceIndex)} {live.CarPerformanceIndex}";
        LiveLap = live.RacePosition > 0 ? $"Lap {live.LapNumber + 1}  ·  P{live.RacePosition}" : $"Lap {live.LapNumber + 1}";
        LiveCurrent = LapTimeFormat.Format(live.CurrentLap);
        LiveLast = LapTimeFormat.Format(live.LastLap);
        LiveBest = LapTimeFormat.Format(live.BestLap);
    }

    private void GoToLive()
    {
        if (_live is not { } live) return;
        ModeIndex = (int)BrowseMode.Tracks;
        SelectTrack(live.TrackOrdinal);
    }

    public RelayCommand RenameTrackCommand { get; }
    public RelayCommand RenameCarCommand { get; }
    public RelayCommand DeleteLapCommand { get; }
    public RelayCommand ExportCommand { get; }
    public RelayCommand ImportCommand { get; }
    public RelayCommand SettingsCommand { get; }
    public RelayCommand OpenDataFolderCommand { get; }
    public RelayCommand GoToLiveCommand { get; }
    public RelayCommand ShowEntryInOtherViewCommand { get; }

    public void Dispose()
    {
        _uiTimer.Stop();
        _listener?.Dispose();
    }
}
