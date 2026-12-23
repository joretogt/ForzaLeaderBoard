namespace ForzaLeaderBoard.Core.Launch;

public enum LaunchParse
{
    /// <summary>No --launch on the command line: normal start.</summary>
    NotRequested,
    /// <summary>--launch with a usable game command.</summary>
    Ok,
    /// <summary>--launch given but no command after it (e.g. Steam didn't expand %command%).</summary>
    Invalid,
}

/// <summary>
/// Parses <c>ForzaLeaderBoard.exe [--data dir] --launch &lt;game exe&gt; [game args…]</c>, as produced by the
/// Steam launch option <c>"…\ForzaLeaderBoard.exe" --launch %command%</c>.
/// </summary>
public sealed record LaunchCommand(string Executable, IReadOnlyList<string> Arguments)
{
    public const string Flag = "--launch";

    /// <param name="fileExists">Injected for tests; defaults to <see cref="File.Exists(string)"/>.</param>
    public static LaunchParse TryParse(IReadOnlyList<string> args, out LaunchCommand? command, Func<string, bool>? fileExists = null)
    {
        command = null;
        fileExists ??= File.Exists;

        int i = IndexOf(args, Flag);
        if (i < 0) return LaunchParse.NotRequested;

        var rest = args.Skip(i + 1).ToList();
        if (rest.Count == 0 || string.IsNullOrWhiteSpace(rest[0]) || rest[0].Contains("%command%", StringComparison.OrdinalIgnoreCase))
            return LaunchParse.Invalid;

        // Steam normally quotes the path, but if it arrives split on spaces
        // ("E:\Steam\steamapps\common\Forza", "Motorsport\forza….exe") re-join
        // tokens until they name an existing file.
        for (int n = 1; n <= rest.Count; n++)
        {
            var candidate = string.Join(" ", rest.Take(n));
            if (fileExists(candidate))
            {
                command = new LaunchCommand(candidate, rest.Skip(n).ToList());
                return LaunchParse.Ok;
            }
        }

        // A bare program name ("notepad.exe") is resolved through PATH by Process.Start.
        if (!rest[0].Contains('\\') && !rest[0].Contains('/'))
        {
            command = new LaunchCommand(rest[0], rest.Skip(1).ToList());
            return LaunchParse.Ok;
        }

        return LaunchParse.Invalid;
    }

    /// <summary>Value of <c>--data &lt;dir&gt;</c> if it appears before <c>--launch</c> (anything after belongs to the game).</summary>
    public static string? DataFolderArg(IReadOnlyList<string> args)
    {
        int launch = IndexOf(args, Flag);
        int end = launch < 0 ? args.Count : launch;
        for (int i = 0; i + 1 < end; i++)
            if (string.Equals(args[i], "--data", StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }

    private static int IndexOf(IReadOnlyList<string> args, string flag)
    {
        for (int i = 0; i < args.Count; i++)
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }
}
