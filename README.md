# Settlement Stats

Settlement Stats is a Timberborn mod that gets more out of the game's Manage settlement window. Find the building that is short of workers, see which buildings use a good, check your power networks and sort your automations, all in one place.

[Steam Workshop page](https://steamcommunity.com/sharedfiles/filedetails/?id=3859468445) · [All my Timberborn mods](https://github.com/IsaacMujica/timberborn-mods)

![The Good flow tab, listing the buildings that store, use and make each good](screens/02-good-flow.jpg)

## What it does for players

- Search and filter goods, buildings and beavers.
- See where each good is stored, used and made.
- See every power network with its production, demand and batteries.
- See all your automations in one list.
- Point at a good to see its recipes.

## Requirements

- Timberborn 1.1.2.9 or newer
- [Harmony](https://steamcommunity.com/sharedfiles/filedetails/?id=3284904751) 2.4.1 or newer
- [Better Statistics](https://steamcommunity.com/sharedfiles/filedetails/?id=3863612334) 0.3.1.0 or newer
- Optional: [Mod Settings](https://steamcommunity.com/sharedfiles/filedetails/?id=3283831040) 1.1.1 or newer, for the switches

It is safe to add to or remove from an existing save, because it changes nothing in your saves.

## How it works

This describes version 0.8.4.

### Who holds the filters
Better Statistics gives the Manage settlement window one shared filter section. While that section is on, it holds the search and filters of the game's own tabs: Goods statistics, the building tabs and Population. Settlement Stats keeps its own filters as a backup. They come back when the filters of Better Statistics are off or the mod is missing. The Good flow, Power stats and Automations tabs always use Settlement Stats' own controls.

### Goods statistics
A text filter, buttons for each group of goods, and a switch that hides idle goods.

### Good flow tab
For each good, it lists which buildings hold it, consume it and produce it, with bars. Sort by name, or by the amount in buildings, stockpiled, carried or processing.

### Building tabs
Show only paused buildings, buildings with status issues, or understaffed ones. Sort by name, workers, free slots, capacity, issues, district, road distance to the district center, or productivity.

### Population tab
Search names and statuses, filter by type, employment and issues, sort by name, age or issues, and collapse groups. Children are kept apart from unemployed workers.

### Recipe tooltips
They appear on goods in the statistics icons, the Good flow tab and building inventories, and show the recipes of your faction's buildings.

### Power stats tab
Production, demand, batteries and every power network. Click a group to list its buildings, or a building to move the camera to it.

![The Power stats tab](screens/06-power-stats.jpg)

### Automations tab
Every automation, grouped by what it measures, with tags in the building panel and buttons to move and copy.

![The Automations tab](screens/07-automations.jpg)

## Settings

With Mod Settings installed:

- An on/off switch for each feature above. All are on by default, and a change applies the next time a save is loaded.
- **Knowledge tab (Beaver Library):** on by default. The tab only appears while the Beaver Library mod is loaded, so without that mod the switch does nothing.
- **Group +/- buttons:** Auto (TImprove 4 UI's buttons when it is installed, otherwise ours), Settlement Stats, or TImprove 4 UI. A change applies at once.
- **Log performance:** writes the time each part takes to `Player.log`. Off by default.

Without Mod Settings, every feature is on and the +/- choice is Auto.

## Works with other mods

- Works with and without [TImprove 4 UI](https://steamcommunity.com/sharedfiles/filedetails/?id=3472334132), which also changes the building tabs. Without it, Settlement Stats adds its own +/- buttons to collapse groups.
- Tested together with Goods Statistics, Mod Settings, Minimap, Automation Tools, Natural Resources Tweaks, [Moddable Tool Groups](https://steamcommunity.com/sharedfiles/filedetails/?id=3612110827), [CustomTools](https://steamcommunity.com/sharedfiles/filedetails/?id=3619414212), X-Ray, [Moddable Timberborn](https://steamcommunity.com/sharedfiles/filedetails/?id=3578009707), Building Blueprints, Build Queue and [T3MP](https://steamcommunity.com/sharedfiles/filedetails/?id=3756656421) on a large Folktails save. No problem appeared.
- If you turn TImprove 4 UI off, keep [TimberUi](https://steamcommunity.com/sharedfiles/filedetails/?id=3430626620) on: Moddable Timberborn needs it.

## Known limits

- English and Spanish text. Some header and help lines in the tabs are still English in the Spanish version.
- Tested mainly on one large Folktails save.

## Build it yourself

You need PowerShell 7, the .NET SDK, your own copy of Timberborn and the Harmony mod. The game's files are not included here. The build runs offline, checks the result against your installed game and writes to `staging/`, never to the Mods folder.

```powershell
pwsh -File scripts/Build-Package.ps1 -GamePath "<your Timberborn folder>"
```

If Harmony or Mod Settings is not in the same Steam library as the game, add `-HarmonyPath "<folder>"` or `-ModSettingsPath "<its Scripts folder>"`. Without Mod Settings the build still works, but the package has no settings page.

## Report a problem

Post in the Discussions tab of the [Workshop page](https://steamcommunity.com/sharedfiles/filedetails/?id=3859468445) and attach your full log:

1. Close the game right after the problem happens, because the log is replaced each time the game starts.
2. Press Win+R, paste `%USERPROFILE%\AppData\LocalLow\Mechanistry\Timberborn` and press Enter.
3. Take `Player.log`, or `Player-prev.log` if you already restarted the game.
4. If the game showed an error window, also take the newest zip from `Documents\Timberborn\Error reports`.
5. Upload the files to a file host and paste the link in your post, with what you were doing and your mod list.

## About

- Version described: 0.8.4. The version history is in the Workshop page's Change Notes.
- The code here is the 0.8.4 source with tidied comments.
- Made with the help of AI: AI tools were used to write, test and document this mod.
- Licence: [MIT](LICENSE). You may reuse and change this code if you keep the copyright notice. It covers this repository only, not the game or other mods.
- This is a fan-made mod. It is not made or endorsed by Mechanistry.
