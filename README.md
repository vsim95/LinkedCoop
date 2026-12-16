# LinkedCoop

[![Join the Discord](https://img.shields.io/badge/Discord-Join%20the%20server-5865F2?style=for-the-badge&logo=discord&logoColor=white)](https://discord.gg/JkwSmmMqXV)

Play single-player Steam games in co-op on one PC.

LinkedCoop runs the game twice, one copy on each monitor, and links the two so you're both playing in the same world.

It's a fan-made tool, not connected to the developers of any game it supports. You need to own the game on Steam.

## Supported games

See [GAMES.md](GAMES.md), or just open the app. Each game needs its own mod, so the list grows one game at a time.

## What you need

- Windows 10 or 11
- Two monitors
- The game installed through Steam
- Keyboard and mouse plus a controller, or two controllers (Xbox-style)

## Getting started

1. Download `LinkedCoop-win-x64.zip` from the [latest release](https://github.com/vsim95/LinkedCoop/releases/latest) and unzip it.
2. Run `LinkedCoop.exe`. Windows will probably warn you about it because the app isn't signed. Click **More info**, then **Run anyway**.
3. Pick a game and click **Install mod**.
4. Pick a screen and controls for each player and click **Start co-op**.

## Will this mess with my game?

No.

- Your Steam install isn't changed. The app works from its own folder in `%USERPROFILE%\LinkedCoop`.
- Your normal saves aren't touched. Co-op uses separate saves that start as a copy of yours.
- Nothing goes online. The two copies only talk to each other on your PC.

## When a game updates

A game update can break its mod. If that happens the app tells you an updated mod is on the way, and offers it when it's out.

The app also checks for its own updates when it starts.

## Something not working?

Click **Open logs** in the app and attach those files to a [new issue](https://github.com/vsim95/LinkedCoop/issues).

## Building from source

You need the .NET 8 SDK and the supported games installed. Run:

```powershell
.\Publish-App.ps1
```

## Credits

Built on [BepInEx](https://github.com/BepInEx/BepInEx) and [Harmony](https://github.com/pardeike/Harmony).
Released under the [MIT licence](LICENSE). Game names and trademarks belong to their owners.
