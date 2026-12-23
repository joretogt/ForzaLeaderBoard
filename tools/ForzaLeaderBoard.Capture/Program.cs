// Records raw Forza Data Out packets to investigate what the telemetry shows for
// valid vs. invalidated laps.
//
//   dotnet run --project tools/ForzaLeaderBoard.Capture -- [--port 5301] [--out <folder>]
//   dotnet run --project tools/ForzaLeaderBoard.Capture -- --from <capture.bin>   (re-analyse a capture)
//
// Live mode writes capture-<time>.bin (raw packets) and capture-<time>.csv (every field decoded)
// and prints a summary at each lap boundary. Stop with Ctrl+C.
// Tip: keep the leaderboard running and enable "Forward packets" to 127.0.0.1:5301 in its Settings.

using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ForzaLeaderBoard.Core.Telemetry;

var ci = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = ci; // "7.817", not "7,817", whatever the PC's regional settings
var opt = ParseArgs(args);
var analyzer = new LapAnalyzer();

if (opt.TryGetValue("from", out var replayPath))
{
    using var csvOut = CreateCsv(Path.ChangeExtension(replayPath, ".csv"));
    foreach (var (ms, data) in ReadCapture(replayPath)) Handle(ms, data, null, csvOut);
    analyzer.Finish();
    Console.WriteLine($"\nCSV written to {Path.ChangeExtension(replayPath, ".csv")}");
    return;
}

int port = int.Parse(opt.GetValueOrDefault("port", "5301"), ci);
var outDir = Directory.CreateDirectory(opt.GetValueOrDefault("out", Directory.GetCurrentDirectory())).FullName;
var stem = Path.Combine(outDir, $"capture-{DateTime.Now:yyyyMMdd_HHmmss}");

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, port));
using var bin = new BinaryWriter(File.Create(stem + ".bin"));
using var csv = CreateCsv(stem + ".csv");
Console.WriteLine($"Listening on UDP {port}. Writing {stem}.bin/.csv - Ctrl+C to stop.\n");

long count = 0;
while (!cts.IsCancellationRequested)
{
    byte[] data;
    try { data = (await udp.ReceiveAsync(cts.Token)).Buffer; }
    catch (OperationCanceledException) { break; }
    catch (SocketException) { continue; }
    Handle(DateTimeOffset.Now.ToUnixTimeMilliseconds(), data, bin, csv);
    if (++count % 60 == 0) { bin.Flush(); csv.Flush(); } // ~1 s: little is lost if the window is just closed
}
analyzer.Finish();
Console.WriteLine($"\n{count} packets saved to {stem}.bin and {stem}.csv");

void Handle(long ms, byte[] data, BinaryWriter? raw, StreamWriter csvOut)
{
    raw?.Write(ms);
    raw?.Write(data.Length);
    raw?.Write(data);
    csvOut.WriteLine(Fields.CsvRow(ms, data));
    analyzer.Process(ms, data);
}

static StreamWriter CreateCsv(string path)
{
    var w = new StreamWriter(path, false, new UTF8Encoding(false));
    w.WriteLine(Fields.CsvHeader);
    return w;
}

static IEnumerable<(long Ms, byte[] Data)> ReadCapture(string path)
{
    using var r = new BinaryReader(File.OpenRead(path));
    while (r.BaseStream.Length - r.BaseStream.Position >= 12)
    {
        long ms = r.ReadInt64();
        int len = r.ReadInt32();
        var data = r.ReadBytes(len);
        if (data.Length < len) yield break; // last record cut off (capture window was closed)
        yield return (ms, data);
    }
}

static Dictionary<string, string> ParseArgs(string[] a)
{
    var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (int i = 0; i + 1 < a.Length; i += 2)
        if (a[i].StartsWith("--")) d[a[i][2..]] = a[i + 1];
    return d;
}

/// <summary>Prints what happens around each lap boundary, plus per-lap rumble/off-track counters.</summary>
sealed class LapAnalyzer
{
    private const int SettlePackets = 30; // same window as LapDetector
    private bool _started, _raceOn;
    private int _lap, _settle = -1, _lapPackets, _rumblePackets, _puddlePackets, _warnings;
    private float _best, _last, _lastBeforeLine, _bestBeforeLine, _maxSurfaceRumble;

