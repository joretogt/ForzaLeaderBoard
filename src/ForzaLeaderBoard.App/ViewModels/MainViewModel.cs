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
using static ForzaLeaderBoard.App.Infrastructure.TextFormat;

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
    void ShowCompare(CompareRequest request);
}

/// <summary>Opens the lap compare window on two laps of a track; any lap on that track can be picked there.</summary>
public sealed record CompareRequest(
    LeaderboardStore Store, GameCatalog Catalog, int TrackOrdinal, long LapA, long LapB,
    IReadOnlyList<string> Channels, Action<IReadOnlyList<string>> SaveChannels);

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
        RenameCarCommand = new RelayCommand(() => { if (SelectedCar is { } c) RenameCarOrdinal(c.Ordinal); }, () => SelectedCar != null);
        DeleteLapCommand = new RelayCommand(p => { if (p is LapHistoryItem item) DeleteLap(item); }, p => p is LapHistoryItem);
        ExportCommand = new RelayCommand(Export);
        ImportCommand = new RelayCommand(Import, () => !IsImporting);
        SettingsCommand = new RelayCommand(EditSettings);
        OpenDataFolderCommand = new RelayCommand(() => _dialogs.OpenFolder(AppSettings.DataFolder));
        GoToLiveCommand = new RelayCommand(() => { if (_live is { } live) ShowTrack(live.TrackOrdinal); }, () => _live != null);
        ShowEntryInOtherViewCommand = new RelayCommand(p => { if (p is LeaderboardEntry e) ShowEntryInOtherView(e); }, p => p is LeaderboardEntry);
        CompareLapsCommand = new RelayCommand(CompareSelectedLaps, () => CanCompare);

        _uiTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => UpdateLive(), _dispatcher);

        ReloadSummaries();
        _uiTimer.Start();
        StartListener();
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
    public RelayCommand CompareLapsCommand { get; }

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

    /// <summary>Re-reads everything from the store after laps or names changed.</summary>
    private void Reload()
    {
        ReloadSummaries();
        RefreshLeaderboard();
    }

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
        bool searching = !string.IsNullOrWhiteSpace(TrackSearch);
        var expanded = Venues.Where(v => v.IsExpanded).Select(v => v.Name).ToHashSet();
        var summaries = _trackSummaries.ToDictionary(s => s.TrackOrdinal);

        // Every known track, plus any unknown ordinal that has laps recorded.
        var venues = _catalog.Tracks.Select(t => t.Ordinal).Union(summaries.Keys)
            .Select(o => new LayoutNode(_catalog.GetTrack(o), summaries.GetValueOrDefault(o)))
            .Where(l => !OnlyDrivenTracks || l.HasTimes)
            .Where(l => Matches(TrackSearch, l.Track.Venue, l.Track.Layout, l.Track.Country))
            .GroupBy(l => l.Track.Venue)
            .Select(g => new VenueNode(g.Key, g.First().Track.Country, g.OrderBy(l => l.Ordinal)))
            .OrderBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase);

        Venues.Clear();
        _selectedLayout = null;
        foreach (var v in venues)
        {
            v.IsExpanded = searching || expanded.Contains(v.Name);
            if (v.Layouts.FirstOrDefault(l => l.Ordinal == selected) is { } match)
            {
                _selectedLayout = match;
                match.IsSelected = true;
                v.IsExpanded = true;
            }
            Venues.Add(v);
        }
        OnPropertyChanged(nameof(SelectedLayout));
    }

    private void RebuildCars()
    {
        int? selected = _selectedCar?.Ordinal;
        var summaries = _carSummaries.ToDictionary(s => s.CarOrdinal);
        var ordinals = ShowAllCars || !string.IsNullOrWhiteSpace(CarSearch)
            ? _catalog.Cars.Select(c => c.Ordinal).Union(summaries.Keys)
            : summaries.Keys;

        var cars = ordinals
            .Select(o => new CarItem(_catalog.GetCar(o), summaries.GetValueOrDefault(o)))
            .Where(c => Matches(CarSearch, c.Name, c.Ordinal.ToString(CultureInfo.InvariantCulture)))
            .OrderByDescending(c => c.HasTimes)
            .ThenByDescending(c => c.LastDriven)
            .ThenBy(c => c.Make, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase);

        CarList.Clear();
        foreach (var c in cars) CarList.Add(c);
        _selectedCar = CarList.FirstOrDefault(c => c.Ordinal == selected);
        OnPropertyChanged(nameof(SelectedCar));
    }

    /// <summary>Every space-separated term of <paramref name="query"/> appears in at least one field.</summary>
    private static bool Matches(string query, params string[] fields) =>
        query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(term => fields.Any(f => f.Contains(term, StringComparison.CurrentCultureIgnoreCase)));

    private void RefreshLeaderboard()
    {
        int? keepTrack = _selectedEntry?.TrackOrdinal, keepCar = _selectedEntry?.CarOrdinal;
        Entries.Clear();
        foreach (var e in BuildEntries()) Entries.Add(e);
        OnPropertyChanged(nameof(IsBoardEmpty));

        SelectedEntry = Entries.FirstOrDefault(e => e.TrackOrdinal == keepTrack && e.CarOrdinal == keepCar)
                        ?? Entries.FirstOrDefault();
        RefreshHistory();
    }

    /// <summary>Sets the board title/subtitle and returns the rows for the current selection.</summary>
    private IEnumerable<LeaderboardEntry> BuildEntries()
    {
        var (piMin, piMax) = ClassFilter.Class is { } cls ? PerformanceClass.Range(cls) : (int.MinValue, int.MaxValue);

        if (IsTrackMode && SelectedLayout is { } layout)
        {
            var t = layout.Track;
            BoardTitle = t.Venue;
            BoardSubtitle = string.Join("  ·  ", new[] { t.Layout, layout.Length, t.Country }.Where(s => s.Length > 0));
            var best = _store.GetBestByTrack(t.Ordinal, piMin, piMax);
            double leader = best.Count > 0 ? best[0].Lap.LapTime : 0;
            return best.Select((b, i) =>
            {
                var car = _catalog.GetCar(b.Lap.CarOrdinal);
                return Entry(b, i, t, car.DisplayName, car.IsKnown ? "" : "unknown ordinal – right-click to name it",
                    LapTimeFormat.FormatGap(b.Lap.LapTime - leader));
            });
        }

        if (IsCarMode && SelectedCar is { } carItem)
        {
            BoardTitle = carItem.Name;
            BoardSubtitle = $"Personal bests on every layout driven  ·  ordinal {carItem.Ordinal}";
            return _store.GetBestByCar(carItem.Ordinal, piMin, piMax)
                .Select(b => (Best: b, Track: _catalog.GetTrack(b.Lap.TrackOrdinal)))
                .OrderBy(x => x.Track.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .Select((x, i) => Entry(x.Best, i, x.Track, x.Track.Venue, x.Track.Layout));
        }

        BoardTitle = IsTrackMode ? "Select a track" : "Select a car";
        BoardSubtitle = IsTrackMode
            ? "Pick a venue and layout on the left to see the best time of every car you've driven there."
            : "Pick a car on the left to see its best time on every layout.";
        return [];
    }

    private static LeaderboardEntry Entry(BestLap b, int index, TrackInfo track, string name, string subName, string gap = "") => new()
    {
        Rank = index + 1,
        TrackOrdinal = b.Lap.TrackOrdinal,
        CarOrdinal = b.Lap.CarOrdinal,
        Name = name,
        SubName = subName,
        LapTime = b.Lap.LapTime,
        Gap = gap,
        AvgSpeed = track.LengthKm is { } km && b.Lap.LapTime > 0 ? $"{km / (b.Lap.LapTime / 3600):0.0} km/h" : "",
        Pi = b.Lap.CarPerformanceIndex,
        LapCount = b.LapCount,
        RecordedAt = b.Lap.RecordedAt,
    };

    private void RefreshHistory()
    {
        LapHistory.Clear();
        if (_selectedEntry is not { } e)
        {
            HistoryTitle = "";
            return;
        }
        var laps = _store.GetLaps(e.TrackOrdinal, e.CarOrdinal);
        double best = laps.Where(l => !l.IsInvalid).Select(l => l.LapTime).DefaultIfEmpty(0).Min();
        foreach (var l in laps) LapHistory.Add(new LapHistoryItem(l, best));
        HistoryTitle = $"All laps · {_catalog.GetCar(e.CarOrdinal).DisplayName} @ {_catalog.GetTrack(e.TrackOrdinal).DisplayName}";
    }

    // ───────────────────────── Lap compare ─────────────────────────

    private IReadOnlyList<LapHistoryItem> _selectedLaps = [];

    /// <summary>Set by the view: the rows selected in the lap history (DataGrid.SelectedItems can't be bound).</summary>
    public void SetSelectedLaps(IEnumerable<LapHistoryItem> laps)
    {
        _selectedLaps = laps.ToList();
        OnPropertyChanged(nameof(CanCompare));
        OnPropertyChanged(nameof(CompareHint));
    }

    public bool CanCompare => _selectedLaps.Count == 2 && _selectedLaps.All(l => l.HasTelemetry);

    public string CompareHint => _selectedLaps.Count switch
    {
        _ when CanCompare => "Compare the two selected laps",
        2 => "Only laps recorded with telemetry (marked ✓ in TRACE) can be compared",
        _ => "Select two laps (Ctrl+click) to compare their telemetry",
    };

    private void CompareSelectedLaps()
    {
        if (!CanCompare || _selectedEntry is not { } e) return;
        // Faster lap first: it is the reference ("A") the other is measured against.
        var pair = _selectedLaps.OrderBy(l => l.LapTime).ToList();
        _dialogs.ShowCompare(new CompareRequest(_store, _catalog, e.TrackOrdinal, pair[0].Id, pair[1].Id,
            _settings.CompareChannels, channels =>
            {
                _settings.CompareChannels = channels.ToList();
                _settings.Save();
            }));
    }

    /// <summary>
    /// Track view → this car on all tracks; car view → full leaderboard of this track.
    /// Selects first, then switches mode, so the same (track, car) row stays selected.
    /// </summary>
    private void ShowEntryInOtherView(LeaderboardEntry e)
    {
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

    /// <summary>Switches to the track view with the given layout selected.</summary>
    private void ShowTrack(int ordinal)
    {
        ModeIndex = (int)BrowseMode.Tracks;
        SelectTrack(ordinal);
    }

    private void SelectTrack(int ordinal)
    {
        if (!string.IsNullOrEmpty(TrackSearch)) TrackSearch = "";
        foreach (var v in Venues)
        {
            if (v.Layouts.FirstOrDefault(x => x.Ordinal == ordinal) is not { } l) continue;
            v.IsExpanded = true;
            SelectedLayout = l;
            return;
        }
    }

    // ───────────────────────── Editing ─────────────────────────

    private void RenameTrack()
    {
        if (SelectedLayout?.Track is not { } track || _dialogs.EditTrackName(track) is not { } r) return;
        _store.SetTrackName(track.Ordinal, r.Venue, r.Layout);
        _catalog.ApplyTrackOverride(track.Ordinal, r.Venue, r.Layout);
        Reload();
    }

    public void RenameCarOrdinal(int ordinal)
    {
        if (_dialogs.EditCarName(_catalog.GetCar(ordinal)) is not { } r) return;
        _store.SetCarName(ordinal, r.Year, r.Make, r.Model);
        _catalog.ApplyCarOverride(ordinal, r.Year, r.Make, r.Model);
        Reload();
    }

    private void DeleteLap(LapHistoryItem item)
    {
        if (!_dialogs.Confirm($"Delete the {item.LapTimeText} lap from {item.DateText}?\n\nUse this for laps the game invalidated that weren't marked \"invalid\" automatically (e.g. slower than your best).")) return;
        _store.DeleteLap(item.Id);
        Reload();
    }

    private void EditSettings()
    {
        var edited = _settings.Clone();
        if (!_dialogs.EditSettings(edited)) return;

        // A lower lap limit deletes laps right away: say how many first.
        var over = _store.LapsOverLimit(edited.LapsToKeep);
        if (over.Count > 0)
        {
            if (_dialogs.Confirm($"Keeping {Count(edited.LapsToKeep, "lap")} per car and track deletes {Count(over.Count, "older lap")} " +
                                 "(and their telemetry) now. The fastest lap of each car on each track is kept.\n\nDelete them?"))
            {
                _store.DeleteLaps(over);
                Reload();
            }
            else
            {
                edited.LapsToKeep = _settings.LapsToKeep;
            }
        }
        _settings = edited;
        _settings.Save();
        StartListener();
    }

    // ───────────────────────── Import / export (hidden in the UI) ─────────────────────────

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

    private static string Csv(string s) => s.Contains(',') || s.Contains('"') ? $"\"{s.Replace("\"", "\"\"")}\"" : s;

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
            Reload();
            _dialogs.ShowInfo(ImportReport(folder, files, added, existing));

            // Show the result: jump to the first imported track if nothing is selected yet.
            if (SelectedLayout == null && files.SelectMany(f => f.Laps).FirstOrDefault() is { } first)
                ShowTrack(first.TrackOrdinal);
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

    private string ImportReport(string folder, IReadOnlyList<ImportFileResult> files, int added, int existing)
    {
        var failed = files.Where(f => f.Error != null).ToList();
        var tracks = files.SelectMany(f => f.Laps).Select(l => _catalog.GetTrack(l.TrackOrdinal).DisplayName).Distinct().ToList();
        var sb = new StringBuilder();
        sb.AppendLine($"Read {Count(files.Count, "file")} from {folder}.");
        sb.AppendLine();
        sb.AppendLine($"{Count(added, "new lap")} imported" +
                      (existing > 0 ? $", {existing} already in the leaderboard (updated)." : "."));
        if (tracks.Count > 0) sb.AppendLine($"Tracks: {string.Join(", ", tracks.Take(8))}{(tracks.Count > 8 ? ", …" : "")}");
        if (failed.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"{Count(failed.Count, "file")} skipped:");
            foreach (var f in failed.Take(10)) sb.AppendLine($"  {Path.GetFileName(f.FilePath)}: {f.Error}");
        }
        return sb.ToString();
    }

    // ───────────────────────── Telemetry ─────────────────────────

    public int ListenPort => _settings.ListenPort;

    private string? _listenerError;
    public string? ListenerError { get => _listenerError; private set => Set(ref _listenerError, value); }

    private void StartListener()
    {
        _listener?.Dispose();
        _listener = null;
        _formatWarning = null;

        var listener = new TelemetryListener(_settings.ListenPort, ForwardEndpoint());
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

    private IPEndPoint? ForwardEndpoint()
    {
        if (!_settings.ForwardEnabled) return null;
        if (IPAddress.TryParse(_settings.ForwardHost, out var ip) && _settings.ForwardPort != _settings.ListenPort)
            return new IPEndPoint(ip, _settings.ForwardPort);
        _dialogs.ShowError("Forwarding disabled: the forward address is invalid or uses the listen port.");
        return null;
    }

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
        long id;
        try
        {
            previousPb = _store.GetPersonalBest(lap.TrackOrdinal, lap.CarOrdinal);
            id = _store.SaveLap(lap);
            _store.DeleteLaps(_store.LapsOverLimit(_settings.LapsToKeep, lap.TrackOrdinal, lap.CarOrdinal));
        }
        catch (Exception ex)
        {
            _dispatcher.BeginInvoke(() => ListenerError = $"Failed to save lap: {ex.Message}");
            return;
        }
        _dispatcher.BeginInvoke(() => ShowCompletedLap(lap, id, previousPb));
    }

    private void ShowCompletedLap(LapRecord lap, long id, double? previousPb)
    {
        var time = LapTimeFormat.Format(lap.LapTime);
        if (lap.IsInvalid)
        {
            ShowToast($"Lap {lap.LapNumber}: {time}  invalid, not counted", isPb: false);
        }
        else if (previousPb == null || lap.LapTime < previousPb - 0.0005)
        {
            LivePb = lap.LapTime;
            ShowToast(previousPb == null
                ? $"First time set: {time}"
                : FormattableString.Invariant($"New personal best! {time}  (−{previousPb - lap.LapTime:0.000}s)"), isPb: true);
        }
        else
        {
            ShowToast(FormattableString.Invariant($"Lap {lap.LapNumber}: {time}  (+{lap.LapTime - previousPb:0.000}s to PB)"), isPb: false);
        }

        // Rewinds re-report the same lap number: replace it in the session list.
        if (SessionLaps.FirstOrDefault(s => s.LapNumber == lap.LapNumber) is { } existing) SessionLaps.Remove(existing);
        SessionLaps.Insert(0, new LapHistoryItem(StoredLap.From(lap, id), LivePb ?? lap.LapTime));

        Reload();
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

    private void ShowToast(string text, bool isPb)
    {
        Toast = text;
        ToastIsPb = isPb;
        _toastUntil = DateTime.UtcNow.AddSeconds(8);
    }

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
        LiveCar = $"{_catalog.GetCar(live.CarOrdinal).DisplayName}  ·  {PerformanceClass.Label(live.CarPerformanceIndex)}";
        LiveLap = live.RacePosition > 0 ? $"Lap {live.LapNumber + 1}  ·  P{live.RacePosition}" : $"Lap {live.LapNumber + 1}";
        LiveCurrent = LapTimeFormat.Format(live.CurrentLap);
        LiveLast = LapTimeFormat.Format(live.LastLap);
        LiveBest = LapTimeFormat.Format(live.BestLap);
    }

    public void Dispose()
    {
        _uiTimer.Stop();
        _listener?.Dispose();
    }
}
