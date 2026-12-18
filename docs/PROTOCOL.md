# How the two copies talk to each other

This describes the link between the two copies of a game without assuming C#, so a mod written in another
language (Lua, GDScript, C++) can speak it. The C# version is `plugin/LinkedCoop.BambooRonin/Core/Link.cs`.

## Start options

The app starts each copy with these on its command line. A mod reads the ones it knows and ignores the rest.
A copy started without `--coop-player` is not a co-op copy, and the co-op mod must do nothing in it.

| Option | Value | Meaning |
| --- | --- | --- |
| `--coop-player` | `1` or `2` | 1 is the host, 2 is the guest. |
| `--coop-port` | number | TCP port for the link. Default 47810. |
| `--coop-input` | `kbm` or `pad` | The only kind of device this copy listens to. |
| `--coop-pad` | `1` to `4` | Which controller this copy reads. Left out = the first connected one. |
| `--coop-monitor` | `1`, `2`, ... | Screen to fill: the main screen is 1, the others follow from left to right. |
| `--coop-music` | `0` to `1` | Music volume. Only given to player 2. |
| `--coop-fps` | number | Most frames a second. Left out = the game's own setting. |
| `--coop-graphics` | `medium` or `low` | Turn the graphics down. Left out = the game's own settings. |

Unity's `-logFile <path>` is also passed. `--coop-bot` and `--coop-autostart` are test aids the app never sends.

## Connection

- TCP on `127.0.0.1` only. Nothing leaves the PC.
- Player 1 listens on the port; player 2 connects to it.
- Either side keeps trying every 500 ms until the other is there, and again after the link drops.
- Turn off send delay (`TCP_NODELAY`).
- There is no greeting and no version check: both copies run the same mod from the same folder.

## Frames

Everything sent is a frame:

| Bytes | What |
| --- | --- |
| 4 | Length of the payload, signed 32-bit, little-endian. Does not count these 4 bytes or the type byte. |
| 1 | Message type. |
| length | Payload. |

A length below 0 or above 64 MiB (67,108,864) is an error: close the connection and reconnect.
A message with nothing to say has length 0.

## Values inside a payload

Payloads are written with .NET's `BinaryWriter`, field after field, with no names and no padding:

| Kind | Bytes |
| --- | --- |
| byte, bool | 1 (bool is 0 or 1) |
| 16-bit, 32-bit, 64-bit whole numbers | 2, 4, 8, little-endian |
| float, double | 4, 8, IEEE 754, little-endian |
| text | Its UTF-8 length in bytes as a 7-bit-encoded number (low 7 bits first, top bit set while more follow), then the UTF-8 bytes |

A position or a rotation is its floats one after another (x, y, z, and w for a rotation).

## Message types

A type number only has meaning inside one game's mod. Each mod numbers its own, starting at 2.

- `250` and `251` are never sent. `Link.cs` uses them inside one copy to tell the game "connected" and "disconnected".
- Keep new types below 250.

The fields of each message are defined where it is sent and read in that mod's source.

### Bamboo Ronin (`plugin/LinkedCoop.BambooRonin/Game`)

| Type | Name | File |
| --- | --- | --- |
| 2 | State | `Session.cs` |
| 3 | ToMenu | `Session.cs` |
| 4 | Cut | `Session.cs` |
| 5 | Regrow | `Session.cs` |
| 6 | Currency | `Session.cs` |
| 7 | Upgrade | `Session.cs` |
| 8 | Ability | `Session.cs` |
| 9 | Pose | `Session.cs` |
| 10 | Quit | `Session.cs` |
| 11 | Add (pickup) | `PickupSync.cs` |
| 12 | Remove (pickup) | `PickupSync.cs` |
| 13 | Uproot | `Session.cs` |
| 14 | Start (next run) | `NextRun.cs` |
| 15 | Shrines | `NextRun.cs` |

### Carpet Cleaning Simulator (`plugin/LinkedCoop.Carpet/Game/Session.cs`)

| Type | Name |
| --- | --- |
| 2 | SnapshotRequest |
| 3 | Snapshot |
| 4 | Spawn |
| 5 | Band |
| 6 | Complete |
| 7 | Remove |
| 8 | Money |
| 9 | Tick |
| 10 | Pose |
| 11 | Quit |
| 12 | Item |
| 13 | BubbleSpawn |
| 14 | BubbleRemove |
| 15 | BubbleCollect |
| 16 | BubbleState |
| 17 | BubbleMoves |

### Scritchy Scratchy (`plugin/LinkedCoop.Scritchy/Game/Session.cs`)

| Type | Name |
| --- | --- |
| 2 | SnapshotRequest |
| 3 | Snapshot |
| 4 | Table |
| 5 | Money |
| 6 | Cursor |
| 8 | Quit |
| 20 | ItemAdd |
| 21 | ItemRemove |
| 22 | ItemMove |
| 23 | Open |
| 24 | Hide |
| 25 | Use |
| 26 | CashOut |
| 27 | Buy |
| 28 | TrashItem |
| 29 | TrashTicket |

Types from 20 up are things a player did. Both copies count them, and Table and Money carry how many of player 2's
player 1 had handled, so player 2 ignores a correction that is older than its own last action.

### ForgeTax (`plugin/LinkedCoop.ForgeTax/Game/Session.cs`)

| Type | Name |
| --- | --- |
| 2 | Player |
| 3 | SwordPose |
| 4 | SwordState |
| 5 | BellAsk |
| 6 | BellYes |
| 7 | BellNo |
| 8 | Check |
| 9 | Quit |
| 10 | Ready |
| 11 | BellRung |

Each copy sends only its own swords (player 1 the odd numbers, player 2 the even ones). The bell ends the day for both:
the one who rings asks, the other says yes only when it is not busy and sees the same swords, and the asker rings first
and then tells the other copy to ring as well.
