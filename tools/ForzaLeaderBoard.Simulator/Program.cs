// Sends fake Forza Motorsport (2023) Data Out packets so the leaderboard can be
// tried without the game. The car drives a made-up circuit (straights, a hairpin,
// a chicane, sweepers) with braking, gears and steering, so lap compare has real-looking
// traces and a map to show.
//
//   dotnet run --project tools/ForzaLeaderBoard.Simulator -- [--port 5300] [--track 530]
//       [--car 2368] [--pi 700] [--laps 3] [--lap 30] [--speedup 4]
//
// --lap is the nominal lap time in seconds (the circuit is scaled to it; each lap and each
// corner varies a little), --speedup runs the clock faster than real time.

using System.Globalization;
using System.Net.Sockets;
using ForzaLeaderBoard.Core.Telemetry;

var opts = ParseArgs(args);
int port = opts.GetValueOrDefault("port", 5300);
int track = opts.GetValueOrDefault("track", 530);
int car = opts.GetValueOrDefault("car", 2368);
int pi = opts.GetValueOrDefault("pi", 700);
int laps = opts.GetValueOrDefault("laps", 3);
int lapSeconds = opts.GetValueOrDefault("lap", 30);
int speedup = Math.Max(1, opts.GetValueOrDefault("speedup", 4));

using var udp = new UdpClient();
udp.Connect("127.0.0.1", port);
var rng = new Random();

// Scale the circuit so a clean lap takes about --lap seconds.
var circuit = Circuit.Build(1, 1, rng);
circuit = Circuit.Build(lapSeconds / circuit.LapTime, 1, rng);

Console.WriteLine($"Sending to 127.0.0.1:{port} – track {track}, car {car}, PI {pi}, {laps} laps of ~{lapSeconds}s " +
                  $"({circuit.Length:0} m) at {speedup}x");

const float dt = 1f / 60f;
float raceTime = 0, last = 0, best = 0;
ushort lapNumber = 0;
int lateUpdate = -1; // LastLap arrives a packet after LapNumber, like the real game
float pendingLast = 0;

while (lapNumber < laps)
{
    // A new attempt: every corner a little faster or slower than ideal.
    var lap = Circuit.Build(circuit.Scale, 0.94 + rng.NextDouble() * 0.08, rng);
    double s = 0, lapTime = 0, prevV = lap.SpeedAt(0), accel = 0;
    while (true)
    {
        raceTime += dt;
        lapTime += dt;
        double v = lap.SpeedAt(s);
        s += v * dt;
        if (s >= lap.Length)
        {
            pendingLast = MathF.Round((float)lapTime, 3);
            lapNumber++;
            lateUpdate = 1;
            break;
        }
        if (lateUpdate-- == 0) Publish();

        var (x, z, curvature) = lap.At(s);
        // Smoothed: the speed profile is per metre, so raw differences jitter.
        accel += ((v - prevV) / dt - accel) * 0.15;
        prevV = v;
        Send(Packet((float)lapTime, (float)v, x, z, curvature, accel));
        Thread.Sleep(Math.Max(1, (int)(dt * 1000 / speedup)));
    }
}

// Let the final LastLap arrive, then go back to menus.
for (int i = 0; i < 5; i++)
{
    if (lateUpdate-- == 0) Publish();
    Send(new ForzaPacket(true, (uint)(raceTime * 1000), car, 4, pi, 1, 50f, 0, best, last, 0.016f * (i + 1), raceTime, lapNumber, 1, track));
    Thread.Sleep(16);
}
Send(new ForzaPacket(false, 0, car, 4, pi, 1, 0, 0, 0, 0, 0, 0, 0, 0, track));
Console.WriteLine("Done.");

void Publish()
{
    last = pendingLast;
    best = best == 0 ? last : Math.Min(best, last);
    Console.WriteLine($"  lap {lapNumber}: {last:0.000}s");
}

ForzaPacket Packet(float lapTime, float v, double x, double z, double curvature, double accel)
{
    int gear = Math.Clamp(1 + (int)(v / 13), 1, 6);
    double gearLow = (gear - 1) * 13, rpm = 3500 + (v - gearLow) / 13 * 4000;
    return new ForzaPacket(true, (uint)(raceTime * 1000), car, 4, pi, 1, v, raceTime * 50f,
        best, last, lapTime, raceTime, lapNumber, 1, track,
        PositionX: (float)x, PositionY: (float)(4 * Math.Sin(x / 150)), PositionZ: (float)z,
        EngineRpm: (float)rpm,
        AccelerationX: (float)(v * v * curvature), AccelerationZ: (float)accel,
        Throttle: (byte)(accel > -0.5 ? Math.Clamp(140 + accel * 25, 0, 255) : 0),
        Brake: (byte)(accel < -0.5 ? Math.Clamp(-accel * 20, 0, 255) : 0),
        Gear: (byte)gear,
        Steer: (sbyte)Math.Clamp(-curvature * 2500, -127, 127));
}

