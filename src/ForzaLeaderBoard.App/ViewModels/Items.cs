using System.Collections.ObjectModel;
using ForzaLeaderBoard.App.Infrastructure;
using ForzaLeaderBoard.Core.Catalog;
using ForzaLeaderBoard.Core.Data;

namespace ForzaLeaderBoard.App.ViewModels;

/// <summary>A venue (e.g. Nürburgring) grouping its layouts in the track tree.</summary>
public sealed class VenueNode : ObservableObject
{
    private bool _isExpanded;

    public VenueNode(string name, string country, IEnumerable<LayoutNode> layouts)
    {
        Name = name;
        Country = country;
        Layouts = new ObservableCollection<LayoutNode>(layouts);
    }

    public string Name { get; }
    public string Country { get; }
    public ObservableCollection<LayoutNode> Layouts { get; }
    public int LapCount => Layouts.Sum(l => l.LapCount);
    public bool HasTimes => LapCount > 0;
    public string Summary => HasTimes
        ? $"{Layouts.Count(l => l.HasTimes)}/{Layouts.Count} layouts driven"
        : $"{Layouts.Count} layout{(Layouts.Count == 1 ? "" : "s")}";

    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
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
    public int CarCount => summary?.CarCount ?? 0;
    public int LapCount => summary?.LapCount ?? 0;
    public bool HasTimes => LapCount > 0;
    public string BestTime => summary != null ? LapTimeFormat.Format(summary.BestTime) : "";
    public string Detail => HasTimes ? $"{CarCount} car{(CarCount == 1 ? "" : "s")} · {LapCount} laps" : "no times yet";
}

public sealed class CarItem(CarInfo car, CarSummary? summary)
{
    public CarInfo Car { get; } = car;
    public int Ordinal => Car.Ordinal;
    public string Name => Car.DisplayName;
    public string Make => Car.Make;
    public int TrackCount => summary?.TrackCount ?? 0;
    public int LapCount => summary?.LapCount ?? 0;
    public bool HasTimes => LapCount > 0;
    public DateTimeOffset? LastDriven => summary?.LastDriven;
    public string Detail => HasTimes
        ? $"{TrackCount} track{(TrackCount == 1 ? "" : "s")} · {LapCount} laps"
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
    public string ClassText => $"{PerformanceClass.FromPi(Pi)} {Pi}";
    public string ClassLetter => PerformanceClass.FromPi(Pi);
    public string DateText => RecordedAt.LocalDateTime.ToString("g");
    public bool IsFirst => Rank == 1;
}

public sealed class LapHistoryItem(StoredLap lap, double best)
{
    public StoredLap Lap { get; } = lap;
    public long Id => Lap.Id;
    public string LapTimeText => LapTimeFormat.Format(Lap.LapTime);
    public string Gap => LapTimeFormat.FormatGap(Lap.LapTime - best);
    public string ClassText => $"{PerformanceClass.FromPi(Lap.CarPerformanceIndex)} {Lap.CarPerformanceIndex}";
    public int LapNumber => Lap.LapNumber;
    public string DateText => Lap.RecordedAt.LocalDateTime.ToString("g");
    public bool IsBest => Math.Abs(Lap.LapTime - best) < 0.0005;
    public string SessionBest => Lap.IsGameSessionBest ? "✓" : "";
}

public sealed class ClassFilterOption(string label, string? cls)
{
    public string Label { get; } = label;
    public string? Class { get; } = cls;
    public override string ToString() => Label;
}
