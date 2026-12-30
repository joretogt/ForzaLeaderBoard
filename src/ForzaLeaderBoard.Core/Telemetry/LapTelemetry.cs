using System.IO.Compression;

namespace ForzaLeaderBoard.Core.Telemetry;

/// <summary>One telemetry packet reduced to what a lap trace keeps.</summary>
public readonly record struct TelemetrySample(
    float Time, float X, float Y, float Z, float Speed, float Rpm, float LatAccel, float LonAccel,
    byte Throttle, byte Brake, byte Clutch, byte HandBrake, byte Gear, sbyte Steer)
{
    public static TelemetrySample From(in ForzaPacket p) => new(
        p.CurrentLap, p.PositionX, p.PositionY, p.PositionZ, p.Speed, p.EngineRpm, p.AccelerationX, p.AccelerationZ,
        p.Throttle, p.Brake, p.Clutch, p.HandBrake, p.Gear, p.Steer);
}

/// <summary>A value that can be read from a lap trace and drawn as a chart.</summary>
public sealed record TelemetryChannel(string Key, string Name, string Unit, Func<LapTelemetry, int, double> Read,
    double? Min = null, double? Max = null, string Format = "0")
{
    public static readonly TelemetryChannel Speed = new("speed", "Speed", "km/h", (l, i) => l.Speed[i] * 3.6, Min: 0);
    public static readonly TelemetryChannel Throttle = new("throttle", "Throttle", "%", (l, i) => l.Throttle[i] / 2.55, 0, 100);
    public static readonly TelemetryChannel Brake = new("brake", "Brake", "%", (l, i) => l.Brake[i] / 2.55, 0, 100);
    public static readonly TelemetryChannel Gear = new("gear", "Gear", "", (l, i) => l.GearAt(i), Min: 0);
    public static readonly TelemetryChannel Rpm = new("rpm", "RPM", "rpm", (l, i) => l.Rpm[i], Min: 0);
    public static readonly TelemetryChannel Steer = new("steer", "Steering", "%", (l, i) => l.Steer[i] / 1.27, -100, 100);
    public static readonly TelemetryChannel LatG = new("latg", "Lateral G", "g", (l, i) => l.LatAccel[i] / 9.81, Format: "0.00");
    public static readonly TelemetryChannel LonG = new("long", "Longitudinal G", "g", (l, i) => l.LonAccel[i] / 9.81, Format: "0.00");
    public static readonly TelemetryChannel Elevation = new("elev", "Elevation", "m", (l, i) => l.Y[i], Format: "0.0");
    public static readonly TelemetryChannel Clutch = new("clutch", "Clutch", "%", (l, i) => l.Clutch[i] / 2.55, 0, 100);
    public static readonly TelemetryChannel HandBrake = new("handbrake", "Handbrake", "%", (l, i) => l.HandBrake[i] / 2.55, 0, 100);

    public static IReadOnlyList<TelemetryChannel> All { get; } =
        [Speed, Throttle, Brake, Gear, Rpm, Steer, LatG, LonG, Elevation, Clutch, HandBrake];
}

/// <summary>
/// The trace of one lap: one sample per telemetry packet (~60 Hz), in columns.
/// <see cref="Distance"/> is derived, the path length from the start line in metres.
/// </summary>
public sealed class LapTelemetry
{
    private const byte FormatVersion = 1;

    public int Count { get; }
    public float[] Time { get; }
    public float[] X { get; }
    public float[] Y { get; }
    public float[] Z { get; }
    /// <summary>m/s.</summary>
    public float[] Speed { get; }
    public float[] Rpm { get; }
    /// <summary>m/s², car-local: positive = to the right / forward.</summary>
    public float[] LatAccel { get; }
    public float[] LonAccel { get; }
    public byte[] Throttle { get; }
    public byte[] Brake { get; }
    public byte[] Clutch { get; }
    public byte[] HandBrake { get; }
    public byte[] Gear { get; }
    public sbyte[] Steer { get; }

    /// <summary>Metres from the start of the lap, never decreasing.</summary>
    public double[] Distance { get; }
    public double Length => Count > 0 ? Distance[^1] : 0;
    public double Duration => Count > 0 ? Time[^1] : 0;

