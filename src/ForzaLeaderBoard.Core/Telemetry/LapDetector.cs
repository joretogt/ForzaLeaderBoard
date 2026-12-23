namespace ForzaLeaderBoard.Core.Telemetry;

/// <summary>A completed lap as reported by the game.</summary>
public sealed record LapRecord(
    string SessionId,
    int TrackOrdinal,
    int CarOrdinal,
    int CarClass,
    int CarPerformanceIndex,
    int DrivetrainType,
    int LapNumber,
    double LapTime,
    bool IsGameSessionBest,
    DateTimeOffset RecordedAt);

/// <summary>Live state of the car currently on track.</summary>
public sealed record LiveState(
    int TrackOrdinal,
    int CarOrdinal,
    int CarPerformanceIndex,
    int LapNumber,
    double CurrentLap,
    double LastLap,
    double BestLap,
    int RacePosition,
    float SpeedKmh);

/// <summary>
/// Turns a stream of telemetry packets into completed laps.
///
/// A lap is complete when LapNumber increments. LastLap may only update a
/// packet or two after the increment, so the lap is held as pending until
/// LastLap changes (or a short timeout elapses). Laps are identified by
/// (SessionId, LapNumber): if the player rewinds back over the line and
/// crosses again, the same key is reported again with the new time and the
/// store replaces the earlier one, matching what the game does.
/// </summary>
public sealed class LapDetector
{
    /// <summary>Track ordinal used when the packet format carries none (FM7 dash).</summary>
    public const int UnknownTrack = -1;

    private const int PendingTimeoutPackets = 30; // ~0.5 s at 60 Hz
    private const double MaxPlausibleLapSeconds = 60 * 60;

    private readonly Func<DateTimeOffset> _clock;

    private bool _hasSession;
    private string _sessionId = "";
    private int _track;
    private int _car;
    private int _lastLapNumber;
    private float _lastRaceTime;
    private float _lastLastLap;

    private bool _pending;
    private int _pendingLapNumber;
    private float _pendingPrevLastLap;
    private int _pendingPackets;

    public LapDetector(Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public event Action<LapRecord>? LapCompleted;
    public event Action<string, int, int>? SessionStarted; // sessionId, track, car

    public string? CurrentSessionId => _hasSession ? _sessionId : null;

    public LiveState? Process(in ForzaPacket p)
    {
        if (!p.IsRaceOn)
            return null; // menus / paused / replays

        int track = p.TrackOrdinal ?? UnknownTrack;

        bool newSession =
            !_hasSession ||
            track != _track ||
            p.CarOrdinal != _car ||
            p.CurrentRaceTime + 1.0f < _lastRaceTime && p.LapNumber == 0 && p.CurrentRaceTime < 5f; // restart

        if (newSession)
        {
            FlushPending(p, force: true);
            StartSession(track, p);
        }
        else if (p.LapNumber > _lastLapNumber)
        {
            // A lap was completed. Flush any older pending lap first (several
            // increments in quick succession should not happen, but be safe).
            FlushPending(p, force: true);
            _pending = true;
            _pendingLapNumber = p.LapNumber;
            _pendingPrevLastLap = _lastLastLap;
            _pendingPackets = 0;
        }
        else if (p.LapNumber < _lastLapNumber)
        {
            // Rewound back across the line: drop anything pending for the undone lap.
            if (_pending && _pendingLapNumber > p.LapNumber)
                _pending = false;
        }

        if (_pending)
        {
            _pendingPackets++;
            FlushPending(p, force: false);
        }

        _lastLapNumber = p.LapNumber;
        _lastRaceTime = p.CurrentRaceTime;
        _lastLastLap = p.LastLap;

        return new LiveState(track, p.CarOrdinal, p.CarPerformanceIndex, p.LapNumber,
            p.CurrentLap, p.LastLap, p.BestLap, p.RacePosition, p.Speed * 3.6f);
    }

    private void StartSession(int track, in ForzaPacket p)
    {
        _hasSession = true;
        _sessionId = Guid.NewGuid().ToString("N");
        _track = track;
        _car = p.CarOrdinal;
        _lastLapNumber = p.LapNumber;
        _lastRaceTime = p.CurrentRaceTime;
        _lastLastLap = p.LastLap;
        _pending = false;
        SessionStarted?.Invoke(_sessionId, track, p.CarOrdinal);
    }

    private void FlushPending(in ForzaPacket p, bool force)
    {
        if (!_pending)
            return;

        // On a forced flush (session change / another increment) the incoming
        // packet may belong to a different context, so only trust it if it
        // shows the same car.
        bool sameContext = !force || p.CarOrdinal == _car;
        bool lastLapUpdated = sameContext && p.LastLap > 0 && p.LastLap != _pendingPrevLastLap;

        if (!lastLapUpdated)
        {
            // Only commit a lap once the game reports its time; a lap whose
            // time never arrives (quit to menu on the line, timeout) is dropped
            // rather than guessed.
            if (force || _pendingPackets >= PendingTimeoutPackets)
                _pending = false;
            return;
        }

        _pending = false;

        float lapTime = p.LastLap;
        if (lapTime > MaxPlausibleLapSeconds)
            return;

        LapCompleted?.Invoke(new LapRecord(
            _sessionId, _track, _car, p.CarClass, p.CarPerformanceIndex, p.DrivetrainType,
            _pendingLapNumber, Math.Round(lapTime, 3),
            IsGameSessionBest: p.BestLap > 0 && Math.Abs(p.BestLap - lapTime) < 0.0005f,
            _clock()));
    }
}
