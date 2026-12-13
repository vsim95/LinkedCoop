# LinkedCoop

Play single-player Steam games together on one PC: two copies of the game, one per screen, with their worlds linked.

LinkedCoop starts a game twice, puts one copy on each monitor, gives each player their own controls, and keeps the
two copies in step with a small mod made for that game. It is meant for two people on one PC who want to
play a game that has no co-op of its own.

> This is a fan project. It is not affiliated with, or endorsed by, the developers or publishers of the games it supports.
> You need to own each game on Steam. LinkedCoop contains no game files.

## Supported games

| Game | What is shared |
| --- | --- |
| Bamboo Ronin: The Last Cut | Cut bamboo, coins, upgrades and abilities. Player 2 joins player 1's run automatically. |
| Carpet Cleaning Simulator | Carpets, every cleaning stroke, bubbles, fans and the hydrant, money and the day's timer. Tools, skills, upgrades and level-up picks are each player's own. |

Every game needs its own mod, written and tested by hand, so the list grows one game at a time.
The app shows the current list and downloads only the mods you ask for.

## What you need

- Windows 10 or 11, 64-bit
- Two monitors
- Steam, with the game installed
- Keyboard and mouse plus one controller, or two controllers (Xbox-style / XInput)
- The [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) (Windows offers to get it if it is missing)

## How to use it

1. Download `LinkedCoop-win-x64.zip` from the [latest release](https://github.com/vsim95/LinkedCoop/releases/latest) and unzip it anywhere.
2. Start `LinkedCoop.exe`. Windows may show "Windows protected your PC" because the app is not code-signed: choose **More info**, then **Run anyway**.
3. Pick a game and press **Install mod**.
4. Choose a screen and controls for each player, then press **Start co-op**.

Closing player 1's game closes player 2's as well.

## Good to know

- **Your Steam install is never changed.** The app builds a separate "linked game folder" in `%USERPROFILE%\LinkedCoop` that points at the game's files and adds the mod there.
- **Your normal saves are not touched.** Each player gets a separate co-op save, started as a copy of your normal one.
- **Only player 1's copy talks to Steam**, so achievements are earned once.
- **The link never leaves your PC.** The two copies talk to each other over a local connection only.
- **Game updates can break a mod.** When Steam updates a game past the version its mod was tested with, the app says a mod update is pending.
- **Updates.** The app checks this page for a newer version when it starts and offers to install it. The only things it downloads are its own updates and mods from this project, and the BepInEx mod loader from the BepInEx project.

## How it works

- **The app** (`launcher/`, C#, Windows Forms) finds your Steam games, prepares the linked game folder and starts both copies.
- **[BepInEx](https://github.com/BepInEx/BepInEx)** is an open-source mod loader for Unity games. It is what lets the game load the mod. The app downloads it from the BepInEx project the first time it is needed.
- **The mods** (`plugin/`, C#) run inside each copy. They watch what a player does to the shared things, tell the other copy over a local connection, and repeat there what the other copy reports.

## Building it yourself

You need the .NET 8 SDK, and each supported game installed and started once through the app.

```powershell
.\Publish-App.ps1
```

This builds the app and the mods into `dist`, rewrites `catalog.json` and installs everything on this PC.

### Releasing

1. Raise the version in `mods/<game>/game.json` (a mod) or in `launcher/LinkedCoop.Launcher/LinkedCoop.Launcher.csproj` (the app), and run `.\Publish-App.ps1`.
2. A mod: upload `dist\mods\<game>-<version>.zip` to the release named `mods`, then commit and push `catalog.json`.
3. The app: create a release tagged `v<version>` with `dist\LinkedCoop-win-x64.zip` attached.

`testedBuilds` in a game's `game.json` lists the Steam build numbers of the game the mod is known to work with.

## Credits and licence

LinkedCoop is released under the [MIT licence](LICENSE).
It relies on [BepInEx](https://github.com/BepInEx/BepInEx) and [Harmony](https://github.com/pardeike/Harmony), which have their own licences.
All game names and trademarks belong to their owners.
