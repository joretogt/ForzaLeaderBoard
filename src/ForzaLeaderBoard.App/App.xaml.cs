using System.Diagnostics;
using System.IO;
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
    /// <summary>After the game exits, give queued saves / UI updates a moment before closing.</summary>
    private static readonly TimeSpan ExitGrace = TimeSpan.FromSeconds(2);

    private MainViewModel? _vm;
    private SingleInstance? _instance;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;

        // ── 1. Launch mode: start the game before anything else can fail ──
        Task? gameExited = null;
        switch (LaunchCommand.TryParse(e.Args, out var launch))
        {
            case LaunchParse.Invalid:
                MessageBox.Show(
                    "--launch needs the game's command after it.\n\nIn Steam, set Forza Motorsport's Launch Options to:\n\n" +
                    SteamLaunchOption + "\n\n(including %command% at the end).",
                    "Forza Leaderboard", MessageBoxButton.OK, MessageBoxImage.Warning);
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
                    MessageBox.Show($"Could not start the game:\n{launch!.Executable}\n\n{ex.Message}",
                        "Forza Leaderboard", MessageBoxButton.OK, MessageBoxImage.Error);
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
            if (!_instance.IsFirst)
            {
                if (gameExited != null)
                {
                    // The leaderboard is already open and recording; just stay alive
                    // for the game's lifetime so Steam's "Playing" status is right.
                    await gameExited;
                }
                else
                {
                    _instance.SignalFirstInstance();
                }
                Shutdown();
                return;
            }
            _instance.ListenForActivation(() => Dispatcher.BeginInvoke(ActivateMainWindow));

            // ── 3. Normal setup ──
            var settings = AppSettings.Load();
            var store = new LeaderboardStore(Path.Combine(AppSettings.DataFolder, "leaderboard.db"));
            var catalog = GameCatalog.LoadDefault(AppSettings.DataFolder);
            foreach (var t in store.GetTrackOverrides()) catalog.ApplyTrackOverride(t.Ordinal, t.Venue, t.Layout);
            foreach (var c in store.GetCarOverrides()) catalog.ApplyCarOverride(c.Ordinal, c.Year, c.Make, c.Model);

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
            MessageBox.Show($"Forza Leaderboard failed to start:\n\n{ex.Message}", "Forza Leaderboard",
                MessageBoxButton.OK, MessageBoxImage.Error);
            if (gameExited == null)
            {
                Shutdown(1);
                return;
            }
        }

        // ── 4. Close together with the game ──
        if (gameExited != null)
        {
            await gameExited;
            await Task.Delay(ExitGrace);
            Shutdown();
        }
    }

    /// <summary>Starts the game and returns a task that completes when it (or a re-spawned copy) has exited.</summary>
    private static Task StartGame(LaunchCommand launch)
    {
        var psi = new ProcessStartInfo(launch.Executable) { UseShellExecute = false };
        foreach (var a in launch.Arguments) psi.ArgumentList.Add(a);
        var dir = Path.GetDirectoryName(launch.Executable);
        if (!string.IsNullOrEmpty(dir)) psi.WorkingDirectory = dir;

        var process = Process.Start(psi) ?? throw new InvalidOperationException("Process.Start returned no process.");
        var watcher = new GameProcessWatcher(process, GameProcessWatcher.NameOf(launch.Executable));
        return watcher.WaitForGameExitAsync();
    }

    /// <summary>The text to paste into Steam → Forza Motorsport → Properties → Launch Options.</summary>
    public static string SteamLaunchOption => $"\"{Environment.ProcessPath}\" {LaunchCommand.Flag} %command%";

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
        MessageBox.Show(e.Exception.Message, "Forza Leaderboard – unexpected error",
            MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
