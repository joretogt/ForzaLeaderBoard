using System.Globalization;
using ForzaLeaderBoard.Core.Telemetry;
using Microsoft.Data.Sqlite;

namespace ForzaLeaderBoard.Core.Data;

public sealed record StoredLap(
    long Id, string SessionId, int TrackOrdinal, int CarOrdinal, int CarClass, int CarPerformanceIndex,
    int DrivetrainType, int LapNumber, double LapTime, bool IsGameSessionBest, DateTimeOffset RecordedAt);

/// <summary>Best lap for one (track, car) pair plus how many laps went into it.</summary>
public sealed record BestLap(StoredLap Lap, int LapCount);

public sealed record TrackSummary(int TrackOrdinal, int CarCount, int LapCount, double BestTime);
public sealed record CarSummary(int CarOrdinal, int TrackCount, int LapCount, DateTimeOffset LastDriven);

public sealed record TrackOverride(int Ordinal, string Venue, string Layout);
public sealed record CarOverride(int Ordinal, int? Year, string Make, string Model);

/// <summary>SQLite persistence for laps and user-entered names. Thread-safe (one connection per call).</summary>
public sealed class LeaderboardStore
{
    private readonly string _connectionString;

    public LeaderboardStore(string databasePath)
    {
        DatabasePath = databasePath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString();
        Migrate();
    }

