using System.Net;
using System.Net.Sockets;

namespace ForzaLeaderBoard.Core.Telemetry;

/// <summary>
/// Receives Forza "Data Out" UDP packets and optionally forwards the raw
/// bytes to another port so other telemetry tools (SimHub, dashboards...)
/// keep working alongside the leaderboard.
/// </summary>
public sealed class TelemetryListener(int port, IPEndPoint? forwardTo = null) : IDisposable
{
    private UdpClient? _client;
    private UdpClient? _forwarder;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private long _packetsReceived;

    public long PacketsReceived => Interlocked.Read(ref _packetsReceived);

    /// <summary>Raised on the receive thread for each parsed dash packet.</summary>
    public event Action<ForzaPacket>? PacketReceived;
    /// <summary>Raised when a packet arrives that has no lap data (sled / unknown size).</summary>
    public event Action<PacketFormat, int>? UnsupportedPacket;

    public void Start()
    {
        if (_loop != null) return;
        // Loopback only: the game sends to 127.0.0.1 on this PC, and nothing on the network
        // can reach the port (no firewall prompt, no fake packets from other devices).
        _client = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
        if (forwardTo != null) _forwarder = new UdpClient();
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => ReceiveLoop(_cts.Token));
    }

    private async Task ReceiveLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            byte[] data;
            try
            {
                data = (await _client!.ReceiveAsync(ct)).Buffer;
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { break; }
            catch (Exception) { continue; } // e.g. ICMP port-unreachable echo from a previous send; harmless.

            Interlocked.Increment(ref _packetsReceived);
            Forward(data);
            try
            {
                if (ForzaPacketParser.TryParse(data, out var packet, out var format))
                    PacketReceived?.Invoke(packet);
                else
                    UnsupportedPacket?.Invoke(format, data.Length);
            }
            catch (Exception) { /* a bad packet or handler error must not stop the receive loop */ }
        }
    }

    private void Forward(byte[] data)
    {
        if (_forwarder == null) return;
        try { _forwarder.Send(data, data.Length, forwardTo); }
        catch (SocketException) { /* nobody listening on the forward port */ }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _client?.Dispose();
        _forwarder?.Dispose();
        try { _loop?.Wait(1000); } catch (AggregateException) { }
        _cts?.Dispose();
        _loop = null;
    }
}
