using ForzaLeaderBoard.Core.Catalog;
using ForzaLeaderBoard.Core.Data;
using ForzaLeaderBoard.Core.Telemetry;

namespace ForzaLeaderBoard.Tests;

public class ParserTests
{
    [Fact]
    public void Round_trips_fm2023_packet()
    {
        var p = new ForzaPacket(true, 1234, 2000, 5, 750, 2, 55.5f, 1000, 81.2f, 82.3f, 12.5f, 300.25f, 4, 3, 1590);
        var bytes = ForzaPacketWriter.WriteFm2023(p);
        Assert.Equal(331, bytes.Length);
        Assert.True(ForzaPacketParser.TryParse(bytes, out var q, out var fmt));
        Assert.Equal(PacketFormat.Fm2023Dash, fmt);
        Assert.Equal(p, q);
    }

    [Fact]
    public void Sled_packets_are_rejected()
    {
        Assert.False(ForzaPacketParser.TryParse(new byte[232], out _, out var fmt));
        Assert.Equal(PacketFormat.Sled, fmt);
    }

    [Fact]
    public void Fm7_dash_has_no_track()
    {
        var full = ForzaPacketWriter.WriteFm2023(new ForzaPacket(true, 0, 10, 0, 500, 0, 0, 0, 0, 90f, 0, 0, 2, 1, 530));
        Assert.True(ForzaPacketParser.TryParse(full.AsSpan(0, 311), out var q, out var fmt));
        Assert.Equal(PacketFormat.Fm7Dash, fmt);
        Assert.Null(q.TrackOrdinal);
        Assert.Equal(90f, q.LastLap);
    }
}

public class CatalogTests
{
    [Fact]
    public void Embedded_lists_load()
    {
        var c = GameCatalog.LoadDefault();
        Assert.True(c.Tracks.Count > 70);
        Assert.True(c.Cars.Count > 800);
        Assert.Equal("Circuit de Spa-Francorchamps", c.GetTrack(530).Venue);
        Assert.Equal("Ferrari", c.GetCar(249).Make);
        Assert.False(c.GetTrack(99999).IsKnown);
    }

    [Theory]
    [InlineData(300, "E"), InlineData(301, "D"), InlineData(650, "A"), InlineData(800, "S"), InlineData(999, "X")]
    public void Class_from_pi(int pi, string cls) => Assert.Equal(cls, PerformanceClass.FromPi(pi));
}

public class StoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"flb-test-{Guid.NewGuid():N}.db");

    private static LapRecord Lap(string session, int n, double t, int car = 1, int track = 530, int pi = 650) =>
        new(session, track, car, 4, pi, 1, n, t, false, DateTimeOffset.Now);

    [Fact]
    public void Invalid_laps_are_kept_in_history_but_never_count_as_best()
    {
        var s = new LeaderboardStore(_path);
        s.SaveLap(Lap("a", 1, 79.693));
        s.SaveLap(Lap("a", 2, 60.679) with { IsInvalid = true });
        s.SaveLap(Lap("a", 3, 67.646));
        s.SaveLap(Lap("b", 1, 50.0, car: 2) with { IsInvalid = true }); // car with only an invalid lap

        Assert.Equal(67.646, s.GetPersonalBest(530, 1));
        Assert.Null(s.GetPersonalBest(530, 2));
        var best = Assert.Single(s.GetBestByTrack(530));
        Assert.Equal(67.646, best.Lap.LapTime);
        Assert.Equal(2, best.LapCount);
        Assert.Equal(67.646, Assert.Single(s.GetBestByCar(1)).Lap.LapTime);
        var summary = Assert.Single(s.GetTrackSummaries());
        Assert.Equal((1, 2, 67.646), (summary.CarCount, summary.LapCount, summary.BestTime));

        var history = s.GetLaps(530, 1);
        Assert.Equal(3, history.Count);
        Assert.True(history.Single(l => l.LapNumber == 2).IsInvalid);
    }

    [Fact]
    public void Old_database_without_invalid_column_is_migrated()
    {
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_path}"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE laps (id INTEGER PRIMARY KEY AUTOINCREMENT, session_id TEXT NOT NULL, track INTEGER NOT NULL,
                    car INTEGER NOT NULL, car_class INTEGER NOT NULL, pi INTEGER NOT NULL, drivetrain INTEGER NOT NULL,
                    lap_number INTEGER NOT NULL, lap_time REAL NOT NULL, session_best INTEGER NOT NULL,
                    recorded_at TEXT NOT NULL, UNIQUE(session_id, lap_number));
                INSERT INTO laps (session_id, track, car, car_class, pi, drivetrain, lap_number, lap_time, session_best, recorded_at)
                VALUES ('old', 530, 1, 4, 650, 1, 1, 90.5, 1, '2026-01-01T00:00:00.0000000+00:00');
                """;
            cmd.ExecuteNonQuery();
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        var s = new LeaderboardStore(_path);
        Assert.False(Assert.Single(s.GetLaps(530, 1)).IsInvalid);
        Assert.Equal(90.5, s.GetPersonalBest(530, 1));
        new LeaderboardStore(_path); // opening again must not try to add the column twice
    }

    [Fact]
    public void Best_per_car_per_track()
    {
        var s = new LeaderboardStore(_path);
        s.SaveLap(Lap("a", 1, 140.0, car: 1));
        s.SaveLap(Lap("a", 2, 138.5, car: 1));
        s.SaveLap(Lap("b", 1, 137.0, car: 2));
        s.SaveLap(Lap("c", 1, 120.0, car: 1, track: 540));

        var spa = s.GetBestByTrack(530);
        Assert.Equal(2, spa.Count);
        Assert.Equal((2, 137.0), (spa[0].Lap.CarOrdinal, spa[0].Lap.LapTime));
        Assert.Equal((1, 138.5, 2), (spa[1].Lap.CarOrdinal, spa[1].Lap.LapTime, spa[1].LapCount));

        var car1 = s.GetBestByCar(1);
        Assert.Equal(new[] { 540, 530 }, car1.Select(b => b.Lap.TrackOrdinal));
        Assert.Equal(138.5, s.GetPersonalBest(530, 1));
    }

    [Fact]
    public void Pi_filter_restricts_laps()
    {
        var s = new LeaderboardStore(_path);
        s.SaveLap(Lap("a", 1, 130.0, pi: 750)); // S class, faster
        s.SaveLap(Lap("b", 1, 140.0, pi: 650)); // A class
        var (min, max) = PerformanceClass.Range("A");
        Assert.Equal(140.0, Assert.Single(s.GetBestByTrack(530, min, max)).Lap.LapTime);
    }

    [Fact]
    public void Same_session_lap_is_replaced_not_duplicated()
    {
        var s = new LeaderboardStore(_path);
        s.SaveLap(Lap("a", 1, 99.0));
        s.SaveLap(Lap("a", 1, 98.5));
        Assert.Equal(98.5, Assert.Single(s.GetLaps(530, 1)).LapTime);
    }

    [Fact]
    public void Name_overrides_persist()
    {
        var s = new LeaderboardStore(_path);
        s.SetTrackName(5000, "New Venue", "GP");
        s.SetCarName(9999, 2026, "Make", "Model");
        Assert.Equal("New Venue", Assert.Single(s.GetTrackOverrides()).Venue);
        Assert.Equal(2026, Assert.Single(s.GetCarOverrides()).Year);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _path, _path + "-wal", _path + "-shm" })
            if (File.Exists(f)) File.Delete(f);
    }
}
