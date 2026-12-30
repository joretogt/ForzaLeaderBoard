namespace ForzaLeaderBoard.Core.Telemetry;

/// <summary>
/// Lines two laps up by distance. B's distance is scaled to A's lap length, so a slightly
/// different line (a few metres longer or shorter) doesn't drift the comparison, and the
/// delta at the finish equals the lap time difference.
/// </summary>
public sealed class LapComparison
{
    public LapTelemetry A { get; }
    public LapTelemetry B { get; }

    /// <summary>Common distance axis: A's metres.</summary>
    public double Length => A.Length;

    /// <summary>B metres → A metres.</summary>
    private readonly double _bScale;

    public LapComparison(LapTelemetry a, LapTelemetry b)
    {
        A = a;
        B = b;
        _bScale = b.Length > 0 && a.Length > 0 ? a.Length / b.Length : 1;
    }

    /// <summary>Distance on the common axis of a lap's sample index.</summary>
    public double DistanceOf(bool isB, double index) => isB ? B.DistanceAt(index) * _bScale : A.DistanceAt(index);

    /// <summary>Sample index of a lap at a distance on the common axis.</summary>
    public double IndexAtDistance(bool isB, double distance) =>
        isB ? B.IndexAtDistance(distance / _bScale) : A.IndexAtDistance(distance);

    /// <summary>Time B needs minus time A needs to reach <paramref name="distance"/>. Positive: B is behind.</summary>
    public double DeltaAt(double distance) =>
        B.TimeAt(IndexAtDistance(true, distance)) - A.TimeAt(IndexAtDistance(false, distance));

    /// <summary>The delta at every sample of A, as (distance, seconds).</summary>
    public IReadOnlyList<(double Distance, double Delta)> DeltaSeries()
    {
        var list = new List<(double, double)>(A.Count);
        for (int i = 0; i < A.Count; i++)
            list.Add((A.Distance[i], DeltaAt(A.Distance[i])));
        return list;
    }
}
