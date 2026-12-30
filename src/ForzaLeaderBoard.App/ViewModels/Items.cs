using System.Collections.ObjectModel;
using ForzaLeaderBoard.App.Infrastructure;
using ForzaLeaderBoard.Core.Catalog;
using ForzaLeaderBoard.Core.Data;
using static ForzaLeaderBoard.App.Infrastructure.TextFormat;

namespace ForzaLeaderBoard.App.ViewModels;

/// <summary>A venue (e.g. Nürburgring) grouping its layouts in the track tree.</summary>
public sealed class VenueNode(string name, string country, IEnumerable<LayoutNode> layouts) : ObservableObject
{
    private bool _isExpanded;
    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }

    public string Name { get; } = name;
    public string Country { get; } = country;
    public ObservableCollection<LayoutNode> Layouts { get; } = new(layouts);
    public bool HasTimes => Layouts.Any(l => l.HasTimes);
    public string Summary => HasTimes
        ? $"{Layouts.Count(l => l.HasTimes)}/{Layouts.Count} layouts driven"
        : Count(Layouts.Count, "layout");
}

/// <summary>One track layout, the unit a leaderboard belongs to.</summary>
public sealed class LayoutNode(TrackInfo track, TrackSummary? summary) : ObservableObject
{
    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    public TrackInfo Track { get; } = track;
    public int Ordinal => Track.Ordinal;
    public string Layout => Track.Layout;
    public string Length => Track.LengthKm is { } km ? $"{km:0.00} km" : "";
    public bool HasTimes => summary?.LapCount > 0;
    public string BestTime => summary != null ? LapTimeFormat.Format(summary.BestTime) : "";
    public string Detail => summary is { LapCount: > 0 } s
        ? $"{Count(s.CarCount, "car")} · {Count(s.LapCount, "lap")}"
        : "no times yet";
}

public sealed class CarItem(CarInfo car, CarSummary? summary)
{
    public CarInfo Car { get; } = car;
    public int Ordinal => Car.Ordinal;
    public string Name => Car.DisplayName;
    public string Make => Car.Make;
    public bool HasTimes => summary?.LapCount > 0;
    public DateTimeOffset? LastDriven => summary?.LastDriven;
    public string Detail => summary is { LapCount: > 0 } s
        ? $"{Count(s.TrackCount, "track")} · {Count(s.LapCount, "lap")}"
        : "not driven";
}

/// <summary>A leaderboard row: a car (when browsing a track) or a track (when browsing a car).</summary>
public sealed class LeaderboardEntry
{
    public required int Rank { get; init; }
    public required int TrackOrdinal { get; init; }
    public required int CarOrdinal { get; init; }
    public required string Name { get; init; }
    public required string SubName { get; init; }
    public required double LapTime { get; init; }
    public required int Pi { get; init; }
    public required int LapCount { get; init; }
    public required DateTimeOffset RecordedAt { get; init; }
    public string Gap { get; init; } = "";
    public string AvgSpeed { get; init; } = "";

    public string LapTimeText => LapTimeFormat.Format(LapTime);
    public string ClassText => PerformanceClass.Label(Pi);
    public string DateText => Date(RecordedAt);
    public bool IsFirst => Rank == 1;
}

public sealed class LapHistoryItem(StoredLap lap, double best)
{
    public long Id => lap.Id;
    public int LapNumber => lap.LapNumber;
    public double LapTime => lap.LapTime;
    public bool HasTelemetry => lap.HasTelemetry;
    public string TelemetryMark => lap.HasTelemetry ? "✓" : "";
    public string LapTimeText => LapTimeFormat.Format(lap.LapTime);
    public string Gap => lap.IsInvalid ? "invalid" : LapTimeFormat.FormatGap(lap.LapTime - best);
    public string ClassText => PerformanceClass.Label(lap.CarPerformanceIndex);
    public string DateText => Date(lap.RecordedAt);
    public string SessionBest => lap.IsGameSessionBest ? "✓" : "";
    public bool IsInvalid => lap.IsInvalid;
}

public sealed class ClassFilterOption(string label, string? cls)
{
    public string? Class { get; } = cls;
    public override string ToString() => label;
}