void Send(ForzaPacket p)
{
    var bytes = ForzaPacketWriter.WriteFm2023(p);
    udp.Send(bytes, bytes.Length);
}

static Dictionary<string, int> ParseArgs(string[] a)
{
    var d = new Dictionary<string, int>();
    for (int i = 0; i + 1 < a.Length; i += 2)
        if (a[i].StartsWith("--") && int.TryParse(a[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
            d[a[i][2..]] = v;
    return d;
}

/// <summary>A closed circuit sampled every metre, with a speed profile for a car on it.</summary>
sealed class Circuit
{
    private const double Grip = 14, Braking = 11, Accel = 5.5, TopSpeed = 75;


    private readonly List<(double X, double Z, double Curvature)> _points = [];
    private double[] _speed = [];

    public double Scale { get; private init; }
    public double Length => _points.Count - 1;
    public double LapTime { get; private set; }

    /// <summary>
    /// The centre line: a wobbly closed loop r(θ) (always closes on itself), resampled every metre.
    /// <paramref name="cornerSpeed"/> and a little noise per point make every attempt a bit different.
    /// </summary>
    public static Circuit Build(double scale, double cornerSpeed, Random rng)
    {
        var c = new Circuit { Scale = scale };
        const int steps = 20000;
        var raw = new List<(double X, double Z)>(steps + 1);
        for (int i = 0; i <= steps; i++)
        {
            double t = 2 * Math.PI * i / steps;
            double r = 400 * scale * (1 + 0.28 * Math.Sin(2 * t) + 0.12 * Math.Cos(3 * t + 0.5) + 0.06 * Math.Sin(7 * t));
            raw.Add((r * Math.Cos(t), r * Math.Sin(t)));
        }

        // Resample to 1 m steps along the line.
        var pts = new List<(double X, double Z)> { raw[0] };
        double carry = 0;
        for (int i = 1; i < raw.Count; i++)
        {
            double dx = raw[i].X - raw[i - 1].X, dz = raw[i].Z - raw[i - 1].Z, len = Math.Sqrt(dx * dx + dz * dz);
            double pos = 1 - carry;
            while (pos <= len)
            {
                pts.Add((raw[i - 1].X + dx * pos / len, raw[i - 1].Z + dz * pos / len));
                pos += 1;
            }
            carry = len - (pos - 1);
        }
        pts.Add(raw[0]);

        double wobble = 0.97 + rng.NextDouble() * 0.06;
        for (int i = 0; i < pts.Count; i++)
        {
            var a = pts[(i - 1 + pts.Count - 1) % (pts.Count - 1)];
            var b = pts[i];
            var d = pts[(i + 1) % (pts.Count - 1)];
            // Signed curvature from the turn between the two neighbouring steps.
            double h1 = Math.Atan2(b.X - a.X, b.Z - a.Z), h2 = Math.Atan2(d.X - b.X, d.Z - b.Z);
            double turn = Math.IEEERemainder(h2 - h1, 2 * Math.PI) / 2;
            c._points.Add((b.X, b.Z, turn));
        }
        c._grip = Grip * cornerSpeed * wobble;
        c.Profile();
        return c;
    }

    private double _grip = Grip;

    /// <summary>Corner speed limits, then braking backwards and accelerating forwards.</summary>
    private void Profile()
    {
        int n = _points.Count;
        var v = new double[n];
        for (int i = 0; i < n; i++)
        {
            double k = Math.Abs(_points[i].Curvature);
            v[i] = k > 1e-6 ? Math.Min(TopSpeed, Math.Sqrt(_grip / k)) : TopSpeed;
        }
        for (int pass = 0; pass < 2; pass++) // closed loop: go round twice
        {
            for (int i = n - 2; i >= 0; i--) v[i] = Math.Min(v[i], Math.Sqrt(v[i + 1] * v[i + 1] + 2 * Braking));
            v[n - 1] = Math.Min(v[n - 1], v[0]);
            for (int i = 1; i < n; i++) v[i] = Math.Min(v[i], Math.Sqrt(v[i - 1] * v[i - 1] + 2 * Accel));
            v[0] = Math.Min(v[0], v[n - 1]);
        }
        _speed = v;
        LapTime = v.Skip(1).Sum(s => 1 / s);
    }

    public double SpeedAt(double s)
    {
        int i = Math.Clamp((int)s, 0, _speed.Length - 2);
        double f = Math.Clamp(s - i, 0, 1);
        return _speed[i] + (_speed[i + 1] - _speed[i]) * f;
    }

    public (double X, double Z, double Curvature) At(double s)
    {
        int i = Math.Clamp((int)s, 0, _points.Count - 2);
        double f = s - i;
        var (x0, z0, k) = _points[i];
        var (x1, z1, _) = _points[i + 1];
        return (x0 + (x1 - x0) * f, z0 + (z1 - z0) * f, k);
    }
}