    private LapTelemetry(int count)
    {
        Count = count;
        Time = new float[count]; X = new float[count]; Y = new float[count]; Z = new float[count];
        Speed = new float[count]; Rpm = new float[count]; LatAccel = new float[count]; LonAccel = new float[count];
        Throttle = new byte[count]; Brake = new byte[count]; Clutch = new byte[count]; HandBrake = new byte[count];
        Gear = new byte[count]; Steer = new sbyte[count];
        Distance = new double[count];
    }

    public static LapTelemetry FromSamples(IReadOnlyList<TelemetrySample> samples)
    {
        var t = new LapTelemetry(samples.Count);
        for (int i = 0; i < samples.Count; i++)
        {
            var s = samples[i];
            t.Time[i] = s.Time; t.X[i] = s.X; t.Y[i] = s.Y; t.Z[i] = s.Z;
            t.Speed[i] = s.Speed; t.Rpm[i] = s.Rpm; t.LatAccel[i] = s.LatAccel; t.LonAccel[i] = s.LonAccel;
            t.Throttle[i] = s.Throttle; t.Brake[i] = s.Brake; t.Clutch[i] = s.Clutch; t.HandBrake[i] = s.HandBrake;
            t.Gear[i] = s.Gear; t.Steer[i] = s.Steer;
        }
        t.ComputeDistance();
        return t;
    }

    /// <summary>
    /// Path length along the recorded positions. If the packets carry no positions
    /// (all zero), integrate speed over time instead.
    /// </summary>
    private void ComputeDistance()
    {
        if (Count == 0) return;
        double byPosition = 0;
        for (int i = 1; i < Count; i++) byPosition += Step(i);
        bool usePosition = byPosition > 10;

        Distance[0] = 0;
        for (int i = 1; i < Count; i++)
        {
            double ds = usePosition ? Step(i) : Math.Max(0, Time[i] - Time[i - 1]) * (Speed[i] + Speed[i - 1]) / 2;
            Distance[i] = Distance[i - 1] + ds;
        }

        double Step(int i)
        {
            double dx = X[i] - X[i - 1], dy = Y[i] - Y[i - 1], dz = Z[i] - Z[i - 1];
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
    }

    /// <summary>Raw gear value the game sends while the gearbox is between gears (for ~0.2 s per shift).</summary>
    public const byte ShiftingGear = 11;

    /// <summary>
    /// The gear at a sample, with the "between gears" value replaced by the gear before the
    /// shift (or after it, at the very start of the lap), so a shift reads 3 → 2, not 3 → 11 → 2.
    /// </summary>
    public int GearAt(int i)
    {
        if (Gear[i] != ShiftingGear) return Gear[i];
        for (int j = i - 1; j >= 0 && j >= i - 600; j--) if (Gear[j] != ShiftingGear) return Gear[j];
        for (int j = i + 1; j < Count && j <= i + 600; j++) if (Gear[j] != ShiftingGear) return Gear[j];
        return 0;
    }

    public bool HasPositions
    {
        get
        {
            for (int i = 0; i < Count; i++)
                if (X[i] != 0 || Z[i] != 0) return true;
            return false;
        }
    }

    // ───────────── Lookup / interpolation ─────────────

    /// <summary>Fractional sample index at lap time <paramref name="t"/> (clamped to the lap).</summary>
    public double IndexAtTime(double t) => FractionalIndex(Time, t);

    /// <summary>Fractional sample index at <paramref name="d"/> metres into the lap (clamped).</summary>
    public double IndexAtDistance(double d) => FractionalIndex(Distance, d);

    /// <summary>Channel value at a fractional index (linear between samples; gear and other steps snap).</summary>
    public double Value(TelemetryChannel channel, double index)
    {
        if (Count == 0) return 0;
        index = Math.Clamp(index, 0, Count - 1);
        int i = (int)index;
        double f = index - i;
        if (i >= Count - 1 || f == 0 || channel == TelemetryChannel.Gear) return channel.Read(this, f >= 0.5 && i < Count - 1 ? i + 1 : i);
        return channel.Read(this, i) * (1 - f) + channel.Read(this, i + 1) * f;
    }

    public double TimeAt(double index) => Lerp(Time, index);
    public double DistanceAt(double index) => Lerp(Distance, index);
    public (double X, double Z) PositionAt(double index) => (Lerp(X, index), Lerp(Z, index));

    private double Lerp(float[] a, double index)
    {
        if (Count == 0) return 0;
        index = Math.Clamp(index, 0, Count - 1);
        int i = (int)index;
        if (i >= Count - 1) return a[Count - 1];
        double f = index - i;
        return a[i] * (1 - f) + a[i + 1] * f;
    }

    private double Lerp(double[] a, double index)
    {
        if (Count == 0) return 0;
        index = Math.Clamp(index, 0, Count - 1);
        int i = (int)index;
        if (i >= Count - 1) return a[Count - 1];
        double f = index - i;
        return a[i] * (1 - f) + a[i + 1] * f;
    }

    private double FractionalIndex(float[] a, double v) => FractionalIndex(i => a[i], v);
    private double FractionalIndex(double[] a, double v) => FractionalIndex(i => a[i], v);

    /// <summary>Binary search on a non-decreasing column.</summary>
    private double FractionalIndex(Func<int, double> at, double v)
    {
        if (Count == 0) return 0;
        if (v <= at(0)) return 0;
        if (v >= at(Count - 1)) return Count - 1;
        int lo = 0, hi = Count - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >> 1;
            if (at(mid) <= v) lo = mid; else hi = mid;
        }
        double a = at(lo), b = at(hi);
        return b > a ? lo + (v - a) / (b - a) : lo;
    }

