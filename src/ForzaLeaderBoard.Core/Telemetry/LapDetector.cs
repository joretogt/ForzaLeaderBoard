namespace ForzaLeaderBoard.Core.Telemetry;

/// <summary>
/// A completed lap as reported by the game. <see cref="IsInvalid"/>: the game refused it as its
/// session best although it was faster (track cut etc.), so it must not count as a best time.
/// </summary>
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
    DateTimeOffset RecordedAt,
    bool IsInvalid = false);

/// <summary>Live state of the car currently on track.</summary>
public sealed record LiveState(
    int TrackOrdinal,
    int CarOrdinal,
    int CarPerformanceIndex,
    int LapNumber,
    double CurrentLap,
    double LastLap,
    double BestLap,
    int RacePosition);

/// <summary>
/// Turns a stream of telemetry packets into completed laps.
///
/// A lap is complete when LapNumber increments. LastLap may only update a
/// packet or two after the increment, so the lap is held as pending until
/// LastLap changes (or a short timeout elapses). Laps are identified by
/// (SessionId, LapNumber): if the player rewinds back over the line and
/// crosses again, the same key is reported again with the new time and the
/// store replaces the earlier one, matching what the game does.
///
/// Telemetry has no "invalid" flag, but the game never takes an invalid lap as its
/// BestLap. So a lap faster than the previous BestLap that does not become the new
/// BestLap is marked invalid. (Slower invalid laps can't be told apart, but they
/// can't become a best time either.)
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
    private float _lastBestLap;

    private bool _pending;
    private int _pendingLapNumber;
    private float _pendingPrevLastLap;
    private float _pendingPrevBestLap;
    private int _pendingPackets;

    public LapDetector(Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public event Action<LapRecord>? LapCompleted;
    public event Action<string, int, int>? SessionStarted; // sessionId, track, car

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
            _pendingPrevBestLap = _lastBestLap;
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
        _lastBestLap = p.BestLap;

        return new LiveState(track, p.CarOrdinal, p.CarPerformanceIndex, p.LapNumber,
            p.CurrentLap, p.LastLap, p.BestLap, p.RacePosition);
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
        _lastBestLap = p.BestLap;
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

        float lapTime = p.LastLap;
        bool isGameBest = p.BestLap > 0 && Math.Abs(p.BestLap - lapTime) < 0.0005f;
        bool fasterThanBest = _pendingPrevBestLap <= 0 || lapTime < _pendingPrevBestLap - 0.0005f;
        // Only judge when the game is tracking a best at all (BestLap stays 0 in some modes,
        // and after an invalid first lap): otherwise there is nothing to compare with.
        bool gameTracksBest = _pendingPrevBestLap > 0 || p.BestLap > 0;
        bool invalid = gameTracksBest && fasterThanBest && !isGameBest;

        // In captures BestLap updates on the same packet as LastLap; still give it
        // until the timeout to catch up before calling the lap invalid.
        if (invalid && !force && _pendingPackets < PendingTimeoutPackets)
            return;

        _pending = false;
        if (lapTime > MaxPlausibleLapSeconds)
            return;

        LapCompleted?.Invoke(new LapRecord(
            _sessionId, _track, _car, p.CarClass, p.CarPerformanceIndex, p.DrivetrainType,
            _pendingLapNumber, Math.Round(lapTime, 3), isGameBest, _clock(), invalid));
    }
}
