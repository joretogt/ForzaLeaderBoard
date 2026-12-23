using System.Diagnostics;

namespace ForzaLeaderBoard.Core.Launch;

/// <summary>
/// Waits until the game has really exited. Some launchers start the game, exit,
/// and leave a re-spawned process with the same name running; if the process we
/// started exits early, we look for a same-name process for a while and follow it.
/// </summary>
public sealed class GameProcessWatcher
{
    public static readonly TimeSpan EarlyExitWindow = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan RespawnGrace = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    private readonly Process _process;
    private readonly string _processName;
    private readonly Func<string, Process?> _findByName;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<DateTime> _now;

    public GameProcessWatcher(Process process, string processName,
        Func<string, Process?>? findByName = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<DateTime>? now = null)
    {
        _process = process;
        _processName = processName;
        // Only follow processes started after ours: never latch onto an unrelated,
        // already-running program that happens to share the name.
        DateTime launchedLocal;
        try { launchedLocal = process.StartTime; } catch (Exception) { launchedLocal = DateTime.Now; }
        var notBefore = launchedLocal.AddSeconds(-1);
        _findByName = findByName ?? (name => FindRunning(name, notBefore));
        _delay = delay ?? Task.Delay;
        _now = now ?? (() => DateTime.UtcNow);
    }

    /// <summary>Process name as Windows reports it: file name without ".exe".</summary>
    public static string NameOf(string executable) => Path.GetFileNameWithoutExtension(executable);

    public async Task WaitForGameExitAsync(CancellationToken ct = default)
    {
        var started = _now();
        var current = _process;

        while (true)
        {
            await current.WaitForExitAsync(ct).ConfigureAwait(false);

            // Always check once; keep polling for a while if the exit came soon after launch.
            var deadline = _now() - started < EarlyExitWindow ? _now() + RespawnGrace : _now();
            Process? next = null;
            while (true)
            {
                next = _findByName(_processName);
                if (next != null || _now() >= deadline) break;
                await _delay(PollInterval, ct).ConfigureAwait(false);
            }

            if (next == null) return;
            current = next;
        }
    }

    private static Process? FindRunning(string name, DateTime notBefore)
    {
        foreach (var p in Process.GetProcessesByName(name))
        {
            try
            {
                if (!p.HasExited && p.StartTime >= notBefore) return p;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Process we can't inspect (access denied / already gone): ignore.
            }
            p.Dispose();
        }
        return null;
    }
}
