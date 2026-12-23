using System.Net;
using System.Net.Sockets;

namespace ForzaLeaderBoard.Core.Telemetry;

/// <summary>
/// Receives Forza "Data Out" UDP packets and optionally forwards the raw
/// bytes to another port so other telemetry tools (SimHub, dashboards...)
/// keep working alongside the leaderboard.
/// </summary>
public sealed class TelemetryListener : IDisposable
{
    private readonly int _port;
    private readonly IPEndPoint? _forwardTo;
    private UdpClient? _client;
    private UdpClient? _forwarder;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public TelemetryListener(int port, IPEndPoint? forwardTo = null)
    {
        _port = port;
        _forwardTo = forwardTo;
    }

    private long _packetsReceived;
    public long PacketsReceived => Interlocked.Read(ref _packetsReceived);
    public PacketFormat LastFormat { get; private set; }

    /// <summary>Raised on the receive thread for each parsed dash packet.</summary>
    public event Action<ForzaPacket>? PacketReceived;
    /// <summary>Raised when a packet arrives that has no lap data (sled / unknown size).</summary>
    public event Action<PacketFormat, int>? UnsupportedPacket;
    public event Action<Exception>? Error;

    public void Start()
    {
        if (_loop != null) return;
        _client = new UdpClient(new IPEndPoint(IPAddress.Any, _port));
        if (_forwardTo != null) _forwarder = new UdpClient();
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => ReceiveLoop(_cts.Token));
    }

    private async Task ReceiveLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult result;
            try
            {
                result = await _client!.ReceiveAsync(ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
            {
                continue; // ICMP port-unreachable echo from a previous send; harmless.
            }
            catch (Exception ex)
            {
                Error?.Invoke(ex);
                continue;
            }

            Interlocked.Increment(ref _packetsReceived);

            if (_forwarder != null)
            {
                try { _forwarder.Send(result.Buffer, result.Buffer.Length, _forwardTo); }
                catch (SocketException) { /* nobody listening on the forward port */ }
            }

            try
            {
                if (ForzaPacketParser.TryParse(result.Buffer, out var packet, out var format))
                {
                    LastFormat = format;
                    PacketReceived?.Invoke(packet);
                }
                else
                {
                    LastFormat = format;
                    UnsupportedPacket?.Invoke(format, result.Buffer.Length);
                }
            }
            catch (Exception ex)
            {
                Error?.Invoke(ex);
            }
        }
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
