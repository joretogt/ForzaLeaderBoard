using ForzaLeaderBoard.Core.Data;
using ForzaLeaderBoard.Core.Telemetry;

namespace ForzaLeaderBoard.Tests;

public class TelemetryTests
{
    private const float Dt = 1f / 60f;

    /// <summary>A packet on a 100 m radius circle, <paramref name="lapTime"/> per lap at constant speed.</summary>
    private static ForzaPacket Circle(ushort lap, float t, float lapTime, float lastLap = 0, float bestLap = 0)
    {
        double a = 2 * Math.PI * t / lapTime;
        float speed = (float)(2 * Math.PI * 100 / lapTime);
        return new ForzaPacket(true, 0, 1, 4, 650, 1, speed, 0, bestLap, lastLap, t, t, lap, 1, 530,
            PositionX: (float)(100 * Math.Cos(a)), PositionZ: (float)(100 * Math.Sin(a)),
            EngineRpm: 5000, Throttle: 255, Gear: 3, Steer: -20);
    }

    /// <summary>Drives laps of the given times; LastLap arrives one packet after the line.</summary>
    private static List<LapRecord> Drive(LapDetector d, params float[] lapTimes)
    {
        var laps = new List<LapRecord>();
        d.LapCompleted += laps.Add;
        float best = 0, last = 0;
        for (int n = 0; n < lapTimes.Length; n++)
        {
            for (float t = 0; t < lapTimes[n]; t += Dt)
                d.Process(Circle((ushort)n, t, lapTimes[n], last, best));
            last = lapTimes[n];
            best = best == 0 ? last : Math.Min(best, last);
            d.Process(Circle((ushort)(n + 1), Dt, lapTimes[n], 0, best)); // line crossed, LastLap not yet updated
            d.Process(Circle((ushort)(n + 1), 2 * Dt, lapTimes[n], last, best));
        }
        return laps;
    }

    [Fact]
    public void Completed_lap_carries_its_trace()
    {
        var laps = Drive(new LapDetector(), 30f, 31f);
        Assert.Equal(2, laps.Count);
        var tel = Assert.IsType<LapTelemetry>(laps[1].Telemetry);
        Assert.InRange(tel.Count, 31 * 60 - 3, 31 * 60 + 3);
        Assert.InRange(tel.Duration, 30.9, 31.0);
        Assert.InRange(tel.Length, 2 * Math.PI * 100 - 2, 2 * Math.PI * 100 + 1); // one circle
        Assert.Equal(3, tel.Value(TelemetryChannel.Gear, 10));
        Assert.Equal(100, tel.Value(TelemetryChannel.Throttle, 10), 1);
    }

    [Fact]
    public void Lap_joined_midway_has_no_trace()
    {
        var d = new LapDetector();
        var laps = new List<LapRecord>();
        d.LapCompleted += laps.Add;
        for (float t = 15; t < 30; t += Dt) d.Process(Circle(0, t, 30));
        d.Process(Circle(1, Dt, 30, 30, 30));
        Assert.Null(Assert.Single(laps).Telemetry);
    }

    [Fact]
    public void Rewind_cuts_the_undone_part_of_the_trace()
    {
        var d = new LapDetector();
        var laps = new List<LapRecord>();
        d.LapCompleted += laps.Add;
        for (float t = 0; t < 20; t += Dt) d.Process(Circle(0, t, 30));
        // Rewind 5 s, then drive on to the line.
        for (float t = 15; t < 30; t += Dt) d.Process(Circle(0, t, 30));
        d.Process(Circle(1, Dt, 30, 30, 30));

        var tel = Assert.Single(laps).Telemetry!;
        for (int i = 1; i < tel.Count; i++) Assert.True(tel.Time[i] > tel.Time[i - 1]);
        Assert.InRange(tel.Count, 30 * 60 - 3, 30 * 60 + 3);
    }

    [Fact]
    public void Rewind_back_across_the_line_restores_the_previous_laps_trace()
    {
        var d = new LapDetector();
        var laps = new List<LapRecord>();
        d.LapCompleted += laps.Add;
        for (float t = 0; t < 30; t += Dt) d.Process(Circle(0, t, 30));
        for (int i = 1; i < 40; i++) d.Process(Circle(1, i * Dt, 30, 30, 30)); // committed
        // Rewind to 28 s into lap 1 and cross again, slower.
        for (float t = 28; t < 31; t += Dt) d.Process(Circle(0, t, 30, 0, 30));
        d.Process(Circle(1, Dt, 30, 0, 30));
        d.Process(Circle(1, 2 * Dt, 30, 31, 30));

        Assert.Equal(2, laps.Count);
        var tel = laps[1].Telemetry!;
        Assert.Equal(1, laps[1].LapNumber);
        Assert.InRange(tel.Duration, 30.9, 31.0);
        Assert.True(tel.Time[0] < 0.1); // still starts at the line
    }

    [Fact]
    public void Trace_survives_serialization()
    {
        var tel = Drive(new LapDetector(), 60f)[0].Telemetry!;
        var bytes = tel.Serialize();
        var back = LapTelemetry.Deserialize(bytes);
        Assert.Equal(tel.Count, back.Count);
        for (int i = 0; i < tel.Count; i++)
        {
            Assert.Equal(tel.Time[i], back.Time[i], 0.0006);  // stored in ms
            Assert.Equal(tel.X[i], back.X[i], 0.006);         // cm
            Assert.Equal(tel.Z[i], back.Z[i], 0.006);
            Assert.Equal(tel.Speed[i], back.Speed[i], 0.006);
        }
        Assert.Equal(tel.Steer, back.Steer);
        Assert.Equal(tel.Gear, back.Gear);
        Assert.Equal(tel.Throttle, back.Throttle);
        Assert.InRange(back.Length, tel.Length * 0.999, tel.Length * 1.001); // cm rounding adds a little path
        Assert.InRange(bytes.Length, 1, 40_000); // a minute of driving
    }

