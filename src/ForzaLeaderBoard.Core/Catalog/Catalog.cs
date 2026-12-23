using System.Globalization;
using System.Reflection;

namespace ForzaLeaderBoard.Core.Catalog;

public sealed record TrackInfo(int Ordinal, string Venue, string Layout, string Country, double? LengthKm, bool IsKnown)
{
    public string DisplayName => $"{Venue} – {Layout}";
}

public sealed record CarInfo(int Ordinal, int? Year, string Make, string Model, bool IsKnown)
{
    public string DisplayName => Year is { } y ? $"{y} {Make} {Model}" : $"{Make} {Model}";
}

/// <summary>
/// Maps telemetry ordinals to human names. Sources, later ones winning:
///  1. the lists embedded in the app,
///  2. optional tracks.csv / cars.csv in the app data folder (same format),
///     for adding tracks or cars released after this build,
///  3. names the user typed in the app (stored in the database).
/// </summary>
public sealed class GameCatalog
{
    private readonly Dictionary<int, TrackInfo> _tracks = new();
    private readonly Dictionary<int, CarInfo> _cars = new();

    public IReadOnlyCollection<TrackInfo> Tracks => _tracks.Values;
    public IReadOnlyCollection<CarInfo> Cars => _cars.Values;

    public static GameCatalog LoadDefault(string? userDataFolder = null)
    {
        var c = new GameCatalog();
        var asm = typeof(GameCatalog).Assembly;
        c.LoadTracks(ReadResource(asm, "ForzaLeaderBoard.tracks.csv"));
        c.LoadCars(ReadResource(asm, "ForzaLeaderBoard.cars.csv"));

        if (userDataFolder != null)
        {
            var t = Path.Combine(userDataFolder, "tracks.csv");
            var k = Path.Combine(userDataFolder, "cars.csv");
            if (File.Exists(t)) c.LoadTracks(File.ReadAllText(t));
            if (File.Exists(k)) c.LoadCars(File.ReadAllText(k));
        }
        return c;
    }

    private static string ReadResource(Assembly asm, string name)
    {
        using var s = asm.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing embedded resource {name}");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    /// <summary>Format: ordinal,venue,location,country,layout,lengthKm</summary>
    public void LoadTracks(string csv)
    {
        foreach (var f in Rows(csv))
        {
            if (f.Length < 5 || !int.TryParse(f[0], out int ord)) continue;
            double? len = f.Length > 5 && double.TryParse(f[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var l) ? l : null;
            _tracks[ord] = new TrackInfo(ord, f[1], f[4], f[3].ToUpperInvariant(), len, true);
        }
    }

    /// <summary>Format: ordinal,year,make,model</summary>
    public void LoadCars(string csv)
    {
        foreach (var f in Rows(csv))
        {
            if (f.Length < 4 || !int.TryParse(f[0], out int ord)) continue;
            int? year = int.TryParse(f[1], out var y) ? y : null;
            // Model names may themselves contain commas; keep the remainder intact.
            _cars[ord] = new CarInfo(ord, year, f[2], string.Join(",", f[3..]), true);
        }
    }

    public void ApplyTrackOverride(int ordinal, string venue, string layout)
    {
        _tracks.TryGetValue(ordinal, out var existing);
        _tracks[ordinal] = new TrackInfo(ordinal, venue, layout, existing?.Country ?? "", existing?.LengthKm, true);
    }

    public void ApplyCarOverride(int ordinal, int? year, string make, string model) =>
        _cars[ordinal] = new CarInfo(ordinal, year, make, model, true);

    public TrackInfo GetTrack(int ordinal) =>
        _tracks.TryGetValue(ordinal, out var t) ? t
        : ordinal < 0 ? new TrackInfo(ordinal, "Unknown track", "No track ID in packet format", "", null, false)
        : new TrackInfo(ordinal, "Unknown track", $"Track #{ordinal}", "", null, false);

    public CarInfo GetCar(int ordinal) =>
        _cars.TryGetValue(ordinal, out var c) ? c
        : new CarInfo(ordinal, null, "Unknown car", $"#{ordinal}", false);

    private static IEnumerable<string[]> Rows(string csv)
    {
        foreach (var raw in csv.Split('\n'))
        {
            var line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0 || line.StartsWith('#')) continue;
            yield return line.Split(',').Select(s => s.Trim()).ToArray();
        }
    }
}

public static class PerformanceClass
{
    /// <summary>Forza Motorsport (2023) class bands by Performance Index.</summary>
    public static string FromPi(int pi) => pi switch
    {
        <= 0 => "?",
        <= 300 => "E",
        <= 400 => "D",
        <= 500 => "C",
        <= 600 => "B",
        <= 700 => "A",
        <= 800 => "S",
        <= 900 => "R",
        <= 998 => "P",
        _ => "X",
    };

    /// <summary>"A 650"</summary>
    public static string Label(int pi) => $"{FromPi(pi)} {pi}";

    public static readonly string[] All = ["E", "D", "C", "B", "A", "S", "R", "P", "X"];

    public static (int Min, int Max) Range(string cls) => cls switch
    {
        "E" => (1, 300),
        "D" => (301, 400),
        "C" => (401, 500),
        "B" => (501, 600),
        "A" => (601, 700),
        "S" => (701, 800),
        "R" => (801, 900),
        "P" => (901, 998),
        "X" => (999, int.MaxValue),
        _ => (int.MinValue, int.MaxValue),
    };
}
