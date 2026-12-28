# Long Dark story mods

Ten free mods by **Sondredd** for the Story mode (Wintermute) of The Long Dark. They were written with Claude, an AI model.

| Folder | Version | What it does |
|---|---|---|
| `Scavenging` | 2.10.3 | Outlines loot in rarity colours, sorts the backpack, adds a skills page |
| `MapMarkers` | 2.14.8 | Places, markers and roads on the map. **Its data and source contain story spoilers** |
| `HomeStorage` | 1.10.2 | Shared storage at home, quick stack, drying racks |
| `Journeys` | 1.6.12 | Travel along the map's roads, with costs, events and ambushes. Needs Map Markers |
| `StoryTweaks` | 1.10.3 | Auto walk, a clock, numbers on the status page, a warmer torch |
| `SleepPreview` | 1.2.1 | Shows what a sleep will do before you lie down |
| `FasterActions` | 1.1.1 | Shortens the waiting in the game's actions |
| `SaveSnapshots` | 1.1.1 | Copies your saves each time the game starts |
| `ModsPage` | 1.1.2 | A Mods page in the game's Options with the settings of every mod |
| `Cheats` | 1.7.9 | A menu of cheats. Everything is off at every start |

They are made for Story mode. Nobody has run them in Survival. The newest versions are still being tried in the game, so expect rough edges and keep a copy of your saves.

## Build

1. Install [MelonLoader](https://melonwiki.xyz/) 0.7.2 on `tld_dlc\wintermute\tld.exe` in the game's folder, and start Story mode once so that it makes its files.
2. Install the .NET 8 SDK or newer.
3. Set your game folder in `Directory.Build.props`.
4. Run `dotnet build Scavenging -c Release`, with the folder of the mod you want.
5. Copy the mod's DLL from `bin\Release\net6.0` to `tld_dlc\wintermute\Mods`. Scavenging's file is called `ItemOutlines.dll`.

`Journeys` and `Cheats` share a few files with `MapMarkers`, so keep the folders next to each other.

## Fork it

You may change the mods and share your version, with credit to Sondredd. Don't sell them. The full terms are in [LICENSE.md](LICENSE.md).

## Not by Hinterland

The Long Dark is made by Hinterland Studio. These mods are not made, supported or endorsed by Hinterland, so please don't ask them for help with a modded game. The mods' folders hold no pictures or sounds taken from the game's files. The region maps are drawings made from the game's level data. `pictures` holds screenshots for the mod pages, some of them cropped or set behind a title; what they show of the game belongs to Hinterland.
