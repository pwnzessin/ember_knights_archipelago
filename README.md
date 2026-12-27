# Ember Knights Archipelago

An unofficial [Archipelago](https://archipelago.gg) multiworld integration for **Ember Knights** (Doom Turtle / Twin Sails Interactive). It has two parts, and you need both:

| Part | What it is | Where it goes |
| --- | --- | --- |
| **Client plugin** (`EmberKnights.Archipelago-vX.Y.Z.zip`) | A BepInEx 6 (IL2CPP) plugin that connects the running game to an Archipelago server. | Your Ember Knights game folder. |
| **APWorld** (`ember_knights.apworld`, in its [own repository](https://github.com/pwnzessin/Ember_Knights_AP_world)) | The Archipelago world: items, locations, logic and YAML options. | Your Archipelago installation, to generate seeds. |

The client plugin is on this repository's [Releases page](../../releases). The APWorld is in its own repository because Archipelago requires a world to live in a separate repository from the mod: get `ember_knights.apworld` from its [Releases page](https://github.com/pwnzessin/Ember_Knights_AP_world/releases). Both carry the same version number, and you should use the same version of each.

> **Status: v1.7, experimental.** Single-player campaign. Co-op is not tested, and Boss Rush and Daily Dungeon are outside the tested scope. DLC support is new and was built from the game's own data but not yet played through (see [DLC support](#dlc-support)). See [Known issues](#known-issues).

> **AI disclosure:** this project was basically fully vibe-coded; I only reviewed and tested the results in the game and inside of Archipelago lobbies. It has only been playtested a few times. Expect bugs, and any reports about issues you find are greatly appreciated.

**Not affiliated.** This is a fan project. It is not affiliated with, endorsed by, or supported by Doom Turtle, Twin Sails Interactive, or Archipelago. "Ember Knights" and related names belong to their owners. You need your own copy of the game, and no game files are included.

## Install

You need Ember Knights on PC (Steam), and Archipelago **0.6.8 or newer** to generate a seed. The client mod and the APWorld are installed separately.

### 1. Install the client mod (Windows, Steam)

1. Download `EmberKnights.Archipelago-vX.Y.Z.zip` from the [Releases page](../../releases) and **extract the whole zip** into a folder (right-click, Extract All). Do not run anything from inside the zip window.
2. **Close Ember Knights**, then double-click **`Install.bat`**.
   It finds your game through Steam, installs BepInEx and the mod, and asks for your server address, port and slot name. Press Enter to skip any question; you can set them later. If Windows shows a blue "Windows protected your PC" box, click **More info**, then **Run anyway**.
3. **Start Ember Knights from Steam.** The first start is slow (a minute or two) because BepInEx prepares files for the game on your PC. Wait for the main menu.
4. Load a **single-player** save. If you gave your connection details, the mod connects by itself. Otherwise press **F6**.

That is the whole install. To remove the mod, run `Uninstall.bat` (it keeps BepInEx and your saves), or `Install.bat -Uninstall -RemoveBepInEx` from a Command Prompt to remove BepInEx too.

What the installer changes: it adds BepInEx (`winhttp.dll`, `doorstop_config.ini`, and the `BepInEx` and `dotnet` folders) and `BepInEx/plugins/EmberKnights.Archipelago` to the game folder, and writes `BepInEx/config/com.emberknights.archipelago.cfg`. On a fresh install that config also gets the standard on-screen settings (the HUD log window on, scale 0.8, held for 10 seconds, 0.4 idle opacity; see [Plugin config](#plugin-config)). The installer only adds a setting that is not in the config yet, so an update never changes a value you already have. The BepInEx download is checked against a known SHA-256 before anything is installed. It never touches your save files. The script is plain text; open `Install-EmberKnightsArchipelago.ps1` in Notepad to read exactly what it does.

If the installer cannot find your game, run it from a Command Prompt with `Install.bat -GamePath "D:\path\to\EmberKnights"`. If the BepInEx download is blocked, download the zip it names yourself and add `-BepInExZip "C:\path\to\that.zip"`.

<details>
<summary>Manual install (if you already use BepInEx 6 IL2CPP, or are not on Windows/Steam)</summary>

1. Install **BepInEx 6 (Unity IL2CPP, 64-bit, `6.0.0-be.791` or newer)** into the game folder, the one containing `EmberKnights_64.exe`, so that `winhttp.dll` and a `BepInEx` folder sit next to it.
2. Start the game once and wait for the main menu, then close it. This generates the files BepInEx needs.
3. Copy the `BepInEx` folder from the mod zip into the game folder, merging folders. You should have `BepInEx/plugins/EmberKnights.Archipelago/EmberKnights.Archipelago.dll`.
4. Start the game once more, close it, then edit `BepInEx/config/com.emberknights.archipelago.cfg` (see [Plugin config](#plugin-config)).

</details>
### 2. Install the APWorld

1. Download `ember_knights.apworld` from the [APWorld repository's Releases page](https://github.com/pwnzessin/Ember_Knights_AP_world/releases), the same version as the plugin.
2. Put it in the `custom_worlds` folder of your Archipelago installation, or double-click it while the Archipelago Launcher is open. If you already have an older `ember_knights.apworld`, delete it first.
3. Restart the Archipelago Launcher.

### 3. Generate a seed

1. Write a YAML file with `game: Ember Knights` (see the APWorld's [YAML options](https://github.com/pwnzessin/Ember_Knights_AP_world#yaml-options)). In the Launcher, **Options Creator** can build one for you.
2. Generate the multiworld and host it, or upload it to archipelago.gg.
3. Note the **slot name** (the `name:` in your YAML), and the host and port of the room.

### 4. Connect in game

1. Open `BepInEx/config/com.emberknights.archipelago.cfg` and set `host`, `port` and `slot_name` (spelled exactly as in your YAML), plus `password` if the room has one. See [Plugin config](#plugin-config).
2. Start the game and load a **single-player** save.
3. Press **F6** to connect. **F7** disconnects and restores the base game's behavior.

Set `auto_connect = true` in the config if you want it to connect by itself a few seconds after the game starts.

Use a fresh save for a new seed. Every Ember Tree node sends its check at the moment you buy it, whatever the save already held, so nothing you buy can be missed. On the first connect of a new seed, every weapon mod that is already unlocked is recorded and is not sent as a check.

### Updating

Close the game, run `Install.bat` from the newer zip, and replace `ember_knights.apworld` with the newer one. Your settings and progress are kept. Keep the plugin and the APWorld on the same version, and generate a new seed after updating: a seed from an older APWorld can lack newer options, and a YAML that still sets an option that no longer exists generates with a warning, so delete or rename it. Settings in your config that the plugin no longer uses are harmless and can be deleted.

## What the mod does

- **Checks:** skill tablets, minibosses, bosses (with optional variants), Ember Tree upgrades, weapon mods (Ash upgrades), world-progress room milestones and relic orbs.
- **Items:** skills, relics, weapons, Heat Reduction, Archipelago Coins, Ash and traps.
- **Compendium:** restored in the hub from the start of a save.
- **Ember Tree:** upgrades cost Archipelago Coins, a separate balance shown under Ash in the top-left, with its own coin icon. The Ember you collect in runs is untouched, so the pre-run shop works as normal. While the Ember Tree is open it shows your coins in place of Ember, and your real Ember is put back when you close it.
- **Reverse Heat:** difficulty starts high and is lowered by Heat Reduction items (see the heat options below).
- **Relic orbs:** with the DLC, base and DLC orbs count in one sequence (`Relic Orb 01` to `63`), and Esper reveals the multiworld item for both. the check is sent the moment you take the orb, whether you pick it up yourself or leave it on the ground and let the game pull it to you when you leave the room. You still hand the orb to Esper, and her reveal shows what that orb's location really holds. If it is one of your relics you see that relic. If it is anything else, the overlay names the item and the player it is for.
- **Tooltips:** Ember Tree and Ash upgrades show an `AP:` line naming the item the check holds. On Ember Tree nodes it appears while the node can be bought, and stays after you buy it with a `(sent)` mark once its check has been sent.
- **Starting skills:** the seven standard skills and the ten tablet skills (with the DLC, its ten tablet skills too) form one pool of 17 (27 with the DLC). You start with a random number of them (see `starting_skills`), and every other skill is an item in the multiworld. The tablets stay checks either way, so a tablet sends its location whichever skills you started with. Seeds generated before this option existed keep working: they only ever gated the standard skills.
- **Starting relics:** the base game gives every new save 43 ordinary relics for free (Bone Plate, Meteor, Magic Tome and others), and the other 53 come from relic orbs. All of them form one pool (with the DLC, the ten DLC orb relics join it too). You start with a random number of them (see `starting_relics`), and every other relic is an item in the multiworld. The orb checks do not change, and the 43 formerly free relics add items only, no new locations. At least seven of your starting relics are always Common relics that need no category to appear, so the first relic selects have several relics to rotate through instead of repeating the same few. Seeds generated before this option existed keep those 43 relics unlocked.
- **Short relic selects:** a relic select (the "pick one of three" screen) rolls each card as Common about 84% of the time and only offers relics you could have, so a player who owns few relics can get one or two cards. While connected, a select that comes out short is topped up to three with relics you own that passed every one of the game's own checks. A select the game already filled is never touched. Turn it off with `fill_short_relic_selectors`.
- **First shop:** the first shop of a new save is scripted to always sell Bone Plate, Tainted Conduit and an Apple Pie. While connected, the two scripted relic slots are rolled normally from the relics you own instead. The free Apple Pie stays. Disconnecting (F7) restores the scripted shop.
- **DeathLink and traps:** optional. DeathLink can be sent on every death or only when a run is lost (`death_link_mode`, an option of the APWorld), which matters with the Ember Tree revive perk. Traps are Enemy Ambush, Boss Ambush and Praxis Arena. The enemies of an Enemy Ambush Trap appear spread out in a small grid, because nothing in the game collides and a stack on one spot would die to a single area attack. With `trap_enemies_any_world` on, each trapped enemy is drawn from every world your seed includes instead of copying the room's own enemies.
- **Title screen:** a small line on the title screen says `Archipelago Mod <version>` and whether you are connected, and as which slot. It never shows the server address. Turn it off with `title_screen_label`.
- **Overlay:** a status box shows connection state, heat and coins, with the latest Archipelago messages. See [HUD log window](#hud-log-window) for the optional in-game version.

## YAML options

The YAML options belong to the APWorld, so they are documented in its repository: [YAML options](https://github.com/pwnzessin/Ember_Knights_AP_world#yaml-options). That includes `goal`, `dlc`, the heat options, the starting skills, relics, weapons and coins, `traps`, `death_link` and `death_link_mode`. A seed carries its options to the plugin, so you only set them in the YAML.

## Plugin config

The file is `BepInEx/config/com.emberknights.archipelago.cfg`. BepInEx creates it on the first start and writes a comment above every setting.

| Section | Setting | Default | What it does |
| --- | --- | --- | --- |
| `Connection` | `host` | `archipelago.gg` | Server hostname or IP. |
| `Connection` | `port` | `38281` | Server port. |
| `Connection` | `slot_name` | `Player1` | Your slot name from the YAML. |
| `Connection` | `password` | empty | Room password, if any. |
| `Connection` | `auto_connect` | `false` | Connect shortly after the game starts. |
| `Gameplay` | `death_link` | `false` | DeathLink setting used only if the seed does not carry one. The seed also decides when it is sent (`death_link_mode`); a seed without that key sends on every death. |
| `Gameplay` | `starting_archipelago_coins` | `1` | Fallback used only if the seed does not carry one. |
| `Gameplay` | `extra_starting_weapons` | `1` | Fallback used only if the seed does not list starting weapons. |
| `Gameplay` | `heat_mode` | `random_assortment` | Fallback used only if the seed does not carry one. |
| `Gameplay` | `heat_reroll` | `every_run` | Fallback used only if the seed does not carry one. |
| `Gameplay` | `fill_short_relic_selectors` | `true` | Top a relic select that came out with fewer than three cards up to three, using relics you own that passed every game check. |
| `Visuals` | `title_screen_label` | `true` | Show the `Archipelago Mod` line and connection state on the title screen. Never shows the server address. |
| `Visuals` | `hud_log_window` | `false` | Experimental in-game log window (see below). |
| `Visuals` | `hud_log_scale` | `0.7` | Size of that window, 0.4 to 1.5. |
| `Visuals` | `hud_log_hold_seconds` | `6` | How long it stays in focus after a new message, 1 to 60. |
| `Visuals` | `hud_log_idle_opacity` | `0` | How visible it stays between messages. 0 hides it, 0.3 leaves it faint. |
| `Visuals` | `hud_log_focus_key` | `F8` | Focuses that window so you can scroll back through it. |
| `Diagnostics` | `relic_diagnostics` | `true` | Log relic orb activity and the first few relic selects, with what every game check said about each relic you own, to `LogOutput.log` (`[RelicDiag]` lines). |
| `Diagnostics` | `praxis_diagnostics` | `true` | Log what happens after a Praxis Arena Trap (`[PraxisDiag]` lines). |

The `Gameplay` settings are fallbacks for seeds that do not carry the value. For a current seed the YAML decides, and these have no effect.

The defaults in the table are the plugin's own. The installer starts a new config with a different on-screen look: `hud_log_window = true`, `hud_log_scale = 0.8`, `hud_log_hold_seconds = 10` and `hud_log_idle_opacity = 0.4` (the title line is on either way). It writes a value only when that setting is missing from the config, so it never overwrites a setting you have changed. A manual install, which skips the installer, gets the plugin's own defaults.

## DLC support

Set `dlc: true` in your YAML to include **Wrath of the Architect**. It is off by default, and you must own the DLC. What the DLC adds (checks, items, goals) and how the logic treats its worlds is described in the APWorld's [DLC support](https://github.com/pwnzessin/Ember_Knights_AP_world#dlc-support) section.

On the client side, the plugin reads the `dlc` slot value and then treats the DLC worlds (Mystic Forest, Inferno Bastille, Feudal Village, Utopic Labs and the Architect level) as run worlds: room milestones, the Boss Ambush Trap and the other traps work there as in the base game. A seed without `dlc` never touches the Hyper Gloves, the Ember Buster, DLC skills or DLC relics in your save.

Playing through the DLC worlds with a DLC seed has not been verified end to end. See [Known issues](#known-issues).
## HUD log window

Set `hud_log_window = true` to draw the Archipelago log on the game's own HUD instead of the plain box. It fades in when a message arrives and fades out a few seconds later. It is **experimental and off by default**.

- Press **F8** (`hud_log_focus_key`) to focus the window: it grows, stays visible and can be scrolled with the mouse wheel or PageUp/PageDown; Home and End jump to the oldest and newest line. Press F8 again to close it. The game keeps running and still receives your input.
- It is drawn locally on your own screen and sends nothing over the game's network, so it does not affect co-op.
- **Other players only see it if they run the mod too.** The game has no chat channel to carry it, and this plugin does not add one.
- If the window cannot be drawn or is not fully on screen, the original box stays.
- If it is too large or small, change `hud_log_scale`.

## Known issues

- **Ash from an item:** your Ash total updates (you can see it when buying), but the Ash number in the top-left HUD does not until the game refreshes it.
- **Starting skills:** gated standard skills in the Nexus shop and the in-run skill selector are untested.
- **Starting relics:** the first relic select was checked in a real run and only offered starting relics. Relics sold in shops other than the first one rely on the same unlock check, but were not looked at in play.
- **First shop:** the two scripted relic slots are rolled normally, and that was not checked in a real run. If Bone Plate or Tainted Conduit still show up in your first shop, please send `BepInEx/LogOutput.log`.
- **Praxis Arena Trap:** the Slow Hands, Laser Hands and Skill Disabler effects were tried in the Dark Forest only. Other worlds' rooms were not looked at, so an effect may still look wrong in a room layout that was not tried. The Skill Disabler is a beacon you kill, with no camera cutscene.
- **Combined goals** (`any_praxis_and_architect`, `arch_praxis_and_architect_reborn`): the goal logic is tested, but defeating The Architect or The Architect Reborn has not yet been seen to complete one in a real run. If you beat both bosses and the goal does not complete, please send `BepInEx/LogOutput.log` (the `[Goal]` lines say what the game reported).
- Co-op and online multiplayer are not tested.
- Boss Rush and Daily Dungeon are not covered.
- **DLC support has not been played through.** See [DLC support](#dlc-support) and the APWorld's [DLC section](https://github.com/pwnzessin/Ember_Knights_AP_world#dlc-support) for exactly what was and was not checked.

## Troubleshooting

- **Nothing happens when I press F6.** Check that `BepInEx/plugins/EmberKnights.Archipelago/EmberKnights.Archipelago.dll` exists and that `BepInEx/LogOutput.log` contains `Ember Knights Archipelago ... loaded`. If it does not, BepInEx is not loading plugins: start the game once with BepInEx installed and wait for the menu.
- **It will not connect.** Check `host`, `port` and `slot_name` in the config. The slot name must match your YAML exactly. The overlay shows the reason on connect failure.
- **Wrong or missing items.** Check that the APWorld you generated with and the plugin are both the newest versions, and generate a new seed.
- **Game or BepInEx errors.** Send `BepInEx/LogOutput.log`. It is the first thing to look at.
- Your progress is stored in `BepInEx/plugins/EmberKnights.Archipelago/state/`, one small file per multiworld session. A session is identified the way the Archipelago reference client identifies it: the room's seed name, your team and your slot name. Using the same slot name in a different room starts a fresh session and leaves the first room's progress alone, and returning to the first room picks it up again. The host and port are not part of that identity, so a room that moves to a new port keeps its progress. Do not share or commit these files.

## Build from source

This is for developers. Players only need the Releases page.

`build.ps1` expects a local toolchain under `tools/` that is **not** in this repository (see `.gitignore`):

| Path | What it is |
| --- | --- |
| `tools/bepinex/` | BepInEx 6 IL2CPP distribution |
| `tools/interop/assemblies/` | Interop assemblies BepInEx generated from your own game install (`BepInEx/interop`) |
| `tools/dotnet/` (optional) | A .NET SDK; otherwise a system `dotnet` is used |

```powershell
.\build.ps1            # compile + package the plugin into build/
.\build.ps1 -Install   # also copy the plugin into the game folder
dotnet test tools\ClientTests   # pure-logic client unit tests
```

`build.ps1 -Install` treats the **parent directory of this repository** as the game folder. To use `-Install`, clone the repo directly inside the game folder (for example `...\EmberKnights\ArchipelagoMod`), or edit `$projectRoot` in the script. Without `-Install`, the build only writes to `build/`.

The Archipelago world has its own repository, [Ember_Knights_AP_world](https://github.com/pwnzessin/Ember_Knights_AP_world), with its own build and tests. This repository does not build the `.apworld`.

`src/EmberKnights.Archipelago/catalog.json` is a **copy** of the world's `ember_knights/catalog.json`, embedded in the plugin so ids and names agree with the world. The world's repository owns the file. It contains only IDs and display names (no descriptions or localized prose). To change it, edit it in the world's repository first, copy it here, and update `WorldCatalogSha256` in `tools/ClientTests/Tests.cs` in the same commit: a test fails if the embedded file and the pinned hash disagree. The scripts that produced its progression sections read the game's asset files directly and are not included; to update it after a game patch, use `tools/RelicDump` (an in-game BepInEx dumper) and edit `catalog.json` by hand or with your own extraction.
### What this repository does not contain

No game code, game assets, or data extracted from the game: no game binaries, no recovered or decompiled assemblies, no extracted ScriptableObject dumps or localization text, and no BepInEx or Archipelago distribution files. The plugin compiles against assemblies that BepInEx generates from **your own installed copy** of the game. The only artwork shipped is `Assets/archipelago_coin_32.png`, an Archipelago-style coin icon.

### Layout

```
src/EmberKnights.Archipelago/ BepInEx client plugin (catalog.json in it is a copy of the world's)
installer/                    Install.bat + PowerShell installer, uninstaller, packaging and installer tests
tools/ClientTests/            xUnit tests for pure logic (no game needed)
tools/RelicDump/              in-game relic definition dumper (needs the game)
tools/HeatProbe/              in-game read-only difficulty snapshot (F9)
tools/IntegrationHarness/     in-game integration test harness
tools/*.py                    catalog check helpers
build.ps1                     build entry point
```

## License

No license has been chosen yet. Until one is added, all rights are reserved by the author. Add a `LICENSE` file before accepting contributions.
