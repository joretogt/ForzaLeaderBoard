using System.Diagnostics;
using ForzaLeaderBoard.Core.Launch;

namespace ForzaLeaderBoard.Tests;

public class LaunchCommandTests
{
    private const string Game = @"E:\Steam\steamapps\common\Forza Motorsport\forza_steamworks_release_final.exe";
    private static bool Exists(string p) => p == Game;

    [Fact]
    public void No_flag_is_normal_start()
    {
        Assert.Equal(LaunchParse.NotRequested, LaunchCommand.TryParse(["--data", @"C:\x"], out var c, Exists));
        Assert.Null(c);
    }

    [Fact]
    public void Quoted_path_with_game_args()
    {
        Assert.Equal(LaunchParse.Ok, LaunchCommand.TryParse(["--launch", Game, "-dx12", "-novid"], out var c, Exists));
        Assert.Equal(Game, c!.Executable);
        Assert.Equal(new[] { "-dx12", "-novid" }, c.Arguments);
    }

    [Fact]
    public void Path_split_on_spaces_is_rejoined()
    {
        var parts = Game.Split(' ');
        Assert.Equal(LaunchParse.Ok, LaunchCommand.TryParse(["--launch", .. parts, "-x"], out var c, Exists));
        Assert.Equal(Game, c!.Executable);
        Assert.Equal(new[] { "-x" }, c.Arguments);
    }

    [Theory]
    [InlineData]
    [InlineData("%command%")]
    [InlineData(@"C:\missing\game.exe")]
    public void Missing_or_unexpanded_command_is_invalid(params string[] after)
    {
        Assert.Equal(LaunchParse.Invalid, LaunchCommand.TryParse(["--launch", .. after], out _, Exists));
    }

    [Fact]
    public void Bare_program_name_is_left_to_PATH()
    {
        Assert.Equal(LaunchParse.Ok, LaunchCommand.TryParse(["--launch", "notepad.exe"], out var c, _ => false));
        Assert.Equal("notepad.exe", c!.Executable);
    }

    [Fact]
    public void Data_folder_only_counts_before_launch()
    {
        Assert.Equal(@"C:\mine", LaunchCommand.DataFolderArg(["--data", @"C:\mine", "--launch", Game, "--data", "game-arg"]));
        Assert.Null(LaunchCommand.DataFolderArg(["--launch", Game, "--data", "game-arg"]));
    }
}

public class GameProcessWatcherTests
{
    private static Process ShortLived(int seconds) =>
        Process.Start(new ProcessStartInfo("ping", $"-n {seconds + 1} 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;

    [Fact]
    public async Task Completes_when_process_exits()
    {
        using var p = ShortLived(1);
        var clock = DateTime.UtcNow;
        // Early exit → polls for a respawn for the grace period; a fast clock keeps the test quick.
        var watcher = new GameProcessWatcher(p, "ping", findByName: _ => null,
            delay: (_, ct) => Task.Delay(1, ct), now: () => clock = clock.AddSeconds(1));
        await watcher.WaitForGameExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(p.HasExited);
    }

    [Fact]
    public async Task Follows_a_respawned_process_after_an_early_exit()
    {
        using var first = ShortLived(1);
        Process? second = null;
        int lookups = 0;
        var watcher = new GameProcessWatcher(first, "ping",
            findByName: _ =>
            {
                // Nothing on the first look, then the "real" game appears, then nothing after it exits.
                lookups++;
                if (lookups == 2) return second = ShortLived(1);
                return null;
            },
            delay: (_, ct) => Task.Delay(10, ct));

        await watcher.WaitForGameExitAsync().WaitAsync(TimeSpan.FromSeconds(40));
        Assert.NotNull(second);
        Assert.True(second!.HasExited);
        second.Dispose();
    }

    [Fact]
    public async Task Late_exit_does_not_wait_for_respawn()
    {
        using var p = ShortLived(1);
        var clock = DateTime.UtcNow;
        int lookups = 0;
        // Pretend the game has been running for an hour when it exits.
        var watcher = new GameProcessWatcher(p, "ping",
            findByName: _ => { lookups++; return null; },
            delay: (_, _) => throw new Xunit.Sdk.XunitException("should not poll"),
            now: () => (clock = clock.AddHours(1)));
        await watcher.WaitForGameExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(1, lookups);
    }
}