    public void Process(long ms, byte[] data)
    {
        if (data.Length > ForzaPacketParser.Fm2023DashLength && _warnings++ < 3)
            Say(ms, $"!! {data.Length}-byte packet: {data.Length - ForzaPacketParser.Fm2023DashLength} bytes beyond the documented layout");
        if (!ForzaPacketParser.TryParse(data, out var p, out var fmt))
        {
            if (_warnings++ < 3) Say(ms, $"!! unsupported packet ({fmt}, {data.Length} bytes)");
            return;
        }

        if (p.IsRaceOn != _raceOn) Say(ms, p.IsRaceOn ? "race ON" : "race OFF (menu / pause)");
        _raceOn = p.IsRaceOn;
        if (!p.IsRaceOn) return;

        if (!_started)
        {
            _started = true;
            (_lap, _best, _last) = (p.LapNumber, p.BestLap, p.LastLap);
            Say(ms, $"start: track {p.TrackOrdinal}, car {p.CarOrdinal}, PI {p.CarPerformanceIndex}, lap {p.LapNumber}, best {T(p.BestLap)}, last {T(p.LastLap)}");
        }

        // Per-lap counters that may hint at track cuts: rumble strips (s32 at 116..128),
        // puddles (f32 at 132..144), surface rumble (f32 at 148..160), one value per wheel.
        _lapPackets++;
        if (Enumerable.Range(0, 4).Any(i => I32(data, 116 + i * 4) != 0)) _rumblePackets++;
        if (Enumerable.Range(0, 4).Any(i => F32(data, 132 + i * 4) > 0)) _puddlePackets++;
        _maxSurfaceRumble = Math.Max(_maxSurfaceRumble, Enumerable.Range(0, 4).Max(i => F32(data, 148 + i * 4)));

        // The game's LapNumber counts completed laps, so 0 -> 1 means "lap 1 finished" (HUD shows lap = LapNumber + 1).
        if (p.LapNumber > _lap)
        {
            Say(ms, $"---- lap {p.LapNumber} finished at race time {p.CurrentRaceTime:0.000}s " +
                    $"(LapNumber {_lap} -> {p.LapNumber}; {_lapPackets} packets, {_rumblePackets} with a wheel on a rumble strip, " +
                    $"{_puddlePackets} in a puddle, max surface rumble {_maxSurfaceRumble:0.00})");
            _lapPackets = _rumblePackets = _puddlePackets = 0;
            _maxSurfaceRumble = 0;
            (_lastBeforeLine, _bestBeforeLine, _settle) = (_last, _best, 0);
        }
        else if (p.LapNumber < _lap)
        {
            Say(ms, $"<< LapNumber went back {_lap} -> {p.LapNumber} (rewind / restart)");
        }

        if (_settle >= 0 && (p.LastLap != _lastBeforeLine || ++_settle >= SettlePackets))
        {
            string lastNote = p.LastLap != _lastBeforeLine ? "updated" : $"NOT updated within {SettlePackets} packets";
            string bestNote = p.BestLap != _bestBeforeLine ? "UPDATED" : "unchanged";
            Say(ms, $"     lap {p.LapNumber} result: LastLap {T(p.LastLap)} ({lastNote}), BestLap {T(p.BestLap)} ({bestNote}, was {T(_bestBeforeLine)}), CurrentLap {T(p.CurrentLap)}");
            _settle = -1;
        }
        else if (_settle < 0)
        {
            if (p.BestLap != _best) Say(ms, $"     BestLap changed mid-lap: {T(_best)} -> {T(p.BestLap)}");
            if (p.LastLap != _last) Say(ms, $"     LastLap changed mid-lap: {T(_last)} -> {T(p.LastLap)}");
        }

        (_lap, _best, _last) = (p.LapNumber, p.BestLap, p.LastLap);
    }

    public void Finish()
    {
        if (_lapPackets > 0)
            Console.WriteLine($"(lap {_lap + 1} unfinished: {_lapPackets} packets, {_rumblePackets} on rumble strips, max surface rumble {_maxSurfaceRumble:0.00})");
    }

    private static void Say(long ms, string text) =>
        Console.WriteLine($"{DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime():HH:mm:ss.fff}  {text}");

    /// <summary>Seconds as m:ss.fff, rounded to the millisecond (TimeSpan would truncate 7.817f to 7.816).</summary>
    private static string T(float s)
    {
        if (s <= 0) return "0";
        long ms = (long)Math.Round(s * 1000.0, MidpointRounding.AwayFromZero);
        return $"{ms / 60_000}:{ms / 1000 % 60:00}.{ms % 1000:000}";
    }
    private static int I32(byte[] d, int o) => BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(o));
    private static float F32(byte[] d, int o) => BinaryPrimitives.ReadSingleLittleEndian(d.AsSpan(o));
}

