using ForzaLeaderBoard.Core.Telemetry;

namespace ForzaLeaderBoard.Tests;

public class LapDetectorTests
{
    private static ForzaPacket P(ushort lap, float raceTime, float lastLap = 0, float bestLap = 0,
        int car = 1234, int track = 530, bool on = true) =>
        new(on, 0, car, 4, 650, 1, 50, 0, bestLap, lastLap, 0, raceTime, lap, 1, track);

    private static (LapDetector, List<LapRecord>) Make()
    {
        var d = new LapDetector(() => new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var laps = new List<LapRecord>();
        d.LapCompleted += laps.Add;
        return (d, laps);
    }

    [Fact]
    public void Records_lap_when_lap_number_increments_and_last_lap_arrives_later()
    {
        var (d, laps) = Make();
        d.Process(P(0, 10));
        d.Process(P(0, 100));
        d.Process(P(1, 101.0f, lastLap: 0)); // increment, LastLap not yet updated
        Assert.Empty(laps);
        d.Process(P(1, 101.1f, lastLap: 100.5f, bestLap: 100.5f));

        var lap = Assert.Single(laps);
        Assert.Equal(1, lap.LapNumber);
        Assert.Equal(100.5, lap.LapTime, 3);
        Assert.Equal(530, lap.TrackOrdinal);
        Assert.Equal(1234, lap.CarOrdinal);
        Assert.True(lap.IsGameSessionBest);
    }

    [Fact]
    public void Records_lap_when_last_lap_updates_in_same_packet()
    {
        var (d, laps) = Make();
        d.Process(P(0, 50));
        d.Process(P(1, 90, lastLap: 89.9f));
        Assert.Equal(89.9, Assert.Single(laps).LapTime, 3);
    }

    [Fact]
    public void Does_not_duplicate_lap_on_subsequent_packets()
    {
        var (d, laps) = Make();
        d.Process(P(0, 50));
        d.Process(P(1, 90, lastLap: 89.9f));
        for (int i = 0; i < 100; i++) d.Process(P(1, 90 + i * 0.016f, lastLap: 89.9f));
        Assert.Single(laps);
    }

    [Fact]
    public void Consecutive_laps_are_all_recorded()
    {
        var (d, laps) = Make();
        d.Process(P(0, 1));
        d.Process(P(1, 90, lastLap: 90f, bestLap: 90f));
        d.Process(P(2, 178, lastLap: 88f, bestLap: 88f));
        d.Process(P(3, 270, lastLap: 92f, bestLap: 88f));
        Assert.Equal(new[] { 90.0, 88.0, 92.0 }, laps.Select(l => l.LapTime));
        Assert.False(laps[2].IsGameSessionBest);
    }

    [Fact]
    public void Faster_lap_the_game_does_not_take_as_best_is_invalid()
    {
        // Values from a real FM2023 capture: valid, cut (fastest, BestLap unchanged), valid.
        var (d, laps) = Make();
        d.Process(P(0, 4.3f));
        d.Process(P(1, 84.0f, lastLap: 79.693f, bestLap: 79.693f));
        d.Process(P(2, 144.7f, lastLap: 60.679f, bestLap: 79.693f));
        for (int i = 0; i < 30; i++) d.Process(P(2, 144.7f + i * 0.016f, lastLap: 60.679f, bestLap: 79.693f));
        d.Process(P(3, 212.3f, lastLap: 67.646f, bestLap: 67.646f));

        Assert.Equal(new[] { false, true, false }, laps.Select(l => l.IsInvalid));
        Assert.Equal(60.679, laps[1].LapTime, 3);
    }

    [Fact]
    public void Slower_lap_than_best_is_not_marked_invalid()
    {
        var (d, laps) = Make();
        d.Process(P(0, 1));
        d.Process(P(1, 90, lastLap: 88f, bestLap: 88f));
        d.Process(P(2, 180, lastLap: 90f, bestLap: 88f));
        Assert.All(laps, l => Assert.False(l.IsInvalid));
        Assert.Equal(2, laps.Count);
    }

    [Fact]
    public void Invalid_verdict_waits_for_a_late_best_lap_update()
    {
        var (d, laps) = Make();
        d.Process(P(0, 1));
        d.Process(P(1, 90, lastLap: 90f, bestLap: 90f));
        d.Process(P(2, 178, lastLap: 88f, bestLap: 90f)); // BestLap one packet behind
        Assert.Single(laps);
        d.Process(P(2, 178.02f, lastLap: 88f, bestLap: 88f));
        Assert.Equal(2, laps.Count);
        Assert.False(laps[1].IsInvalid);
        Assert.True(laps[1].IsGameSessionBest);
    }

    [Fact]
    public void Lap_is_not_judged_when_game_reports_no_best()
    {
        var (d, laps) = Make();
        d.Process(P(0, 1));
        d.Process(P(1, 90, lastLap: 90f)); // BestLap stays 0
        Assert.False(Assert.Single(laps).IsInvalid);
    }

    [Fact]
    public void Joining_mid_session_does_not_record_a_bogus_lap()
    {
        var (d, laps) = Make();
        d.Process(P(3, 300, lastLap: 95f)); // app started while on lap 3
        d.Process(P(3, 301, lastLap: 95f));
        Assert.Empty(laps);
    }

    [Fact]
    public void Lap_whose_time_never_arrives_is_dropped()
    {
        var (d, laps) = Make();
        d.Process(P(1, 100, lastLap: 95f));
        d.Process(P(2, 190, lastLap: 95f)); // increment but LastLap stays stale
        for (int i = 0; i < 40; i++) d.Process(P(2, 190 + i * 0.016f, lastLap: 95f));
        Assert.Empty(laps);
    }

    [Fact]
    public void Ignores_packets_when_race_is_off()
    {
        var (d, laps) = Make();
        d.Process(P(0, 50));
        d.Process(P(1, 90, lastLap: 89f, on: false));
        Assert.Empty(laps);
    }

    [Fact]
    public void Car_change_starts_a_new_session()
    {
        var (d, laps) = Make();
        var sessions = new List<string>();
        d.SessionStarted += (s, _, _) => sessions.Add(s);
        d.Process(P(0, 50, car: 1));
        d.Process(P(1, 90, lastLap: 89f, car: 1));
        d.Process(P(0, 1, car: 2));
        d.Process(P(1, 80, lastLap: 79f, car: 2));
        Assert.Equal(2, sessions.Count);
        Assert.Equal(new[] { 1, 2 }, laps.Select(l => l.CarOrdinal));
        Assert.NotEqual(laps[0].SessionId, laps[1].SessionId);
    }

    [Fact]
    public void Restart_starts_a_new_session()
    {
        var (d, laps) = Make();
        var sessions = 0;
        d.SessionStarted += (_, _, _) => sessions++;
        d.Process(P(0, 10));
        d.Process(P(2, 200, lastLap: 99f));
        d.Process(P(0, 0.5f)); // restart
        d.Process(P(1, 95, lastLap: 94.5f));
        Assert.Equal(2, sessions);
        Assert.Equal(94.5, laps.Last().LapTime, 3);
    }

    [Fact]
    public void Rewind_back_over_line_reports_same_lap_key_again()
    {
        var (d, laps) = Make();
        d.Process(P(0, 10));
        d.Process(P(1, 100, lastLap: 99f));
        d.Process(P(0, 98)); // rewind back before the line
        d.Process(P(1, 101, lastLap: 98.5f)); // cross again
        Assert.Equal(2, laps.Count);
        Assert.Equal(laps[0].SessionId, laps[1].SessionId);
        Assert.Equal(laps[0].LapNumber, laps[1].LapNumber); // store upserts this
        Assert.Equal(98.5, laps[1].LapTime, 3);
    }
}