    // ───────────── Storage ─────────────

    /// <summary>Float columns and the resolution they are stored at (value × scale, rounded).</summary>
    private (float[] Column, float Scale)[] FloatColumns() =>
    [
        (Time, 1000),     // ms
        (X, 100), (Y, 100), (Z, 100), // cm
        (Speed, 100),     // cm/s
        (Rpm, 1),
        (LatAccel, 100), (LonAccel, 100), // cm/s²
    ];

    /// <summary>
    /// Compressed binary form for the database, roughly 30–50 KB per minute of driving.
    /// Column by column, each value quantised and stored as the difference to the previous
    /// one: neighbouring samples are close, so the numbers are small and compress well.
    /// </summary>
    public byte[] Serialize()
    {
        using var ms = new MemoryStream();
        ms.WriteByte(FormatVersion);
        using (var z = new BrotliStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        using (var w = new BinaryWriter(z))
        {
            w.Write(Count);
            foreach (var (col, scale) in FloatColumns())
            {
                long prev = 0;
                foreach (var v in col)
                {
                    long q = (long)Math.Round((double)v * scale);
                    long d = q - prev;
                    w.Write7BitEncodedInt64((d << 1) ^ (d >> 63)); // zigzag: small negatives stay small
                    prev = q;
                }
            }
            foreach (var col in new[] { Throttle, Brake, Clutch, HandBrake, Gear }) w.Write(col);
            foreach (var v in Steer) w.Write(v);
        }
        return ms.ToArray();
    }

    public static LapTelemetry Deserialize(byte[] data)
    {
        if (data.Length < 1 || data[0] != FormatVersion)
            throw new InvalidDataException($"Unknown telemetry format {(data.Length > 0 ? data[0] : -1)}.");
        using var z = new BrotliStream(new MemoryStream(data, 1, data.Length - 1), CompressionMode.Decompress);
        using var r = new BinaryReader(z);
        int count = r.ReadInt32();
        if (count is < 0 or > 10_000_000) throw new InvalidDataException("Corrupt telemetry.");
        var t = new LapTelemetry(count);
        foreach (var (col, scale) in t.FloatColumns())
        {
            long prev = 0;
            for (int i = 0; i < count; i++)
            {
                long zz = r.Read7BitEncodedInt64();
                prev += (zz >>> 1) ^ -(zz & 1);
                col[i] = (float)(prev / (double)scale);
            }
        }
        foreach (var col in new[] { t.Throttle, t.Brake, t.Clutch, t.HandBrake, t.Gear })
        {
            var bytes = r.ReadBytes(count);
            if (bytes.Length < count) throw new EndOfStreamException("Truncated telemetry.");
            bytes.CopyTo(col, 0);
        }
        for (int i = 0; i < count; i++) t.Steer[i] = r.ReadSByte();
        t.ComputeDistance();
        return t;
    }
}