/// <summary>Full Forza Motorsport (2023) "Car Dash" layout (331 bytes), for the CSV.</summary>
static class Fields
{
    private enum K { S32, U32, F32, U16, U8, S8 }

    private static readonly (string Name, int Offset, K Kind)[] All = Build();

    private static (string, int, K)[] Build()
    {
        var f = new List<(string, int, K)>();
        int o = 0;
        void Add(string name, K k) { f.Add((name, o, k)); o += Size(k); }
        void Wheels(string name, K k) { foreach (var w in new[] { "FL", "FR", "RL", "RR" }) Add(name + w, k); }
        void Xyz(string name) { foreach (var a in "XYZ") Add(name + a, K.F32); }

        Add("IsRaceOn", K.S32); Add("TimestampMS", K.U32);
        Add("EngineMaxRpm", K.F32); Add("EngineIdleRpm", K.F32); Add("CurrentEngineRpm", K.F32);
        Xyz("Acceleration"); Xyz("Velocity"); Xyz("AngularVelocity");
        Add("Yaw", K.F32); Add("Pitch", K.F32); Add("Roll", K.F32);
        Wheels("NormalizedSuspensionTravel", K.F32); Wheels("TireSlipRatio", K.F32); Wheels("WheelRotationSpeed", K.F32);
        Wheels("WheelOnRumbleStrip", K.S32); Wheels("WheelInPuddleDepth", K.F32); Wheels("SurfaceRumble", K.F32);
        Wheels("TireSlipAngle", K.F32); Wheels("TireCombinedSlip", K.F32); Wheels("SuspensionTravelMeters", K.F32);
        Add("CarOrdinal", K.S32); Add("CarClass", K.S32); Add("CarPerformanceIndex", K.S32);
        Add("DrivetrainType", K.S32); Add("NumCylinders", K.S32);
        Xyz("Position"); Add("Speed", K.F32); Add("Power", K.F32); Add("Torque", K.F32);
        Wheels("TireTemp", K.F32); Add("Boost", K.F32); Add("Fuel", K.F32); Add("DistanceTraveled", K.F32);
        Add("BestLap", K.F32); Add("LastLap", K.F32); Add("CurrentLap", K.F32); Add("CurrentRaceTime", K.F32);
        Add("LapNumber", K.U16); Add("RacePosition", K.U8);
        Add("Accel", K.U8); Add("Brake", K.U8); Add("Clutch", K.U8); Add("HandBrake", K.U8); Add("Gear", K.U8);
        Add("Steer", K.S8); Add("NormalizedDrivingLine", K.S8); Add("NormalizedAIBrakeDifference", K.S8);
        Wheels("TireWear", K.F32); Add("TrackOrdinal", K.S32);
        if (o != ForzaPacketParser.Fm2023DashLength) throw new InvalidOperationException($"Field table is {o} bytes, expected 331");
        return [.. f];
    }

    public static string CsvHeader => "ReceivedAt,Length," + string.Join(",", All.Select(f => f.Name)) + ",ExtraBytesHex";

    public static string CsvRow(long ms, byte[] d)
    {
        var ci = CultureInfo.InvariantCulture;
        var cells = All.Select(f => f.Offset + Size(f.Kind) > d.Length ? "" : f.Kind switch
        {
            K.S32 => BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(f.Offset)).ToString(ci),
            K.U32 => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(f.Offset)).ToString(ci),
            K.F32 => BinaryPrimitives.ReadSingleLittleEndian(d.AsSpan(f.Offset)).ToString("R", ci),
            K.U16 => BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(f.Offset)).ToString(ci),
            K.U8 => d[f.Offset].ToString(ci),
            _ => ((sbyte)d[f.Offset]).ToString(ci),
        });
        var extra = d.Length > ForzaPacketParser.Fm2023DashLength ? Convert.ToHexString(d, ForzaPacketParser.Fm2023DashLength, d.Length - ForzaPacketParser.Fm2023DashLength) : "";
        return $"{DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime():O},{d.Length},{string.Join(",", cells)},{extra}";
    }

    private static int Size(K k) => k switch { K.U16 => 2, K.U8 or K.S8 => 1, _ => 4 };
}
