using System.Globalization;
using System.Text.Json;
using ForzaLeaderBoard.Core.Telemetry;

namespace ForzaLeaderBoard.Core.Import;

public sealed record ImportFileResult(string FilePath, IReadOnlyList<LapRecord> Laps, string? Error);

/// <summary>
/// Reads JSON telemetry logs: an object with a "packets" array (or a bare
/// array) of Data Out packets with field names as in the Forza docs
/// (carOrdinal, trackOrdinal, lapNumber, lastLap, ...; any casing).
///
/// Works both for "one snapshot per completed lap" logs and for continuous
/// packet logs: for every (track, car, lapNumber) the last reported LastLap
/// wins, which also skips the stale value right after the line and keeps the
/// re-driven time after a rewind.
///
/// Session ids are derived from the file name, so importing the same file
/// twice updates the same rows instead of duplicating them.
/// </summary>
public static class LapLogImporter
{
    private const double MaxPlausibleLapSeconds = 60 * 60;

    public static IReadOnlyList<ImportFileResult> ImportFolder(string folder) =>
        Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .Select(ImportFile)
            .ToList();

    public static ImportFileResult ImportFile(string path)
    {
        try
        {
            var start = SessionStart(path);
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            var laps = Parse(doc.RootElement, Path.GetFileNameWithoutExtension(path), start);
            return new ImportFileResult(path, laps, laps.Count == 0 ? "no completed laps found" : null);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new ImportFileResult(path, [], ex.Message);
        }
    }

    /// <summary>Parses a log document. <paramref name="sessionStart"/> + currentRaceTime gives each lap's timestamp.</summary>
    public static IReadOnlyList<LapRecord> Parse(JsonElement root, string sessionName, DateTimeOffset sessionStart)
    {
        JsonElement packets = root.ValueKind == JsonValueKind.Array ? root
            : TryGet(root, "packets", out var p) && p.ValueKind == JsonValueKind.Array ? p
            : default;
        if (packets.ValueKind != JsonValueKind.Array)
            return [];

        var laps = new Dictionary<(int Track, int Car, int Lap), LapRecord>();
        foreach (var pk in packets.EnumerateArray())
        {
            if (pk.ValueKind != JsonValueKind.Object) continue;
            if (TryNum(pk, "isRaceOn", out var on) && on == 0) continue;

            int lapNumber = (int)Num(pk, "lapNumber");
            double lastLap = Num(pk, "lastLap");
            if (lapNumber < 1 || lastLap <= 0 || lastLap > MaxPlausibleLapSeconds) continue;

            int car = (int)Num(pk, "carOrdinal");
            int track = TryNum(pk, "trackOrdinal", out var t) ? (int)t : LapDetector.UnknownTrack;
            double best = Num(pk, "bestLap");
            double raceTime = Num(pk, "currentRaceTime");

            laps[(track, car, lapNumber)] = new LapRecord(
                SessionId: $"import:{sessionName}:{track}:{car}",
                TrackOrdinal: track,
                CarOrdinal: car,
                CarClass: (int)Num(pk, "carClass"),
                CarPerformanceIndex: (int)Num(pk, "carPerformanceIndex"),
                DrivetrainType: (int)Num(pk, "drivetrainType"),
                LapNumber: lapNumber,
                LapTime: Math.Round(lastLap, 3),
                IsGameSessionBest: best > 0 && Math.Abs(best - lastLap) < 0.0005,
                RecordedAt: raceTime > 0 ? sessionStart.AddSeconds(raceTime) : sessionStart);
        }
        return laps.Values.OrderBy(l => l.RecordedAt).ThenBy(l => l.LapNumber).ToList();
    }

    /// <summary>File names like 20250815_220446.json are the local session start time; otherwise use the file's write time.</summary>
    private static DateTimeOffset SessionStart(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        if (name.Length >= 15 && DateTime.TryParseExact(name[..15], "yyyyMMdd_HHmmss",
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt))
            return new DateTimeOffset(dt);
        return new DateTimeOffset(File.GetLastWriteTime(path));
    }

    private static bool TryGet(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static bool TryNum(JsonElement obj, string name, out double value)
    {
        value = 0;
        return TryGet(obj, name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out value);
    }

    private static double Num(JsonElement obj, string name) => TryNum(obj, name, out var v) ? v : 0;
}
