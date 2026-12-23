// Sends fake Forza Motorsport (2023) Data Out packets so the leaderboard can be
// tried without the game.
//
//   dotnet run --project tools/ForzaLeaderBoard.Simulator -- [--port 5300] [--track 530]
//       [--car 2368] [--pi 700] [--laps 3] [--lap 30] [--speedup 4]
//
// --lap is the nominal lap time in seconds (each lap varies by ±3%),
// --speedup runs the clock faster than real time.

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

Console.WriteLine($"Sending to 127.0.0.1:{port} – track {track}, car {car}, PI {pi}, {laps} laps of ~{lapSeconds}s at {speedup}x");

const float dt = 1f / 60f;
float raceTime = 0, lapTime = 0, last = 0, best = 0;
ushort lapNumber = 0;
float target = NextTarget();
int lateUpdate = -1; // LastLap arrives a packet after LapNumber, like the real game
float pendingLast = 0;

while (lapNumber < laps)
{
    raceTime += dt;
    lapTime += dt;

    if (lapTime >= target)
    {
        pendingLast = MathF.Round(lapTime, 3);
        lapNumber++;
        lapTime = 0;
        target = NextTarget();
        lateUpdate = 1;
    }
    else if (lateUpdate-- == 0)
    {
        last = pendingLast;
        best = best == 0 ? last : Math.Min(best, last);
        Console.WriteLine($"  lap {lapNumber}: {last:0.000}s");
    }

    Send(new ForzaPacket(true, (uint)(raceTime * 1000), car, 4, pi, 1, 50f, raceTime * 50f,
        best, last, lapTime, raceTime, lapNumber, 1, track));
    Thread.Sleep(Math.Max(1, (int)(dt * 1000 / speedup)));
}

// Let the final LastLap arrive, then go back to menus.
for (int i = 0; i < 5; i++)
{
    if (lateUpdate-- == 0) { last = pendingLast; Console.WriteLine($"  lap {lapNumber}: {last:0.000}s"); }
    Send(new ForzaPacket(true, (uint)(raceTime * 1000), car, 4, pi, 1, 50f, 0, best, last, 0, raceTime, lapNumber, 1, track));
    Thread.Sleep(16);
}
Send(new ForzaPacket(false, 0, car, 4, pi, 1, 0, 0, 0, 0, 0, 0, 0, 0, track));
Console.WriteLine("Done.");

float NextTarget() => lapSeconds * (float)(0.97 + rng.NextDouble() * 0.06);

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