    public string DatabasePath { get; }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        return c;
    }

    private void Migrate()
    {
        using var c = Open();
        Exec(c, """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS laps (
                id            INTEGER PRIMARY KEY AUTOINCREMENT,
                session_id    TEXT    NOT NULL,
                track         INTEGER NOT NULL,
                car           INTEGER NOT NULL,
                car_class     INTEGER NOT NULL,
                pi            INTEGER NOT NULL,
                drivetrain    INTEGER NOT NULL,
                lap_number    INTEGER NOT NULL,
                lap_time      REAL    NOT NULL,
                session_best  INTEGER NOT NULL,
                recorded_at   TEXT    NOT NULL,
                UNIQUE(session_id, lap_number)
            );
            CREATE INDEX IF NOT EXISTS ix_laps_track_car ON laps(track, car, lap_time);
            CREATE INDEX IF NOT EXISTS ix_laps_car ON laps(car);
            CREATE TABLE IF NOT EXISTS track_names (
                ordinal INTEGER PRIMARY KEY, venue TEXT NOT NULL, layout TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS car_names (
                ordinal INTEGER PRIMARY KEY, year INTEGER NULL, make TEXT NOT NULL, model TEXT NOT NULL);
            """);
    }

    /// <summary>Inserts a lap, or replaces it if the same session lap was re-driven after a rewind.</summary>
    public void SaveLap(LapRecord lap)
    {
        using var c = Open();
        Upsert(c, null, lap);
    }

    /// <summary>Saves many laps in one transaction. Returns how many were new vs. already stored (and updated).</summary>
    public (int Added, int Existing) SaveLaps(IEnumerable<LapRecord> laps)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        int added = 0, existing = 0;
        foreach (var lap in laps)
        {
            using (var check = c.CreateCommand())
            {
                check.Transaction = tx;
                check.CommandText = "SELECT 1 FROM laps WHERE session_id = $s AND lap_number = $n";
                check.Parameters.AddWithValue("$s", lap.SessionId);
                check.Parameters.AddWithValue("$n", lap.LapNumber);
                if (check.ExecuteScalar() != null) existing++; else added++;
            }
            Upsert(c, tx, lap);
        }
        tx.Commit();
        return (added, existing);
    }

    private static void Upsert(SqliteConnection c, SqliteTransaction? tx, LapRecord lap)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO laps (session_id, track, car, car_class, pi, drivetrain, lap_number, lap_time, session_best, recorded_at)
            VALUES ($s, $t, $c, $cc, $pi, $dt, $n, $time, $best, $at)
            ON CONFLICT(session_id, lap_number) DO UPDATE SET
                lap_time = excluded.lap_time, session_best = excluded.session_best,
                pi = excluded.pi, car_class = excluded.car_class, recorded_at = excluded.recorded_at;
            """;
        cmd.Parameters.AddWithValue("$s", lap.SessionId);
        cmd.Parameters.AddWithValue("$t", lap.TrackOrdinal);
        cmd.Parameters.AddWithValue("$c", lap.CarOrdinal);
        cmd.Parameters.AddWithValue("$cc", lap.CarClass);
        cmd.Parameters.AddWithValue("$pi", lap.CarPerformanceIndex);
        cmd.Parameters.AddWithValue("$dt", lap.DrivetrainType);
        cmd.Parameters.AddWithValue("$n", lap.LapNumber);
        cmd.Parameters.AddWithValue("$time", lap.LapTime);
        cmd.Parameters.AddWithValue("$best", lap.IsGameSessionBest ? 1 : 0);
        cmd.Parameters.AddWithValue("$at", lap.RecordedAt.ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }

    public void DeleteLap(long id)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM laps WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<TrackSummary> GetTrackSummaries()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT track, COUNT(DISTINCT car), COUNT(*), MIN(lap_time) FROM laps GROUP BY track";
        var list = new List<TrackSummary>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new TrackSummary(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetDouble(3)));
        return list;
    }

    public IReadOnlyList<CarSummary> GetCarSummaries()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT car, COUNT(DISTINCT track), COUNT(*), MAX(recorded_at) FROM laps GROUP BY car";
        var list = new List<CarSummary>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new CarSummary(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), ParseDate(r.GetString(3))));
        return list;
    }

    /// <summary>Best lap of every car on a track, optionally restricted to a PI band, fastest first.</summary>
    public IReadOnlyList<BestLap> GetBestByTrack(int track, int piMin = int.MinValue, int piMax = int.MaxValue) =>
        QueryBest("track = $key", "car", track, piMin, piMax);

    /// <summary>Best lap of one car on every track it has driven, optionally restricted to a PI band.</summary>
    public IReadOnlyList<BestLap> GetBestByCar(int car, int piMin = int.MinValue, int piMax = int.MaxValue) =>
        QueryBest("car = $key", "track", car, piMin, piMax);

    private IReadOnlyList<BestLap> QueryBest(string where, string partition, int key, int piMin, int piMax)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"""
            SELECT {LapColumns}, cnt FROM (
                SELECT *,
                       ROW_NUMBER() OVER (PARTITION BY {partition} ORDER BY lap_time, recorded_at) AS rn,
                       COUNT(*)     OVER (PARTITION BY {partition}) AS cnt
                FROM laps
                WHERE {where} AND pi BETWEEN $piMin AND $piMax
            ) WHERE rn = 1
            ORDER BY lap_time
            """;
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$piMin", piMin);
        cmd.Parameters.AddWithValue("$piMax", piMax);
        var list = new List<BestLap>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new BestLap(ReadLap(r), r.GetInt32(11)));
        return list;
    }

    /// <summary>Every lap for one track/car pair, fastest first.</summary>
    public IReadOnlyList<StoredLap> GetLaps(int track, int car)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT {LapColumns} FROM laps WHERE track = $t AND car = $c ORDER BY lap_time, recorded_at";
        cmd.Parameters.AddWithValue("$t", track);
        cmd.Parameters.AddWithValue("$c", car);
        var list = new List<StoredLap>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(ReadLap(r));
        return list;
    }

    public IReadOnlyList<StoredLap> GetAllLaps()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT {LapColumns} FROM laps ORDER BY recorded_at";
        var list = new List<StoredLap>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(ReadLap(r));
        return list;
    }

    /// <summary>Fastest lap ever recorded for a track/car, or null.</summary>
    public double? GetPersonalBest(int track, int car)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT MIN(lap_time) FROM laps WHERE track = $t AND car = $c";
        cmd.Parameters.AddWithValue("$t", track);
        cmd.Parameters.AddWithValue("$c", car);
        return cmd.ExecuteScalar() is double d ? d : null;
    }

    public void SetTrackName(int ordinal, string venue, string layout)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO track_names (ordinal, venue, layout) VALUES ($o, $v, $l)";
        cmd.Parameters.AddWithValue("$o", ordinal);
        cmd.Parameters.AddWithValue("$v", venue);
        cmd.Parameters.AddWithValue("$l", layout);
        cmd.ExecuteNonQuery();
    }

    public void SetCarName(int ordinal, int? year, string make, string model)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO car_names (ordinal, year, make, model) VALUES ($o, $y, $m, $n)";
        cmd.Parameters.AddWithValue("$o", ordinal);
        cmd.Parameters.AddWithValue("$y", (object?)year ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$m", make);
        cmd.Parameters.AddWithValue("$n", model);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<TrackOverride> GetTrackOverrides()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT ordinal, venue, layout FROM track_names";
        var list = new List<TrackOverride>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(new TrackOverride(r.GetInt32(0), r.GetString(1), r.GetString(2)));
        return list;
    }

    public IReadOnlyList<CarOverride> GetCarOverrides()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT ordinal, year, make, model FROM car_names";
        var list = new List<CarOverride>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new CarOverride(r.GetInt32(0), r.IsDBNull(1) ? null : r.GetInt32(1), r.GetString(2), r.GetString(3)));
        return list;
    }

    private const string LapColumns =
        "id, session_id, track, car, car_class, pi, drivetrain, lap_number, lap_time, session_best, recorded_at";

    private static StoredLap ReadLap(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4), r.GetInt32(5),
        r.GetInt32(6), r.GetInt32(7), r.GetDouble(8), r.GetInt32(9) != 0, ParseDate(r.GetString(10)));

    private static DateTimeOffset ParseDate(string s) =>
        DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static void Exec(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
