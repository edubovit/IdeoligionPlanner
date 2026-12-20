# Ideoligion Planner

Design ideoligions in RimWorld's main menu, assign them to factions and save the whole lineup for your next colony. Each faction gets its faith before the game generates its leader.

**RimWorld 1.7** · [Download ZIP](https://github.com/edubovit/IdeoligionPlanner/archive/refs/heads/main.zip) · Requires **Ideology** and [Harmony](https://steamcommunity.com/sharedfiles/filedetails/?id=2009463077)

![Starting factions and their assigned ideoligions](docs/lineup.png)

## Install

1. Extract the ZIP into `RimWorld/Mods/`. The compiled mod is included. Check that you have `Mods/IdeoligionPlanner-main/About/About.xml`.
2. In **Mods**, enable **Harmony** before **Core** and **Ideoligion Planner** after Ideology and your other expansions. Restart RimWorld.
3. Choose **Ideoligions** just below **New colony** or in the upper-right corner of **Create world**.

The planner controls are in English. The editor, faction labels and belief descriptions use the game's language.

## Build a library

Choose **Library → New ideoligion** and pick a faction type. The planner opens a random draft in the usual RimWorld editor with that faction's restrictions. To design a fluid faith, pick a player faction and choose **New fluid draft**.

**Save as new** writes a standard `.rid` file. Its file name can differ from the in-world name. **Update library** asks before overwriting an existing file. You can also search your existing RimWorld presets by name or meme.

![Library with preset search and the game’s full ideoligion preview](docs/library.png)

## Plan a world

Open **Lineups → Starting factions** and choose a preset for each row. Two civil outlander unions can have separate beliefs. Give them the same preset and their members will follow one shared faith.

- **Show hidden factions** reveals the two Ancient factions and, with Odyssey, the Salvagers.
- **Fill gaps** suggests compatible presets, favouring less-used ones. **Vanilla** leaves a row under RimWorld's control.
- **Show incompatible** explains why a preset doesn't fit. Required and prohibited memes follow the game's NPC loader. You can confirm additional mismatches such as culture, ritual technology or role apparel for starting factions.
- **Edit → Apply to setup** changes a shared draft for everyone using it in this lineup. **Split off** makes a separate branch for one row. **Duplicate** in the library creates an independent preset.

**Save lineup** stores the working setup by name. Library entries stay linked by file name. Local edits are embedded when you save a lineup, so they can be used again without changing the original files. The main menu assumes a player colony until you choose a scenario.

## Start a colony

1. On **Create world**, choose **Ideoligions → Load lineup**. **Apply** maps entries to the current roster by type and occurrence. **Restore** also recreates the human roster, preserving required and non-human factions. Check the preview.
2. Review missing presets and choose **Apply to world**. Click **Generate** as usual. **Reset factions** or **Reset all** on the world screen clears the applied lineup. If you add factions afterwards, reopen the planner to review the new rows.
3. If you suggested a player faith, choose **Review lineup** at the bottom of **Choose your ideoligion**. Confirm it in the normal editor or choose something else. Choosing **Ideology system inactive** replaces the assignments and disables the pools after confirmation.

On the later vanilla screen, edits to a shared faith affect its followers. To keep your colony independent, split off a branch before generation. Fluid presets are for the player; the picker offers a fixed copy for NPCs.

## Future groups and saves

**Lineups → Future groups** gives new factions a choice of one or more compatible fixed faiths per type. Leave all pools empty for normal RimWorld selection. When any pool is configured, a new eligible group tries its pool, then a compatible faith already in the world, then fresh generation. Quests can impose stricter rules. For example, refugee hospitality excludes some charity and proselytizing precepts, and relic pilgrims follow their relic even if their group has another faith.

Presets live in `Ideos/` and named lineups in `IdeoligionPlanner/` under the RimWorld save-data directory. Back up both to reuse your designs on another computer. Only use files from sources you trust. Renaming or deleting a linked file breaks that link for future starts.

Existing colonies do not read these files. Active faiths use normal RimWorld data. Saves with future pools carry their own unused presets and references in an optional XML section. Keep the mod enabled to retain those rules. If you remove it, RimWorld may warn about the mod list change. Resaving without it drops the pools and unused presets. Keep a separate save before changing mods; any DLC or mods defining content in active faiths are still needed.

## Compatibility

Tested on **RimWorld 1.7.5041** with Ideology alone and with Royalty, Ideology, Biotech and Odyssey. Tests covered shared and independent faiths, regenerating the world, starting with Create a Colonist, quest factions, and reloading with and without the planner.

## Build from source

With the .NET 10 SDK, a checkout in `RimWorld/Mods/` and Harmony in the same Steam library, run this from the repository root:

```sh
dotnet build Source -c Release
```

For other layouts, pass `-p:GameDir="path/to/RimWorld"` and `-p:HarmonyDll="path/to/0Harmony.dll"`. The [project](Source/IdeoligionPlanner.csproj) writes the mod to `1.7/Assemblies/IdeoligionPlanner.dll`. Game and Harmony assemblies are local references only.

---

An unofficial community mod by edubovit. RimWorld and the game artwork shown in the screenshots belong to Ludeon Studios.