    [Fact]
    public void Gear_holds_through_a_shift()
    {
        byte[] raw = [11, 11, 3, 3, 11, 11, 11, 2, 2];
        var tel = LapTelemetry.FromSamples(raw.Select((g, i) => new TelemetrySample(i * 0.1f, i, 0, 0, 10, 4000, 0, 0, 0, 0, 0, 0, g, 0)).ToList());
        Assert.Equal(new[] { 3, 3, 3, 3, 3, 3, 3, 2, 2 }, Enumerable.Range(0, tel.Count).Select(i => (int)tel.Value(TelemetryChannel.Gear, i)));
    }

    [Fact]
    public void Corrupt_data_is_rejected()
    {
        Assert.Throws<InvalidDataException>(() => LapTelemetry.Deserialize([9, 1, 2, 3]));
    }

    [Fact]
    public void Delta_at_the_finish_is_the_lap_time_difference()
    {
        var laps = Drive(new LapDetector(), 30f, 32f);
        var cmp = new LapComparison(laps[0].Telemetry!, laps[1].Telemetry!);
        Assert.Equal(0, cmp.DeltaAt(0), 1);
        Assert.Equal(1, cmp.DeltaAt(cmp.Length / 2), 1);
        Assert.Equal(2, cmp.DeltaAt(cmp.Length), 1);
    }

    [Fact]
    public void Packet_round_trips_trace_fields()
    {
        var p = Circle(2, 12.5f, 30) with { PositionY = 7.5f, AccelerationX = -3.25f, AccelerationZ = 4.5f, Brake = 128, Clutch = 9, HandBrake = 255 };
        Assert.True(ForzaPacketParser.TryParse(ForzaPacketWriter.WriteFm2023(p), out var q, out _));
        Assert.Equal(p, q);
    }
}

public class TelemetryStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"flb-test-{Guid.NewGuid():N}.db");

    private static readonly LapTelemetry Trace = LapTelemetry.FromSamples(
        Enumerable.Range(0, 100).Select(i => new TelemetrySample(i * 0.1f, i, 0, 0, 10, 4000, 0, 0, 200, 0, 0, 0, 3, 0)).ToList());

    private static LapRecord Lap(string session, int n, double t, int minutesAgo, bool invalid = false, LapTelemetry? tel = null) =>
        new(session, 530, 1, 4, 650, 1, n, t, false, DateTimeOffset.Now.AddMinutes(-minutesAgo), invalid, tel);

    [Fact]
    public void Telemetry_is_stored_and_flagged()
    {
        var s = new LeaderboardStore(_path);
        long withTrace = s.SaveLap(Lap("a", 1, 90, 2, tel: Trace));
        long without = s.SaveLap(Lap("a", 2, 91, 1));

        var laps = s.GetLaps(530, 1);
        Assert.True(laps.Single(l => l.Id == withTrace).HasTelemetry);
        Assert.False(laps.Single(l => l.Id == without).HasTelemetry);
        Assert.True(Assert.Single(s.GetBestByTrack(530)).Lap.HasTelemetry);
        Assert.Equal(withTrace, Assert.Single(s.GetLapsWithTelemetry(530)).Id);
        Assert.Equal(100, s.GetTelemetry(withTrace)!.Count);
        Assert.Null(s.GetTelemetry(without));

        // Re-driven after a rewind without a trace: the old trace goes too.
        Assert.Equal(withTrace, s.SaveLap(Lap("a", 1, 89, 0)));
        Assert.Null(s.GetTelemetry(withTrace));

        s.SaveLap(Lap("a", 3, 95, 0, tel: Trace));
        long id3 = s.GetLaps(530, 1).Single(l => l.LapNumber == 3).Id;
        s.DeleteLap(id3);
        Assert.Null(s.GetTelemetry(id3));
    }

    [Fact]
    public void Limit_keeps_the_fastest_and_the_newest()
    {
        var s = new LeaderboardStore(_path);
        s.SaveLap(Lap("a", 1, 95, 50));
        s.SaveLap(Lap("a", 2, 90, 40));                 // fastest valid
        s.SaveLap(Lap("a", 3, 80, 30, invalid: true));  // faster, but invalid
        s.SaveLap(Lap("a", 4, 96, 20));
        s.SaveLap(Lap("a", 5, 97, 10));
        s.SaveLap(Lap("b", 1, 70, 5) with { CarOrdinal = 2 }); // other car: untouched

        Assert.Empty(s.LapsOverLimit(0));
        Assert.Empty(s.LapsOverLimit(5));

        s.DeleteLaps(s.LapsOverLimit(3, 530, 1));
        Assert.Equal(new[] { 2, 4, 5 }, s.GetLaps(530, 1).Select(l => l.LapNumber).Order());

        s.DeleteLaps(s.LapsOverLimit(1));
        Assert.Equal(2, Assert.Single(s.GetLaps(530, 1)).LapNumber);
        Assert.Single(s.GetLaps(530, 2));
    }

    [Fact]
    public void Limit_with_only_invalid_laps_keeps_the_newest()
    {
        var s = new LeaderboardStore(_path);
        s.SaveLap(Lap("a", 1, 80, 30, invalid: true));
        s.SaveLap(Lap("a", 2, 81, 20, invalid: true));
        s.DeleteLaps(s.LapsOverLimit(1));
        Assert.Equal(2, Assert.Single(s.GetLaps(530, 1)).LapNumber);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _path, _path + "-wal", _path + "-shm" })
            if (File.Exists(f)) File.Delete(f);
    }
}
