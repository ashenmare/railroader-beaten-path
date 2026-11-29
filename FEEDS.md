# Beaten Path feed (BeatenPath.Api), Beaten Path 1.0.18

Beaten Path publishes a read-only feed: `BeatenPath.Api` in `BeatenPath.dll`. Another mod can read it by reflection, with no reference and no load order, to show how much traffic each stretch of track has seen and how much regrowth it undid. This file gives the ashenmare feed convention first, then this feed's schema.

## Ashenmare feed convention, v1

A feed is a `public static class` named `Api` in the mod's own namespace with these three members:

| Member | Meaning |
| --- | --- |
| `public const int Version` | The feed's schema version. Within a version, fields are only ever added. Renaming, retyping or dropping one raises the version, so a consumer checks it and reads only the versions it knows. |
| `public const string Feed` | The feed's stable id, in kebab case. It never changes. |
| `public static object Read()` | The data. `"api"` (int, equal to `Version`) and `"feed"` (string, equal to `Feed`) are always at the top level. |

To find feeds generically, scan the loaded assemblies (`AppDomain.CurrentDomain.GetAssemblies()`) for public static classes named `Api` with a literal `int Version`, a literal `string Feed` and a public static parameterless `Read()` returning `object`. Read the constants with `FieldInfo.GetRawConstantValue()`, and bind `Read` once with `Delegate.CreateDelegate(typeof(Func<object>), method)`.

The rules:
- **Plain data only.** `Read()` returns BCL types only (`Dictionary<string, object>`, `List<object>`, `string`, `int`, `double`, `bool`, `null`), never one of the mod's own types, so any JSON serializer can write it as is. Floats are always finite.
- **camelCase keys.**
- **Main thread.** Call feeds on Unity's main thread (from a `MonoBehaviour`, or a game HTTP handler that runs there).
- **Never throws.** On a failure it returns `{ "api": <Version>, "feed": "<Feed>", "error": "<what went wrong>" }` and logs once in the mod's own log. Check for `"error"` first.
- **Read only.** Reading a feed changes nothing in the game.
- **Cheap to poll.** A feed works only when it's called (no timer, no Update loop, no Harmony patch of its own) and is light enough to read every couple of seconds.
- **Don't change the answers.** Copy what you want to keep or edit.

## Beaten Path's members

```csharp
namespace BeatenPath
{
    public static class Api
    {
        public const int Version = 1;
        public const string Feed = "beaten-path";
        public static object Read();
    }
}
```

`Read()` builds a new dictionary and a new list on every call, copying the mod's own totals. It sorts the segments by id, so the order is stable.

## Schema, version 1

Top level:

| Key | Type | Meaning |
| --- | --- | --- |
| `api` | int | `1` |
| `feed` | string | `"beaten-path"` |
| `tonsPerHour` | number | The "Tons per hour cleared" setting in use: tons of train that undo one hour of regrowth. `0` means the mod is off. |
| `clearByGrowth` | bool | The "Traffic clearing by growth" setting: By growth (`true`) or Flat (`false`). |
| `day` | int or null | The game's day number now. `null` when nothing has been credited yet and the game clock can't be read. |
| `segmentsClearedToday` | int | How many segments in `segments` had regrowth undone on `day`. |
| `truncated` | bool | `true` when more than 20000 segments were credited and the later ones aren't listed. |
| `segments` | list | One entry per track segment this mod has cleared regrowth on since the world loaded, sorted by `id`. Empty on a multiplayer client (only the host counts). |

Each entry of `segments`:

| Key | Type | Meaning |
| --- | --- | --- |
| `id` | string | The game's id for the track segment. |
| `tons` | number | Tons of traffic counted on it: each car crossing counts its own tons once. |
| `hoursCleared` | number | Hours of vegetation regrowth the mod undid on it. With By growth this is more or less than `tons` divided by `tonsPerHour`, scaled by how overgrown the segment was. |
| `lastDay` | int | The game day it last had regrowth undone, `-1` if it never did. |

The totals start again when a different world loads, and when the mod loads. Counting begins at the first train after that; nothing is read from the save.

On a failure the answer is instead `{ "api": 1, "feed": "beaten-path", "error": "..." }`, where `error` is a string. The error text never carries a home folder or account name.

Example:

```json
{ "api": 1, "feed": "beaten-path", "tonsPerHour": 125, "clearByGrowth": false, "day": 12,
  "segmentsClearedToday": 1, "truncated": false,
  "segments": [ { "id": "s-0042", "tons": 3120.5, "hoursCleared": 24.9, "lastDay": 12 } ] }
```
