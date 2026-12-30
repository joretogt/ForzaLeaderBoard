using System.Globalization;
using ForzaLeaderBoard.Core.Telemetry;
using Microsoft.Data.Sqlite;

namespace ForzaLeaderBoard.Core.Data;

public sealed record StoredLap(
    long Id, string SessionId, int TrackOrdinal, int CarOrdinal, int CarClass, int CarPerformanceIndex,
    int DrivetrainType, int LapNumber, double LapTime, bool IsGameSessionBest, DateTimeOffset RecordedAt,
    bool IsInvalid = false, bool HasTelemetry = false)
{
    /// <summary>A lap as just saved: <paramref name="id"/> from <see cref="LeaderboardStore.SaveLap"/>.</summary>
    public static StoredLap From(LapRecord l, long id = 0) => new(id, l.SessionId, l.TrackOrdinal, l.CarOrdinal, l.CarClass,
        l.CarPerformanceIndex, l.DrivetrainType, l.LapNumber, l.LapTime, l.IsGameSessionBest, l.RecordedAt, l.IsInvalid,
        l.Telemetry != null);
}

/// <summary>Best lap for one (track, car) pair plus how many laps went into it.</summary>
public sealed record BestLap(StoredLap Lap, int LapCount);

public sealed record TrackSummary(int TrackOrdinal, int CarCount, int LapCount, double BestTime);
public sealed record CarSummary(int CarOrdinal, int TrackCount, int LapCount, DateTimeOffset LastDriven);

public sealed record TrackOverride(int Ordinal, string Venue, string Layout);
public sealed record CarOverride(int Ordinal, int? Year, string Make, string Model);

/// <summary>SQLite persistence for laps and user-entered names. Thread-safe (one connection per call).</summary>
public sealed class LeaderboardStore
{
    // The bare "id" in the EXISTS is the lap's: lap_telemetry has no id column. Works both on
    // the laps table and on a subquery over it.
    private const string LapColumns =
        "id, session_id, track, car, car_class, pi, drivetrain, lap_number, lap_time, session_best, recorded_at, invalid, " +
        "EXISTS(SELECT 1 FROM lap_telemetry WHERE lap_id = id)";

    private readonly string _connectionString;

    public LeaderboardStore(string databasePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString();
        Execute("""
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
                invalid       INTEGER NOT NULL DEFAULT 0,
                UNIQUE(session_id, lap_number)
            );
            CREATE INDEX IF NOT EXISTS ix_laps_track_car ON laps(track, car, lap_time);
            CREATE INDEX IF NOT EXISTS ix_laps_car ON laps(car);
            CREATE TABLE IF NOT EXISTS track_names (
                ordinal INTEGER PRIMARY KEY, venue TEXT NOT NULL, layout TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS car_names (
                ordinal INTEGER PRIMARY KEY, year INTEGER NULL, make TEXT NOT NULL, model TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS lap_telemetry (
                lap_id INTEGER PRIMARY KEY, data BLOB NOT NULL);
            """);

        // Databases created before invalid-lap detection: add the column (existing laps count as valid).
        if (!Query("SELECT name FROM pragma_table_info('laps')", r => r.GetString(0)).Contains("invalid"))
            Execute("ALTER TABLE laps ADD COLUMN invalid INTEGER NOT NULL DEFAULT 0");
    }

    // ───────────── Writes ─────────────

