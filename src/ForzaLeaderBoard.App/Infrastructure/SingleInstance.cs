using System.Security.Cryptography;
using System.Text;

namespace ForzaLeaderBoard.App.Infrastructure;

/// <summary>
/// One running instance per data folder (two would fight over the UDP port and
/// the database). A later instance can ask the first one to bring its window forward.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate;
    private bool _owned;
    private RegisteredWaitHandle? _registration;

    public SingleInstance(string dataFolder)
    {
        // Scope by data folder so a --data test instance doesn't collide with the real one.
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dataFolder.ToUpperInvariant())))[..16];
        _mutex = new Mutex(initiallyOwned: true, $@"Local\ForzaLeaderBoard.{hash}", out _owned);
        _activate = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\ForzaLeaderBoard.{hash}.Activate");
    }

    public bool IsFirst => _owned;

    /// <summary>Hand-over start: wait for the previous instance to exit and take its place.</summary>
    public bool WaitToBecomeFirst(TimeSpan timeout)
    {
        if (_owned) return true;
        try { _owned = _mutex.WaitOne(timeout); }
        catch (AbandonedMutexException) { _owned = true; } // previous instance ended without releasing
        return _owned;
    }

    /// <summary>First instance: call <paramref name="onActivate"/> (on a pool thread) when another instance asks.</summary>
    public void ListenForActivation(Action onActivate) =>
        _registration = ThreadPool.RegisterWaitForSingleObject(_activate, (_, _) => onActivate(), null, Timeout.Infinite, executeOnlyOnce: false);

    /// <summary>Later instance: ask the first instance to show its window.</summary>
    public void SignalFirstInstance() => _activate.Set();

    public void Dispose()
    {
        _registration?.Unregister(null);
        if (_owned) _mutex.ReleaseMutex();
        _mutex.Dispose();
        _activate.Dispose();
    }
}
