# Forza Leaderboard

A native Windows (WPF, .NET 8) app that listens to **Forza Motorsport** telemetry and keeps a
local, personal leaderboard: the best lap time for every car on every track layout.

- Browse **by track** (venue → layout, all 73 known layouts listed) to see every car's best lap, gaps and average speed.
- Browse **by car** to see that car's personal best on every layout it has driven.
- Filter either view by performance class (E … X, from the car's PI at the time of the lap).
- Full lap history per car/track, with delete for laps you don't want counted.
- Live header: current / last / session best / personal best, plus a "new PB" banner.
- Optional raw packet forwarding so SimHub or other dashboards keep working.
- Export every lap to CSV.
- **Import old lap logs**: *Import logs…* reads a folder of JSON telemetry logs (default
  `Documents\ForzaLogs`). Each file is `{ "packets": [ … ] }` (or a bare array) of Data Out packets
  with Forza's field names (`carOrdinal`, `trackOrdinal`, `lapNumber`, `lastLap`, `bestLap`,
  `currentRaceTime`, …). Both one-snapshot-per-lap logs and continuous packet logs work. A file name
  like `20250815_220446.json` is taken as the session start, which dates each lap. Re-importing the
  same files never creates duplicates.

## Where the data comes from

Forza Motorsport doesn't write lap times anywhere on disk. `media\base\db\gamedb.slt` is
encrypted, and the user folder only holds settings, replays and tunes. So the only source is the
game's **Data Out** UDP telemetry. The app reads the 331-byte FM (2023) "Car Dash" packet, which
includes `CarOrdinal`, `TrackOrdinal`, `LapNumber`, `LastLap`, `BestLap` and PI.

Ordinals are turned into names using the MIT-licensed lists from
[bluemanos/forza-motorsport-car-track-ordinal](https://github.com/bluemanos/forza-motorsport-car-track-ordinal),
embedded in the app.

## Setup in game

Settings → **Gameplay & HUD** → scroll to **UDP Race Telemetry**:

| Option | Value |
|---|---|
| Data Out | On |
| Data Out IP Address | `127.0.0.1` |
| Data Out IP Port | `5300` (or whatever you set in the app's Settings) |

Start the app, drive. Each completed lap is saved automatically.

## Auto start/stop with the game (Steam)

Open **Settings** in the app and click **Copy** under *Auto start with Forza*. Then in Steam:
right-click **Forza Motorsport → Properties → General → Launch Options** and paste. It looks like:

```
"D:\…\publish\ForzaLeaderBoard.exe" --launch %command%
```

From then on, launching the game from Steam starts the leaderboard minimized, so it doesn't steal
focus. It records while you play and closes about 2 s after the game exits. To keep it open instead,
untick *Close the leaderboard when the game exits* in Settings; Steam then shows the game as running
until you close the leaderboard. The game is started
first, so a problem in the leaderboard can never stop the game. If the leaderboard is already open,
it keeps recording and no second copy is opened. Closing the window mid-session stops recording.

To undo, clear the Launch Options field. If you move the exe, copy the option again from the new
location.

Notes: this only applies to launches through Steam (including `steam://` shortcuts). The Steam
overlay should still work in game, but check Shift+Tab the first time.

## Build / run

```powershell
dotnet run --project src/ForzaLeaderBoard.App            # debug
dotnet publish src/ForzaLeaderBoard.App -c Release -o publish   # → publish\ForzaLeaderBoard.exe (self-contained)
dotnet test                                               # unit tests
```

Try it without the game using the simulator:

```powershell
dotnet run --project tools/ForzaLeaderBoard.Simulator -- --port 5300 --track 530 --car 2368 --pi 998 --laps 3 --lap 20
```

`--data <folder>` on the app uses a different data folder (handy for testing).

### Installer

```powershell
winget install JRSoftware.InnoSetup        # once
powershell -File installer\build.ps1       # → installer\Output\ForzaLeaderBoard-Setup-<version>.exe
```

The setup installs for the current user without admin rights into `%LOCALAPPDATA%\Programs\Forza Leaderboard`.
It adds a Start menu folder with the app and the user guide (`docs/HowTo.txt`, also shown during
setup), an optional desktop icon, and an entry in Windows **Apps**, which is how you uninstall it. Running a newer setup upgrades in place. The version comes from `<Version>` in the app's csproj. Uninstalling reminds you to clear
Steam's Launch Options and asks whether to delete your lap data (default: keep it).

Record raw telemetry for analysis (e.g. to compare a valid and an invalidated lap). Enable
*Forward packets* to `127.0.0.1:5301` in the app's Settings, then:

```powershell
dotnet run --project tools/ForzaLeaderBoard.Capture -- --port 5301 --out D:\captures   # Ctrl+C to stop
dotnet run --project tools/ForzaLeaderBoard.Capture -- --from D:\captures\capture-….bin   # re-analyse later
```

It prints LastLap/BestLap at every lap boundary and writes a `.bin` (raw packets) and a `.csv`
(every Car Dash field, one row per packet).

## Data

Everything lives in `%LOCALAPPDATA%\ForzaLeaderBoard`:

- `leaderboard.db`: SQLite database of every lap and any names you entered.
- `settings.json`: port and forwarding settings.
- `tracks.csv` / `cars.csv` (optional): drop files in the same format as
  `src/ForzaLeaderBoard.Core/Catalog/Data/*.csv` to add tracks or cars released after this build.
  You can also right-click any unknown track or car in the app to name it.

## License

Forza Leaderboard's own code is MIT licensed (see [LICENSE](LICENSE)). As a fan tool for a
Microsoft game it must stay free: Microsoft's rules (below) don't allow selling it or adding ads. Bundled components and their
licenses are listed in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt). [DISCLAIMER.txt](docs/DISCLAIMER.txt)
covers the warranty, the unofficial status and what the app does with data (nothing leaves the PC).
Setup asks you to accept the disclaimer, and installs all three files next to the exe.

Forza Motorsport © Microsoft Corporation. Forza Leaderboard was created under Microsoft's
"[Game Content Usage Rules](https://www.xbox.com/en-US/developers/rules)" using assets from Forza
Motorsport, and it is not endorsed by or affiliated with Microsoft.

## Known limitations

- **Invalid laps.** Telemetry has no "lap invalidated" flag, but the game never takes an invalid lap
  as its session BestLap. So a lap that is faster than the game's BestLap but doesn't become the new
  BestLap is marked **invalid**: it stays in the lap history (in red) but never counts as a best time
  or PB. A slower invalid lap can't be detected; it can't become a best either, and you can delete it
  from the lap history. An invalid *first* lap of a session (nothing to compare with yet) also
  counts as valid. Laps recorded before this detection existed aren't re-checked.
- **Rewind.** If you rewind back over the line and cross again, the new time replaces the old one,
  as the game does.
- Laps are only recorded while the app is running.
