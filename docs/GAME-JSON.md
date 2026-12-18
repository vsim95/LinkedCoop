# game.json

Each supported game has a folder `mods/<id>/` with a `game.json`. The app reads it to know how to set the game up
and start it. `Publish-App.ps1` zips that folder together with the built mod files.

```json
{
  "name": "Bamboo Ronin: The Last Cut",
  "version": "1.1.0",
  "minApp": "1.0.0",
  "testedBuilds": ["27255386"],
  "steamAppId": 5399320,
  "exe": "Bamboo Ronin.exe",
  "gameSubfolder": "",
  "linkedFolder": "BambooRonin",
  "loader": "bepinex5",
  "plugin": "LinkedCoop.BambooRonin.dll",
  "files": [
    { "from": "LinkedCoop.BambooRonin.dll", "to": "BepInEx/plugins/LinkedCoop.BambooRonin.dll" }
  ],
  "mods": [],
  "shares": "...",
  "afterStart": "..."
}
```

| Field | Meaning |
| --- | --- |
| `name`, `shares`, `afterStart` | Shown in the app. |
| `version` | The mod's version. Raise it for every release. |
| `minApp` | The oldest app version that can run this mod. |
| `testedBuilds` | Steam build numbers of the game this version was tested with. |
| `steamAppId`, `exe`, `gameSubfolder` | Which game, its exe, and the folder inside the Steam install that holds the exe if it is not the install folder itself. |
| `linkedFolder` | The game's folder under `%USERPROFILE%\LinkedCoop`. |
| `loader` | The mod loader the game needs. Left out = `bepinex5`. |
| `plugin` | The co-op mod's file. The build script finds the project by this name, and app versions up to 1.1.0 use it instead of `files`. |
| `files` | The co-op mod's files and where each goes. Left out = `plugin` into `BepInEx/plugins`. |
| `mods` | Extra mods for this game. Left out or empty = none. |

## loader

| Value | What it is |
| --- | --- |
| `bepinex5` | BepInEx 5, for Unity games built with Mono. |
| `bepinex6-il2cpp` | BepInEx 6 (a fixed test build), for Unity games built with IL2CPP. Needs app 1.2.0. |
| `bepinex6-il2cpp-v107` | A newer BepInEx 6 build, for IL2CPP games made with Unity 6.5 or later, which `bepinex6-il2cpp` can't read. Needs app 1.3.0. |
| `none` | The game needs no loader; nothing is downloaded. |

A new loader is added in `launcher/LinkedCoop.Launcher/ModLoader.cs` with its download address and sha256.

`bepinex6-il2cpp-v107` is not a release of either project, so its zip is kept on this project's `mods` release. It is
BepInEx at commit dbc82f0 built against Il2CppInterop 1.6.0-ci.1191 (from that project's own CI packages), with Cpp2IL
2022.1.0-development.1772 and one change in BepInEx: the Unity version passed to Il2CppInterop's generator is set as
`UnityVersion = unityVersion`. Replace it with an official build once one newer than be.793 comes out.
A mod whose loader the app does not know is shown as needing a newer app.

BepInEx 6 prepares itself the first time it meets a game version. The app starts one hidden copy with `--coop-prepare`
for that; the co-op mod must then write `coop-logs/prepared.txt` and close the game at once (see `LinkedCoop.Scritchy/Plugin.cs`).

## files

- `from` is a path inside the mod's folder (and its zip).
- `to` is a path inside the game folder. It must be relative, must stay inside the folder, and must not land in one
  of the game's own folders: those are links to the Steam install, which the app never changes.

The app keeps a list of what it placed (`linkedcoop-files.txt` in the linked game folder) and removes files that
are no longer wanted, for example after a mod update drops one.

## mods

```json
"mods": [
  {
    "id": "bigger-bamboo",
    "name": "Bigger bamboo",
    "description": "Bamboo grows twice as tall.",
    "files": [
      { "from": "extras/BiggerBamboo.dll", "to": "BepInEx/plugins/BiggerBamboo.dll" }
    ]
  }
]
```

"Play as" in the app decides which files are in the game folder when it starts:

| Play as | Co-op mod's `files` | Every extra mod's `files` | Copies started |
| --- | --- | --- | --- |
| Co-op | yes | no | 2 |
| Co-op with mods | yes | yes | 2 |
| Single player with mods | no | yes | 1, with no `--coop-*` options |

A ready-made file of an extra mod can sit in `mods/<id>/` (for example `mods/bamboo-ronin/extras/`); the build
script copies the whole folder into the zip. A listed file that is not there is taken from the co-op mod's build output.
