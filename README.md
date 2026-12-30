# Forza Leaderboard

Your own personal leaderboard for **Forza Motorsport** on PC: the best lap time of every car on every
track layout, recorded automatically while you drive. Free, runs locally, no account, no internet.

![Forza Leaderboard recording three laps at Brands Hatch Indy (first time set, a cut lap marked invalid, a new personal best), then comparing two laps: track map with moving markers, time delta, speed, throttle, brake, gear and steering](docs/demo.gif)

- **By track:** every car's best lap on a layout, with gaps and average speed (all 73 layouts listed).
- **By car:** that car's best lap on every layout it has driven.
- **Class filter:** E … X, from the car's PI when the lap was set.
- **Lap history** per car and track. Delete laps you don't want counted, or keep only the last
  *N* laps per car and track (the fastest always stays).
- **Lap compare:** every lap is recorded with its telemetry. Pick two laps (any car, same track) and
  see them on a track map with moving markers, plus charts of the time gap, speed, throttle, brake,
  gear, RPM, steering and G-forces along the lap.
- **Invalid laps are detected:** a cut-track lap that the game refuses as its best is marked
  *invalid* and never counts as a best time ([how](#invalid-laps)).
- **Live header:** current, last, session best and personal best lap, plus a "new PB" banner.
- **Starts and stops with the game** when launched from Steam (optional).
- **Works next to SimHub** or other dashboards by forwarding the telemetry.

## Download and install

1. Download **`ForzaLeaderBoard-Setup-<version>.exe`** from the [latest release](../../releases/latest).
   The release also has a `.zip` with the setup and the documents.
2. Run it. It installs for your Windows user only, so no admin rights are needed.

   Windows may show **"Windows protected your PC"** because the installer isn't code-signed (that
   costs money, and this is a free hobby project). Click **More info → Run anyway**. You can compare
   the file with the SHA-256 checksum on the release page if you want to be sure it's the original.

Requirements: Windows 10 or 11 (64-bit) and Forza Motorsport (2023) on PC. Nothing else to install.

To uninstall: Windows **Settings → Apps → Installed apps → Forza Leaderboard → Uninstall**. If you use
Steam auto start, clear the Launch Options first (see below). The uninstaller asks whether to keep
your lap times.

## Setup

### 1. Turn on telemetry in the game

In Forza Motorsport: **Settings → Gameplay & HUD**, scroll to **UDP Race Telemetry**:

| Option | Value |
|---|---|
| Data Out | On |
| Data Out IP Address | `127.0.0.1` |
| Data Out IP Port | `5300`, or whatever *Listen port* you set in the leaderboard's Settings |

Start the leaderboard and drive. Each completed lap is saved automatically.

### 2. Optional: start it automatically with the game (Steam)

1. In the leaderboard, open **Settings** and click **Copy** under *Auto start with Forza*.
2. In Steam, right-click **Forza Motorsport → Properties → General → Launch Options** and paste. It
   looks like `"C:\…\ForzaLeaderBoard.exe" --launch %command%`.

From then on, starting the game from Steam opens the leaderboard minimized, so it doesn't take focus.
The game is always started first, so a problem in the leaderboard can never stop the game. If the
leaderboard is already open, it keeps recording and no second copy opens.

When you quit the game, the leaderboard closes too. To keep it open and look at your times, untick
**Close the leaderboard when the game exits** in Settings. When you quit the game, the leaderboard
then reopens itself outside Steam (the window refreshes once and *This session* starts empty), so
Steam shows Forza as stopped while the leaderboard stays open.

To stop auto start, clear the Launch Options field. If you reinstall or move the app, copy the
option again, because it contains the program's location.

### 3. Optional: use SimHub or another dashboard too

Only one program can receive the game's telemetry port. Point the game at the leaderboard, then in
the leaderboard's Settings tick **Forward packets to another app** and enter the other program's IP
(usually `127.0.0.1`) and port.

The full user guide, including troubleshooting, is in [docs/HowTo.txt](docs/HowTo.txt). It's also
installed with the app, in its Start menu folder.

## Invalid laps

Forza's telemetry has no "lap invalid" flag. But the game never takes an invalid lap as its session
best lap. So when a lap is **faster** than the game's best lap and the game doesn't take it as the new
best, the leaderboard marks it **invalid**. It stays in the lap history (in red) but never counts as a
best time or PB. This was checked against a real recording: clean lap, then a faster cut lap, then
a clean lap.

It can't catch:

- an invalid lap that is **slower** than your best (the game's best doesn't change either way; such
  a lap can't become a best, and you can delete it from the history), or
- an invalid **first** lap of a session, when there's no best lap to compare with yet.

Other notes:

- **Rewind:** if you rewind back over the line and cross again, the new time replaces the old one, as
  in the game.
- Laps are only recorded while the leaderboard is running.

## Your data and privacy

The app doesn't connect to the internet and collects nothing. It only reads the telemetry the game
sends through its own Data Out setting; it doesn't touch game files and isn't a cheat. It listens on
`127.0.0.1` only, so other devices on your network can't reach it. The only data it sends anywhere
is the optional forwarding you set up yourself. It needs no admin rights.

Everything stays in `%LOCALAPPDATA%\ForzaLeaderBoard`:

- `leaderboard.db`: all your laps, their telemetry traces and any names you entered (copy it to back
  up your times).
- `settings.json`: ports and options.
- `tracks.csv` / `cars.csv` (optional): add tracks or cars released after this version, in the same
  format as `src/ForzaLeaderBoard.Core/Catalog/Data/*.csv`. You can also right-click an unknown
  track or car in the app to name it.

## License and legal

The code is MIT licensed, see [LICENSE](LICENSE). Bundled components and their licenses are in
[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt), and [DISCLAIMER.txt](docs/DISCLAIMER.txt) covers the
warranty and the app's unofficial status. As a fan tool for a Microsoft game it must stay free:
Microsoft's rules don't allow selling it or adding ads.

Forza Motorsport © Microsoft Corporation. Forza Leaderboard was created under Microsoft's
"[Game Content Usage Rules](https://www.xbox.com/en-US/developers/rules)" using assets from Forza
Motorsport, and it is not endorsed by or affiliated with Microsoft.

Car and track names come from the MIT-licensed lists of
[bluemanos/forza-motorsport-car-track-ordinal](https://github.com/bluemanos/forza-motorsport-car-track-ordinal).
Car, manufacturer and track names are trademarks of their respective owners.

---

## Building from source

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows. The app is WPF
on .NET 10 (LTS) with SQLite (Microsoft.Data.Sqlite), tested with xUnit.

The release exe is self-contained: it carries its own .NET runtime and SQLite, so security patches to
those only reach users through a new release. Rebuild and publish a release when .NET or SQLite ship
security fixes (`dotnet list src/ForzaLeaderBoard.App package --vulnerable --include-transitive`
checks the packages).

```powershell
dotnet run --project src/ForzaLeaderBoard.App                  # run (debug)
dotnet test                                                    # unit tests
dotnet publish src/ForzaLeaderBoard.App -c Release -o publish  # → publish\ForzaLeaderBoard.exe (single self-contained file)
```

`--data <folder>` makes the app use another data folder, which is handy for testing without touching
your real laps.

### Installer and release bundle

```powershell
winget install JRSoftware.InnoSetup     # once
powershell -File installer\build.ps1    # publishes, then builds the setup and the zip
```

This creates `installer\Output\ForzaLeaderBoard-Setup-<version>.exe` and
`installer\Output\ForzaLeaderBoard-<version>.zip` (setup, guide, disclaimer, license, notices and a
SHA-256 checksum). The version comes from `<Version>` in `src/ForzaLeaderBoard.App/ForzaLeaderBoard.App.csproj`.
Upload both to a GitHub release; build output isn't committed to the repo.

The setup installs per user into `%LOCALAPPDATA%\Programs\Forza Leaderboard`. It asks to accept the
disclaimer, shows the guide, adds a Start menu folder (app and guide), an optional desktop icon and an
Apps entry, and closes a running copy first. Installing a newer version upgrades in place.

### Where the data comes from

Forza Motorsport doesn't write lap times anywhere on disk (`media\base\db\gamedb.slt` is encrypted),
so the only source is the game's **Data Out** UDP telemetry. The app reads the 331-byte FM (2023)
"Car Dash" packet, which includes `CarOrdinal`, `TrackOrdinal`, `LapNumber`, `LastLap`, `BestLap` and
PI, plus position, speed, RPM, pedals, gear, steering and acceleration for the lap telemetry traces.

### Developer tools

Simulate laps without the game:

```powershell
dotnet run --project tools/ForzaLeaderBoard.Simulator -- --port 5300 --track 530 --car 2368 --pi 998 --laps 3 --lap 20
```

Record raw telemetry for analysis, e.g. to compare a valid and an invalid lap. Tick *Forward packets*
to `127.0.0.1:5301` in the app's Settings, then:

```powershell
dotnet run --project tools/ForzaLeaderBoard.Capture -- --port 5301 --out D:\captures      # Ctrl+C to stop
dotnet run --project tools/ForzaLeaderBoard.Capture -- --from D:\captures\capture-….bin   # analyse again later
```

It prints LastLap/BestLap at every lap boundary and writes a `.bin` (raw packets) and a `.csv` (every
Car Dash field, one row per packet).

The app also has CSV export and an importer for JSON telemetry logs. Their buttons are hidden in the
UI for now (`Visibility="Collapsed"` in `MainWindow.xaml`).
