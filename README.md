# Beaten Path

**Nexus Mods** https://www.nexusmods.com/railroader/mods/1923

This is the source of Beaten Path 1.0.19. The ready-made zip is on the Nexus page.

Trains keep the right-of-way clear on the track they use, the way real traffic keeps ballast bare (wind, vibration,
oil and brake dust, cinders in steam days), while sidings nobody uses go green. Your main line stays clean and your
forgotten spurs fill in with grass and wildflowers.

## How much
Every 125 tons of train undoes 1 hour of regrowth on each piece of track it passes over. A 500 T train undoes 4 hours
per pass. About 3,000 T a day over a stretch holds it clear without a crew, and less traffic slows the regrowth in
proportion (1,500 T a day, half speed). Track that sees no traffic grows in exactly as vanilla (fully overgrown after the days set in the
game's Weed Growth, 30 by default). Speed and segment length don't matter. What counts is the tons that cross.

Dead ends count too (since 1.0.9, thanks to a report on Nexus). Cars that go into a spur usually stop short of the end
and back out, so by tons alone the far end of a spur hardly cleared. Now each car that goes into the last piece of a
dead-end track and comes back out counts as one full pass over it, the same as a car running through.

It uses the game's own clearing (the same call the MoW crews use), so it saves with your game and shows for everyone in
multiplayer like MoW work does. MoW crews still clear brush as before. In 0.6 vegetation is visual and gives MoW
crews work to do. It doesn't change speeds or track wear, so this mod doesn't either. Busy track does give crews fewer
brush jobs, and work trains running under AE stop for overgrown track less often.

WHERE TRACK SETTLES (Traffic clearing by growth on)
Track settles where traffic and regrowth balance out. How grown in it ends up (100% is fully overgrown), by tons a day over that stretch and the Tons per hour setting:

  T a day      60 T/h   125 T/h   250 T/h   500 T/h
  100             94%      100%      100%      100%
  300             83%       91%       95%      100%
  500             74%       86%       92%      100%
  1,000           59%       75%       86%       92%
  2,000           42%       60%       75%       86%
  3,000           32%       50%       67%       80%
  5,000           22%       38%       55%       71%
  8,000           15%       27%       43%       60%
  12,000          11%       20%       33%       50%
  20,000           7%       13%       23%       38%

Tons per hour sets where half lands. At the default 125, about 3,000 T a day holds track at 50%. Run heavier traffic? Raise it. Lighter? Lower it. Below about a twentieth of the half-way tonnage, track still overgrows, just more slowly than vanilla.

## Install
1. Unzip so you have a BeatenPath folder in  Documents\Railroader\Mods\
   On Linux with Proton, use the same folder inside the game's Proton prefix.
   Inside should be Info.json, BeatenPath.dll and 0Harmony.dll.
2. Preferences > Features > Experimental > Allow DLL Mods, then restart the game.
3. Main menu > Mods > Manage Mods > tick Beaten Path > Apply.

## Weed growth
Follows the game's Weed Growth setting. With it off, Beaten Path does nothing. In 0.6.3 a cleared stretch stays fully
clear for 3 days and is fully overgrown at 30, growing in evenly between. Weed Growth's Overgrown Days sets how fast that
clock runs. At the default 30 it is one day per game day.
The game redraws a stretch's vegetation when something changes it or when a save loads, so track no train has used can
look unchanged until you reload.

## Unticking
Unticking the mod in Manage Mods stops its clearing, but the game keeps its hook until the next start of the game, so restart
to take it out fully.

## Multiplayer
Only the host needs it. The game works out track traffic on the host and sends the result to everyone. Others don't
need it to join.

## Settings
Change them in game, in Preferences (main menu or Esc menu) > Mods > Beaten Path. Save, and they take effect at once,
no restart. Reset to defaults puts them back. In multiplayer only the host's settings count.
- Tons per hour cleared: 125 by default. The tons of train that undo one hour of regrowth. Lower clears faster, and 0
  turns the mod off.
- Traffic clearing by growth: off by default. Off, every pass clears the same. On, the more grown in the track, the
  more a pass clears, so even light traffic keeps track from fully overgrowing, busy track holds about half green (lower
  Tons per hour to keep it clearer), and an overgrown siding comes back fast once trains run on it.
- Dead-end visit is a pass: on by default. Off, dead-end track counts only the distance cars cover, as before 1.0.9.
- Debug log (for bug reports): off by default. See DEBUG LOG below. It is one switch for every ashenmare mod that has
  it, and the row shows that switch as it is now, whichever mod turned it on.
In-game settings are saved in settings.json. If a value in the file can't be read (for example a decimal in a whole-number setting, or text in a number), the mod starts on its default settings until the file is fixed or Save writes it right. A choice that matches no option uses its default for that one setting. If settings.json can't be read at all, the mod keeps what it started with and the file is left alone until it is fixed (Check again) or the game restarts. A change made to the file while the game runs is shown in the section, but the mod keeps what it had until you Save there or restart. Numbers can be typed as 1000, 1,000 or 1 000, and 12.5 or 12,5 where decimals are allowed. A form that reads two ways (1.000, 0,125) is refused, so type it as 1 or 1000 instead. Fields marked "after restart" are read once at load.
The file is written with the defaults the first time the mod loads, and updates never overwrite it (it isn't in the zip).

## Debug log
Turn on "Debug log (for bug reports)" in Preferences > Mods > Beaten Path, play until the problem happens, and send
the newest ashenmare-debug file from Documents/Railroader/Logs (on Linux with Proton, the same folder in the game's prefix).
It is one file per game session, shared with other ashenmare mods.
A few minutes with a train running show the mod at work. Each stretch of track a train uses gets a "credit" line, at
most one per game minute, with the tons counted, the hours of regrowth asked for, and the game's days since cleared
before and after. A dead-end visit writes "visit-open" when a car goes in, and "visit-close" with its top-up once the
car has left. A "weed-growth" line shows the game's Weed Growth setting as the mod saw it, and an "hour" line sums up
each game hour. Only ids and numbers, no names or paths. Nothing new goes to Player.log.
On a busy railroad the file can grow by a few MB an hour. It is kept in parts of 5 MB, and old files are removed after
7 days or once they pass 100 MB in all.

## Feed
Other mods can read, per track segment, the tons this mod counted and the hours of regrowth it undid, as a read-only
feed. FEEDS.md in this folder lists every field. Only the host has numbers, and they start at zero when the game or
the mod loads.

## Privacy
This mod's own log lines and messages never show your home folder or account name. When something goes wrong
they keep the file name, or the path under the game's Railroader folder, so a bug report still says which file.

## Changes
1.0.19
- Changed: unticking the mod takes full effect at the next start of the game.
1.0.18
- Fixed: the Debug log row always shows the real switch, and saving another setting can no longer turn the log off.
- Changed: the debug log shows each feature at work within a few minutes. Credit lines give the game's days since
  cleared before and after, and are held to one per stretch of track per game minute so the file stays small.
- Updated the settings menu.
1.0.17
- Fixed: a crash can no longer leave a broken debug switch file.
- Updated the mod feed code.
1.0.16
- Fixed: settings are saved safely, so a crash can't lose them.
1.0.15
- Added a Debug log switch for bug reports in Preferences > Mods, off by default.
- Stopped writing the dead-end count line at world load to Player.log.
- Updated the settings menu and the mod feed code.
1.0.14 (for Railroader 0.6.3)
- Changed: follows the game's Weed Growth setting, and does nothing while it is off.
- Fixed: clearing used a fixed 20-day length after 0.6.3 renamed the track profile's field.
- Everything else is as in 1.0.13.
1.0.13 (includes 1.0.11 and 1.0.12, which were never posted on their own)
- Added: its data feed is listed for other mods (Mod Feeds).
- Added: a read-only feed of tons counted and regrowth undone per track segment (FEEDS.md).
- Changed: settings menu updated (labels wrap), shorter in-game texts and description, American English.
- Fixed: turning the mod off and on again without a restart could clear traffic twice.
- Fixed: a little less memory used for every car the mod looks at.
- Vegetation clears exactly as in 1.0.10.
1.0.10
- Fixed: this mod's own Player.log lines no longer show your home folder or account name when something goes
  wrong (a settings.json it can't read or write, a game change it can't hook).
- Changed: sturdier across game updates. If one breaks something the mod uses, it says so in the log and stands down
  instead of failing to load, and unticking it switches its traffic patch off first.
- Changed: dead-end visits no longer depend on the name of one of the game's arguments, so a rename in an update
  would cost only the dead-end counting, not the whole mod.
- Vegetation clears exactly as in 1.0.9.

## Building

Needs the .NET SDK (8 or newer) and a Railroader install for the game's dlls. Point the build at the game's
Managed folder (`Railroader_Data/Managed`) with a property or an environment variable.

```
dotnet build BeatenPath.csproj -c Release -p:ManagedPath="<game folder>/Railroader_Data/Managed"
```

or set `RAILROADER_MANAGED` to that folder once and run `dotnet build BeatenPath.csproj -c Release`. The build stops with a
message if the folder is missing. NuGet brings in Harmony and the .NET Framework reference assemblies.

The output is `bin/Release/BeatenPath.dll` and `bin/Release/0Harmony.dll`. To try it, put both beside `Info.json`
in a folder named `BeatenPath` under `Documents/Railroader/Mods`, and turn on Allow DLL Mods in Preferences.

## License

MIT, see LICENSE.
The release zip includes Harmony (MIT), see THIRD-PARTY-NOTICES.txt.

Making a Railroader mod? Use our settings menu in yours: https://github.com/ashenmare/railroader-mod-settings
Made with AI assistance (Claude), every release reviewed and audited in game by a human.
