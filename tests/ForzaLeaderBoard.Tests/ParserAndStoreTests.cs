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
