using ForzaLeaderBoard.Core.Data;
using ForzaLeaderBoard.Core.Import;

namespace ForzaLeaderBoard.Tests;

public class ImportTests : IDisposable
{
    private readonly string _dir = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), $"flb-import-{Guid.NewGuid():N}")).FullName;

    // Same shape as the snapshot logs in Documents\ForzaLogs (trimmed to the fields that matter, plus noise).
    private const string SnapshotLog = """
        {
          "packets": [
            { "isRaceOn": 1, "engineMaxRpm": 7999.995, "carOrdinal": 3862, "carClass": 2, "carPerformanceIndex": 480,
              "drivetrainType": 0, "bestLap": 525.4224, "lastLap": 525.4224, "currentLap": 4.861537E-4,
              "currentRaceTime": 526.96387, "lapNumber": 1, "racePosition": 1, "trackOrdinal": 32 },
            { "isRaceOn": 1, "carOrdinal": 3862, "carClass": 2, "carPerformanceIndex": 480,
              "drivetrainType": 0, "bestLap": 518.14185, "lastLap": 518.14185, "currentLap": 0.008657165,
              "currentRaceTime": 1045.1139, "lapNumber": 2, "racePosition": 1, "trackOrdinal": 32 }
          ]
        }
        """;

    private string Write(string name, string json)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void Reads_snapshot_log_with_session_start_from_file_name()
    {
        var r = LapLogImporter.ImportFile(Write("20250815_220446.json", SnapshotLog));
        Assert.Null(r.Error);
        Assert.Equal(2, r.Laps.Count);

        var lap1 = r.Laps[0];
        Assert.Equal((32, 3862, 480, 1, 525.422), (lap1.TrackOrdinal, lap1.CarOrdinal, lap1.CarPerformanceIndex, lap1.LapNumber, lap1.LapTime));
        Assert.True(lap1.IsGameSessionBest);
        var start = new DateTimeOffset(new DateTime(2025, 8, 15, 22, 4, 46, DateTimeKind.Local));
        Assert.Equal(start.AddSeconds(526.96387), lap1.RecordedAt);
        Assert.Equal(518.142, r.Laps[1].LapTime);
    }

    [Fact]
    public void Continuous_log_keeps_final_last_lap_per_lap_number()
    {
        // Lap 1 completes; first packet after the line still carries a stale LastLap of 0, then 90.5.
        var json = """
            [
              { "lapNumber": 0, "lastLap": 0,    "bestLap": 0,    "currentRaceTime": 89.9, "carOrdinal": 1, "trackOrdinal": 530, "carPerformanceIndex": 700 },
              { "lapNumber": 1, "lastLap": 0,    "bestLap": 0,    "currentRaceTime": 90.5, "carOrdinal": 1, "trackOrdinal": 530, "carPerformanceIndex": 700 },
              { "lapNumber": 1, "lastLap": 90.5, "bestLap": 90.5, "currentRaceTime": 90.6, "carOrdinal": 1, "trackOrdinal": 530, "carPerformanceIndex": 700 },
              { "lapNumber": 1, "lastLap": 90.5, "bestLap": 90.5, "currentRaceTime": 120,  "carOrdinal": 1, "trackOrdinal": 530, "carPerformanceIndex": 700 },
              { "isRaceOn": 0, "lapNumber": 7, "lastLap": 1, "carOrdinal": 1, "trackOrdinal": 530 }
            ]
            """;
        var lap = Assert.Single(LapLogImporter.ImportFile(Write("session.json", json)).Laps);
        Assert.Equal(90.5, lap.LapTime);
    }

    [Fact]
    public void Bad_files_are_reported_not_thrown()
    {
        Write("broken.json", "{ not json");
        Write("empty.json", """{ "packets": [] }""");
        var results = LapLogImporter.ImportFolder(_dir);
        Assert.All(results, r => Assert.NotNull(r.Error));
    }

    [Fact]
    public void Importing_twice_does_not_duplicate()
    {
        Write("20250815_220446.json", SnapshotLog);
        var store = new LeaderboardStore(Path.Combine(_dir, "lb.db"));

        var laps = LapLogImporter.ImportFolder(_dir).SelectMany(r => r.Laps).ToList();
        Assert.Equal((2, 0), store.SaveLaps(laps));
        Assert.Equal((0, 2), store.SaveLaps(LapLogImporter.ImportFolder(_dir).SelectMany(r => r.Laps)));

        Assert.Equal(2, store.GetLaps(32, 3862).Count);
        Assert.Equal(518.142, store.GetPersonalBest(32, 3862));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}
