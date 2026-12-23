using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using ForzaLeaderBoard.App.Infrastructure;
using ForzaLeaderBoard.App.ViewModels;
using ForzaLeaderBoard.Core.Catalog;
using ForzaLeaderBoard.Core.Data;
using ForzaLeaderBoard.Core.Launch;

namespace ForzaLeaderBoard.App;

public partial class App : Application
{
    private const string AppTitle = "Forza Leaderboard";

    /// <summary>After the game exits, give queued saves / UI updates a moment before closing.</summary>
    private static readonly TimeSpan ExitGrace = TimeSpan.FromSeconds(2);

    /// <summary>Marks a copy started to take over from the Steam-launched one (step 4).</summary>
    private const string HandOverFlag = "--handover";

    private MainViewModel? _vm;
    private SingleInstance? _instance;

    /// <summary>"1.1.1", from &lt;Version&gt; in the csproj (the build adds "+commit"; dropped).</summary>
    public static string Version { get; } =
        (typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "")
        .Split('+')[0];

    /// <summary>The text to paste into Steam → Forza Motorsport → Properties → Launch Options.</summary>
    public static string SteamLaunchOption => $"\"{Environment.ProcessPath}\" {LaunchCommand.Flag} %command%";

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;

        // ── 1. Launch mode: start the game before anything else can fail ──
        Task? gameExited = null;
        switch (LaunchCommand.TryParse(e.Args, out var launch))
        {
            case LaunchParse.Invalid:
                Alert("--launch needs the game's command after it.\n\nIn Steam, set Forza Motorsport's Launch Options to:\n\n" +
                      SteamLaunchOption + "\n\n(including %command% at the end).", MessageBoxImage.Warning);
                Shutdown(2);
                return;

            case LaunchParse.Ok:
                ShutdownMode = ShutdownMode.OnExplicitShutdown; // the game's lifetime decides, not the window
                try
                {
                    gameExited = StartGame(launch!);
                }
                catch (Exception ex)
                {
                    Alert($"Could not start the game:\n{launch!.Executable}\n\n{ex.Message}", MessageBoxImage.Error);
                    Shutdown(1);
                    return;
                }
                break;
        }

        try
        {
            if (LaunchCommand.DataFolderArg(e.Args) is { } data) AppSettings.DataFolder = Path.GetFullPath(data);
            Directory.CreateDirectory(AppSettings.DataFolder);

            // ── 2. One instance per data folder ──
            _instance = new SingleInstance(AppSettings.DataFolder);
            // A hand-over copy (see step 4) waits for the Steam-started copy to finish exiting.
            bool handOver = e.Args.Contains(HandOverFlag, StringComparer.OrdinalIgnoreCase);
            if (!_instance.IsFirst && !(handOver && _instance.WaitToBecomeFirst(TimeSpan.FromSeconds(15))))
            {
                // Launched with the game while the leaderboard is already open and recording:
                // stay alive for the game's lifetime so Steam's "Playing" status is right.
                if (gameExited != null) await gameExited;
                else _instance.SignalFirstInstance();
                Shutdown();
                return;
            }
            _instance.ListenForActivation(() => Dispatcher.BeginInvoke(ActivateMainWindow));

            // ── 3. Normal setup ──
            var settings = AppSettings.Load();
            var store = new LeaderboardStore(Path.Combine(AppSettings.DataFolder, "leaderboard.db"));
            var catalog = LoadCatalog(store);
            var window = new MainWindow();
            _vm = new MainViewModel(store, catalog, settings, window);
            window.DataContext = _vm;
            MainWindow = window;

            if (gameExited != null)
            {
                // Don't steal focus from the game while it loads.
                window.WindowState = WindowState.Minimized;
                window.ShowActivated = false;
                // Closing the window early stops recording, but the process stays until the game exits.
                window.Closed += (_, _) => { _vm?.Dispose(); _vm = null; MainWindow = null; };
            }
            window.Show();
        }
        catch (Exception ex)
        {
            Alert($"Forza Leaderboard failed to start:\n\n{ex.Message}", MessageBoxImage.Error);
            if (gameExited == null)
            {
                Shutdown(1);
                return;
            }
        }

        // ── 4. Close together with the game, unless the user chose to keep it open ──
        if (gameExited != null)
        {
            await gameExited;
            await Task.Delay(ExitGrace);
            // Read the file, so a change made in Settings during the session counts.
            if (MainWindow is { } window && !AppSettings.Load().CloseWithGame)
            {
                // Steam shows the game as running while this process (which Steam started) lives.
                // So hand over to a fresh copy started by Explorer, outside Steam's process tree,
                // and exit; the new copy waits for this one to let go of the data folder.
                var dataArg = LaunchCommand.DataFolderArg(e.Args) != null ? $" --data \"{AppSettings.DataFolder}\"" : "";
                if (Environment.ProcessPath is { } exe && DetachedStart.TryStart(exe, HandOverFlag + dataArg))
                {
                    Shutdown();
                    return;
                }
                // Explorer not available: stay open in this process (Steam keeps showing "running").
                window.Closed += (_, _) => Shutdown();
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            }
            else
            {
                Shutdown();
            }
        }
    }

    /// <summary>Built-in names, then user CSVs, then names typed in the app.</summary>
    private static GameCatalog LoadCatalog(LeaderboardStore store)
    {
        var catalog = GameCatalog.LoadDefault(AppSettings.DataFolder);
        foreach (var t in store.GetTrackOverrides()) catalog.ApplyTrackOverride(t.Ordinal, t.Venue, t.Layout);
        foreach (var c in store.GetCarOverrides()) catalog.ApplyCarOverride(c.Ordinal, c.Year, c.Make, c.Model);
        return catalog;
    }

    /// <summary>Starts the game and returns a task that completes when it (or a re-spawned copy) has exited.</summary>
    private static Task StartGame(LaunchCommand launch)
    {
        var psi = new ProcessStartInfo(launch.Executable) { UseShellExecute = false };
        foreach (var a in launch.Arguments) psi.ArgumentList.Add(a);
        var dir = Path.GetDirectoryName(launch.Executable);
        if (!string.IsNullOrEmpty(dir)) psi.WorkingDirectory = dir;

        var process = Process.Start(psi) ?? throw new InvalidOperationException("Process.Start returned no process.");
        return new GameProcessWatcher(process, GameProcessWatcher.NameOf(launch.Executable)).WaitForGameExitAsync();
    }

    private void ActivateMainWindow()
    {
        if (MainWindow is not { } w) return;
        if (!w.IsVisible) w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _vm?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Alert(e.Exception.Message, MessageBoxImage.Warning, $"{AppTitle} – unexpected error");
        e.Handled = true;
    }

    private static void Alert(string message, MessageBoxImage icon, string title = AppTitle) =>
        MessageBox.Show(message, title, MessageBoxButton.OK, icon);
}