    /// <summary>
    /// Inserts a lap with its telemetry, or replaces it if the same session lap was re-driven
    /// after a rewind. Returns the lap's id.
    /// </summary>
    public long SaveLap(LapRecord lap)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        long id = Upsert(c, tx, lap);
        tx.Commit();
        return id;
    }

    /// <summary>Saves many laps in one transaction. Returns how many were new vs. already stored (and updated).</summary>
    public (int Added, int Existing) SaveLaps(IEnumerable<LapRecord> laps)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        int added = 0, existing = 0;
        foreach (var lap in laps)
        {
            using (var check = Command(c, tx, "SELECT 1 FROM laps WHERE session_id = $s AND lap_number = $n",
                       ("$s", lap.SessionId), ("$n", lap.LapNumber)))
            {
                if (check.ExecuteScalar() != null) existing++; else added++;
            }
            Upsert(c, tx, lap);
        }
        tx.Commit();
        return (added, existing);
    }

    private static long Upsert(SqliteConnection c, SqliteTransaction tx, LapRecord lap)
    {
        long id;
        using (var cmd = Command(c, tx, """
            INSERT INTO laps (session_id, track, car, car_class, pi, drivetrain, lap_number, lap_time, session_best, recorded_at, invalid)
            VALUES ($s, $t, $c, $cc, $pi, $dt, $n, $time, $best, $at, $inv)
            ON CONFLICT(session_id, lap_number) DO UPDATE SET
                lap_time = excluded.lap_time, session_best = excluded.session_best,
                pi = excluded.pi, car_class = excluded.car_class, recorded_at = excluded.recorded_at,
                invalid = excluded.invalid
            RETURNING id;
            """,
            ("$s", lap.SessionId), ("$t", lap.TrackOrdinal), ("$c", lap.CarOrdinal), ("$cc", lap.CarClass),
            ("$pi", lap.CarPerformanceIndex), ("$dt", lap.DrivetrainType), ("$n", lap.LapNumber),
            ("$time", lap.LapTime), ("$best", lap.IsGameSessionBest ? 1 : 0),
            ("$at", lap.RecordedAt.ToString("O", CultureInfo.InvariantCulture)), ("$inv", lap.IsInvalid ? 1 : 0)))
        {
            id = (long)cmd.ExecuteScalar()!;
        }

        // A re-driven lap replaces the old trace; one without a trace must not keep the old one.
        using var tel = lap.Telemetry != null
            ? Command(c, tx, "INSERT OR REPLACE INTO lap_telemetry (lap_id, data) VALUES ($id, $data)",
                ("$id", id), ("$data", lap.Telemetry.Serialize()))
            : Command(c, tx, "DELETE FROM lap_telemetry WHERE lap_id = $id", ("$id", id));
        tel.ExecuteNonQuery();
        return id;
    }

    public void DeleteLap(long id) => DeleteLaps([id]);

    /// <summary>Deletes laps and their telemetry in one transaction.</summary>
    public void DeleteLaps(IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0) return;
        using var c = Open();
        using var tx = c.BeginTransaction();
        foreach (var id in ids)
        {
            using var del = Command(c, tx, "DELETE FROM laps WHERE id = $id; DELETE FROM lap_telemetry WHERE lap_id = $id;", ("$id", id));
            del.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>
    /// Laps over the limit of <paramref name="keep"/> per car and track: the fastest valid lap
    /// always stays, then the newest of the others; the oldest go. Only the given pair when
    /// <paramref name="track"/>/<paramref name="car"/> are set, else every pair. keep &lt;= 0: no limit.
    /// </summary>
    public IReadOnlyList<long> LapsOverLimit(int keep, int? track = null, int? car = null)
    {
        if (keep <= 0) return [];
        var laps = track is { } t && car is { } cr
            ? Query("SELECT id, track, car, lap_time, invalid, recorded_at FROM laps WHERE track = $t AND car = $c",
                ReadPruneRow, ("$t", t), ("$c", cr))
            : Query("SELECT id, track, car, lap_time, invalid, recorded_at FROM laps", ReadPruneRow);

        var remove = new List<long>();
        foreach (var pair in laps.GroupBy(l => (l.Track, l.Car)))
        {
            if (pair.Count() <= keep) continue;
            var fastest = pair.Where(l => !l.Invalid).OrderBy(l => l.Time).ThenBy(l => l.At).FirstOrDefault();
            var kept = pair.Where(l => l != fastest).OrderByDescending(l => l.At).ThenByDescending(l => l.Id)
                .Take(fastest != null ? keep - 1 : keep).Select(l => l.Id).ToHashSet();
            if (fastest != null) kept.Add(fastest.Id);
            remove.AddRange(pair.Where(l => !kept.Contains(l.Id)).Select(l => l.Id));
        }
        return remove;
    }

    private sealed record PruneRow(long Id, int Track, int Car, double Time, bool Invalid, DateTimeOffset At);

    private static PruneRow ReadPruneRow(SqliteDataReader r) =>
        new(r.GetInt64(0), r.GetInt32(1), r.GetInt32(2), r.GetDouble(3), r.GetInt32(4) != 0, ParseDate(r.GetString(5)));

    public void SetTrackName(int ordinal, string venue, string layout) =>
        Execute("INSERT OR REPLACE INTO track_names (ordinal, venue, layout) VALUES ($o, $v, $l)",
            ("$o", ordinal), ("$v", venue), ("$l", layout));

    public void SetCarName(int ordinal, int? year, string make, string model) =>
        Execute("INSERT OR REPLACE INTO car_names (ordinal, year, make, model) VALUES ($o, $y, $m, $n)",
            ("$o", ordinal), ("$y", year), ("$m", make), ("$n", model));

    // ───────────── Reads ─────────────

    public IReadOnlyList<TrackSummary> GetTrackSummaries() =>
        Query("SELECT track, COUNT(DISTINCT car), COUNT(*), MIN(lap_time) FROM laps WHERE invalid = 0 GROUP BY track",
            r => new TrackSummary(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetDouble(3)));

    public IReadOnlyList<CarSummary> GetCarSummaries() =>
        Query("SELECT car, COUNT(DISTINCT track), COUNT(*), MAX(recorded_at) FROM laps WHERE invalid = 0 GROUP BY car",
            r => new CarSummary(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), ParseDate(r.GetString(3))));

    /// <summary>Best lap of every car on a track, optionally restricted to a PI band, fastest first.</summary>
    public IReadOnlyList<BestLap> GetBestByTrack(int track, int piMin = int.MinValue, int piMax = int.MaxValue) =>
        QueryBest("track", "car", track, piMin, piMax);

    /// <summary>Best lap of one car on every track it has driven, optionally restricted to a PI band.</summary>
    public IReadOnlyList<BestLap> GetBestByCar(int car, int piMin = int.MinValue, int piMax = int.MaxValue) =>
        QueryBest("car", "track", car, piMin, piMax);

    private IReadOnlyList<BestLap> QueryBest(string keyColumn, string partition, int key, int piMin, int piMax) =>
        Query($"""
            SELECT {LapColumns}, cnt FROM (
                SELECT *,
                       ROW_NUMBER() OVER (PARTITION BY {partition} ORDER BY lap_time, recorded_at) AS rn,
                       COUNT(*)     OVER (PARTITION BY {partition}) AS cnt
                FROM laps
                WHERE {keyColumn} = $key AND pi BETWEEN $piMin AND $piMax AND invalid = 0
            ) WHERE rn = 1
            ORDER BY lap_time
            """,
            r => new BestLap(ReadLap(r), r.GetInt32(13)),
            ("$key", key), ("$piMin", piMin), ("$piMax", piMax));

    /// <summary>Every lap for one track/car pair, fastest first.</summary>
    public IReadOnlyList<StoredLap> GetLaps(int track, int car) =>
        Query($"SELECT {LapColumns} FROM laps WHERE track = $t AND car = $c ORDER BY lap_time, recorded_at",
            ReadLap, ("$t", track), ("$c", car));

    public IReadOnlyList<StoredLap> GetAllLaps() =>
        Query($"SELECT {LapColumns} FROM laps ORDER BY recorded_at", ReadLap);

    /// <summary>Every lap on a track (any car) that has a telemetry trace, fastest first.</summary>
    public IReadOnlyList<StoredLap> GetLapsWithTelemetry(int track) =>
        Query($"SELECT {LapColumns} FROM laps WHERE track = $t AND id IN (SELECT lap_id FROM lap_telemetry) ORDER BY lap_time, recorded_at",
            ReadLap, ("$t", track));

    /// <summary>The telemetry trace of a lap, or null if it has none (or it can't be read).</summary>
    public LapTelemetry? GetTelemetry(long lapId)
    {
        using var c = Open();
        using var cmd = Command(c, null, "SELECT data FROM lap_telemetry WHERE lap_id = $id", ("$id", lapId));
        if (cmd.ExecuteScalar() is not byte[] data) return null;
        try { return LapTelemetry.Deserialize(data); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or FormatException) { return null; }
    }

    /// <summary>Fastest lap ever recorded for a track/car, or null.</summary>
    public double? GetPersonalBest(int track, int car)
    {
        using var c = Open();
        using var cmd = Command(c, null, "SELECT MIN(lap_time) FROM laps WHERE track = $t AND car = $c AND invalid = 0", ("$t", track), ("$c", car));
        return cmd.ExecuteScalar() is double d ? d : null;
    }

    public IReadOnlyList<TrackOverride> GetTrackOverrides() =>
        Query("SELECT ordinal, venue, layout FROM track_names",
            r => new TrackOverride(r.GetInt32(0), r.GetString(1), r.GetString(2)));

    public IReadOnlyList<CarOverride> GetCarOverrides() =>
        Query("SELECT ordinal, year, make, model FROM car_names",
            r => new CarOverride(r.GetInt32(0), r.IsDBNull(1) ? null : r.GetInt32(1), r.GetString(2), r.GetString(3)));

    // ───────────── Helpers ─────────────

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        return c;
    }

    private static SqliteCommand Command(SqliteConnection c, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] args)
    {
        var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private void Execute(string sql, params (string, object?)[] args)
    {
        using var c = Open();
        using var cmd = Command(c, null, sql, args);
        cmd.ExecuteNonQuery();
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params (string, object?)[] args)
    {
        using var c = Open();
        using var cmd = Command(c, null, sql, args);
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(read(r));
        return list;
    }

    private static StoredLap ReadLap(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4), r.GetInt32(5),
        r.GetInt32(6), r.GetInt32(7), r.GetDouble(8), r.GetInt32(9) != 0, ParseDate(r.GetString(10)), r.GetInt32(11) != 0,
        r.GetInt32(12) != 0);

    private static DateTimeOffset ParseDate(string s) =>
        DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
