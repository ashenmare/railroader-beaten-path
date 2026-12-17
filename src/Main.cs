using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Railroader.Modding;

namespace BeatenPath
{
    // settings.json beside the dll; written with these defaults on first load if missing; unreadable = these defaults.
    // Also edited in game, Preferences > Mods (SettingsSection.cs, held by SettingsUi below); a save there takes
    // effect at once.
    internal sealed class Settings
    {
        // Tons of train per hour of vegetation regrowth undone as it passes over a segment. 0 = vanilla.
        // At 125, a 500 T train undoes 4 h per pass; a 412 T log train and its ~140 T empty return
        // undo ~4.4 h per round trip, so five a day hold a line at about a twelfth of normal regrowth.
        public float tonsPerHour = 125f;

        // 1.0.8, "Traffic clearing": false = Flat (every pass undoes tons / tonsPerHour hours, exactly as 1.0.6, and the
        // default, so nobody's track changes on update); true = By growth (that times growth / (1 - growth), at most 20,
        // growth = 1 - the segment's clearing: half grown matches Flat, nearly clear barely moves, near fully overgrown 20x).
        // Json.NET skips it (JsonIgnore): Main.ReadClearByGrowth reads it from the same file on its own, so a value it
        // can't take is Flat and tonsPerHour still reads. Read on every traffic sample, like tonsPerHour.
        [JsonIgnore] public bool clearByGrowth;

        // 1.0.9, "Dead-end visit is a pass": true (the default) = a car's visit to a dead-end segment counts as one full
        // pass over it, topped up when the car leaves (cars run partway into a spur and back out, so by distance alone a
        // spur's far end got little or nothing); false = dead ends count by distance covered, as 1.0.8. Read apart from
        // Json.NET like clearByGrowth, so a bad value is the default and tonsPerHour still reads. Read on every sample.
        [JsonIgnore] public bool deadEndVisitIsPass = true;

        // The shared debug log's switch (DebugLog.cs): this mod's copy of it, set by Main.StartDebug and the section's
        // save. Read apart from Json.NET like the two above.
        [JsonIgnore] public bool debugLog;

        internal const string ClearByGrowthKey = "clearByGrowth";
        internal const string DeadEndVisitIsPassKey = "deadEndVisitIsPass";
        internal const string DebugLogKey = "debugLog";
    }

    // Railroader 0.6 entry point. Host-side (the game's traffic loop runs only on the host); the result reaches
    // clients through the game's own track-condition sync.
    public sealed class Main : IModEntryPoint
    {
        private const string HarmonyId = "ashenmare.beaten-path";
        internal const string Id = "beaten-path";   // the debug log's mod id (the feed's id too)
        private static string _settingsPath;
        internal static IModLogger Log;
        internal static Settings Settings = new Settings();
        private static readonly HashSet<string> Logged = new HashSet<string>();
        private static bool _hooked;   // the traffic patch went on at this load (for the debug log's settings lines)

        internal static void LogOnce(string key, string text) { if (Logged.Add(key)) Log?.Warning(text); }

        public void OnModLoad(IModContext context)
        {
            PatchOnce.Live = false;
            try { Load(context); }
            finally { PatchOnce.Live = true; }   // the hook that went on (this load or an earlier one) works again
        }

        private void Load(IModContext context)
        {
            Log = context.Log;
            string settingsPath = Path.Combine(context.ModDirectory, "settings.json");
            Settings = LoadSettings(settingsPath);
            Logged.Clear();
            Api.Reset();
            _hooked = false;
            Harmony harmony = null;
            try { StartDebug(settingsPath); } catch (Exception) { }
            try
            {
                harmony = new Harmony(HarmonyId);   // nothing is ever unpatched
                // Traffic is named only from PatchTraffic (NoInlining), inside this try: its static fields name
                // game types, and on Mono a method that names such a class fails where it's called, before its own first
                // line. Naming it here would let a game update that broke one of those types throw out of OnModLoad
                // instead of logging the line below. Prepare() skips the patch (and has said why) when the game's
                // clearing call isn't there.
                _hooked = PatchTraffic(harmony);
                if (_hooked)
                    Log.Info(Settings.tonsPerHour > 0f
                        ? $"Beaten Path loaded: every {Settings.tonsPerHour:0.#} T of train undoes 1 h of right-of-way regrowth{ModeText(Settings)}"
                        : "Beaten Path loaded but off (settings.json tonsPerHour isn't above 0)");
            }
            catch (Exception e)
            {
                _hooked = false;
                Log.Warning("Beaten Path: couldn't hook the traffic loop, vegetation stays vanilla: " + PathClean.CleanText(e.Message));
                try { SettingsUi.Stop(); } catch (Exception) { }   // nothing started yet; kept so no path can leave an entry behind
            }
            // The debug log's load line, after the patch so it says whether the traffic hook went on.
            try
            {
                if (DebugLog.On) LogSettings("load");
            }
            catch (Exception) { }
            if (!_hooked) return;
            // The game's graph events, so the dead-end answers follow a rebuilt graph and open visits go with the
            // world. In its own try, after the patch: without them the answers hold for the world (a new world is still
            // noticed) and the log says so.
            try { StartDeadEnds(); }
            catch (Exception e)
            {
                LogOnce("deadend-events", "Beaten Path: couldn't follow the game's track graph events, so dead ends are worked out once per world (track laid since stays as it was until the next load): " + PathClean.CleanText(e.Message));
            }
            // The Preferences > Mods section, after the traffic patch and in its own try. If a game update breaks a
            // type it uses, only the section is lost.
            try { SettingsUi.Start(harmony, settingsPath); }
            catch (Exception e)
            {
                Log.Warning("Beaten Path: the settings aren't in Preferences > Mods on this game version (the mod works without them): " + PathClean.CleanText(e.Message));
                try { SettingsUi.Stop(); } catch (Exception) { }
            }
            // The feed goes on the shared list (ModFeeds.cs) so other mods can find it. ModFeeds and Api name no game
            // type at class level; a refusal (another mod holds the id) is one log line.
            try { if (!PublishFeed()) Log.Warning("Beaten Path: another mod already publishes the feed id \"" + Api.Feed + "\", so this one isn't listed"); }
            catch (Exception) { }
        }

        // The feed's entry on the shared list. Api.Read, with a line per top-level key (release/FEEDS.md has the
        // full schema).
        internal static bool PublishFeed()
        {
            System.Version v = typeof(Main).Assembly.GetName().Version;
            string version = v == null ? "" : v.Major + "." + v.Minor + "." + v.Build;
            var fields = new Dictionary<string, string>
            {
                { "tonsPerHour", "the Tons per hour cleared setting in use: tons of train that undo one hour of regrowth (0 means the mod is off)" },
                { "clearByGrowth", "the Traffic clearing by growth setting: true is By growth, false is Flat" },
                { "day", "the game's day number now, or null when nothing has been credited yet and the clock can't be read" },
                { "segmentsClearedToday", "how many listed segments had regrowth undone on day (a count)" },
                { "truncated", "true when more than 20000 segments were credited and the later ones aren't listed" },
                { "segments", "one entry per track segment cleared since the world loaded, sorted by id, each with id, tons (tons counted), hoursCleared (hours of regrowth undone) and lastDay (a game day, -1 for none)" },
            };
            return ModFeeds.Publish(Api.Feed, Api.Read, "Beaten Path", "Beaten Path", version, Api.Version, fields);
        }

        // Off first, then the settings section, the dead-end events and the feed go. Nothing is unpatched: the traffic
        // postfix stays on the game's method and returns at its first line while Live is false, until the game restarts.
        public void OnModUnload()
        {
            PatchOnce.Live = false;
            _hooked = false;
            try { ModFeeds.Withdraw(Api.Feed); } catch (Exception) { }
            try { DebugLog.Forget(Id); } catch (Exception) { }
            try { SettingsUi.Stop(); } catch (Exception) { }
            try { StopDeadEnds(); } catch (Exception) { }
            Log?.Info("Beaten Path unloaded; its hook stays until the game restarts");
        }

        // The only places Main names Traffic, NoInlining like the two below (Traffic's static fields name game
        // types). PatchTraffic resets it for this load (a mod-set change keeps the assembly, and its statics, loaded).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool PatchTraffic(Harmony harmony)
        {
            Traffic.Reset();
            // The traffic postfix goes on once per game process. A later load (a mod-set change keeps the assembly, and its
            // statics, loaded) finds it in and goes on; Traffic.Reset keeps the game members Prepare resolved, which Prepare doesn't
            // run again for.
            bool patching = false;
            try
            {
                if (PatchOnce.Begin("traffic", out string why, HarmonyId))
                {
                    patching = true;
                    harmony.CreateClassProcessor(typeof(Traffic)).Patch();
                    patching = false;
                    if (Traffic.Hooked) PatchOnce.Done("traffic", HarmonyId);   // Prepare said no (the game's call isn't there): nothing went on, and a later load asks again
                }
                else if (why != null) throw new InvalidOperationException(why);
            }
            catch (Exception)
            {
                if (patching) PatchOnce.Failed("traffic", HarmonyId);   // it may be half on: it stays, inert (Hooked is false), until a restart
                Traffic.Off();
                throw;
            }
            return Traffic.Hooked;
        }

        // The only places Main names DeadEnd, NoInlining for the same reason as SettingsUi below: DeadEnd's static
        // fields name game types, so if one won't load these fail where they're called, inside a try, and the traffic
        // patch, the settings section and the unpatch on unload don't go with them.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void StartDeadEnds() => DeadEnd.Start();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void StopDeadEnds() => DeadEnd.Stop();

        // After a save in Preferences > Mods: the same read as at load, from the file just written.
        internal static void Applied(JObject saved)
        {
            Settings s = saved.ToObject<Settings>() ?? new Settings();
            s.clearByGrowth = ReadClearByGrowth(saved);
            s.deadEndVisitIsPass = ReadDeadEndVisitIsPass(saved);
            // The row is this mod's copy of the shared switch: when the saved file has it and it differs from the switch, the
            // player just changed it here; a file without the key says nothing about it.
            try
            {
                if (!saved.TryGetValue(Settings.DebugLogKey, StringComparison.OrdinalIgnoreCase, out _)) s.debugLog = DebugLog.On;
                else
                {
                    s.debugLog = ReadDebugLog(saved);
                    if (s.debugLog != DebugLog.On) DebugLog.Set(s.debugLog);
                }
            }
            catch (Exception) { }
            Settings = s;
            if (DebugLog.On) LogSettings("settings");
            Log?.Info(s.tonsPerHour > 0f
                ? $"Beaten Path: settings saved, every {s.tonsPerHour:0.#} T of train now undoes 1 h of regrowth{ModeText(s)}"
                : "Beaten Path: settings saved, off (tonsPerHour isn't above 0)");
        }

        private static string ModeText(Settings s) =>
            (s.clearByGrowth ? " at half grown, scaled by how grown in the track is (Traffic clearing: By growth)" : "")
            + (s.deadEndVisitIsPass ? "" : "; dead ends count by distance covered (Dead-end visit is a pass: off)");

        // clearByGrowth, read apart from Json.NET's read of the rest. It takes what the settings section takes for
        // an on/off field (true or false, a whole number, or a text that reads as true or false); anything else, or no key,
        // is Flat, and tonsPerHour is unaffected.
        internal static bool ReadClearByGrowth(JObject o) =>
            ReadBool(o, Settings.ClearByGrowthKey, false, "Traffic clearing is Flat (tonsPerHour still applies)");

        // The same read, default on; a file with no key reads as on.
        internal static bool ReadDeadEndVisitIsPass(JObject o) =>
            ReadBool(o, Settings.DeadEndVisitIsPassKey, true, "a dead-end visit counts as a pass, the default (tonsPerHour still applies)");

        // The debug log row, read the same way, default off.
        internal static bool ReadDebugLog(JObject o) =>
            ReadBool(o, Settings.DebugLogKey, false, "the debug log stays off");

        // The shared debug log (DebugLog.cs). The switch itself is shared; the row in this mod's settings.json is a copy of it,
        // so at load the copy is made to match, and whenever any mod changes the switch every loaded mod's copy follows.
        private static void StartDebug(string settingsPath)
        {
            _settingsPath = settingsPath;
            Version v = typeof(Main).Assembly.GetName().Version;
            DebugLog.Init(Id, v == null ? "" : v.Major + "." + v.Minor + "." + v.Build);
            if (Settings.debugLog != DebugLog.On) { Settings.debugLog = DebugLog.On; MirrorDebug(DebugLog.On); }
            DebugLog.OnChanged(Id, on =>
            {
                Settings.debugLog = on;
                MirrorDebug(on);
                if (DebugLog.On && on) LogSettings("debug-on");
            });
        }

        // The settings in force and whether the traffic hook is on, for the debug log: "load" at load, "settings" after a
        // save in Preferences > Mods, "debug-on" when the log is switched on (callers test DebugLog.On).
        internal static void LogSettings(string name) =>
            DebugLog.Event(Id, name, "tonsPerHour", Settings.tonsPerHour, "clearByGrowth", Settings.clearByGrowth, "deadEndVisitIsPass", Settings.deadEndVisitIsPass, "hooked", _hooked);

        // Writes the switch into this mod's settings.json when the file's own value differs, keeping every other key. A file
        // that can't be read is left alone.
        private static void MirrorDebug(bool on)
        {
            try
            {
                if (_settingsPath == null || !File.Exists(_settingsPath)) return;
                JObject o = JObject.Parse(File.ReadAllText(_settingsPath));
                if (o.TryGetValue(Settings.DebugLogKey, StringComparison.OrdinalIgnoreCase, out JToken t) && t.Type == JTokenType.Boolean && (bool)t == on) return;
                o[Settings.DebugLogKey] = on;
                string tmp = _settingsPath + ".tmp";
                try
                {
                    File.WriteAllText(tmp, o.ToString(Formatting.Indented));
                    if (File.Exists(_settingsPath)) File.Replace(tmp, _settingsPath, null); else File.Move(tmp, _settingsPath);
                }
                finally { RemoveTemp(tmp); }
            }
            catch (Exception e) { LogOnce("debug-row", "Beaten Path: couldn't update the debug log row in settings.json: " + PathClean.CleanText(e.Message)); }
        }

        // A write that failed partway must not leave its temp file beside settings.json. After a good write the temp is
        // gone already (it was moved into place), so this finds nothing.
        private static void RemoveTemp(string tmp)
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { }
        }

        private static bool ReadBool(JObject o, string key, bool def, string otherwise)
        {
            if (o == null || !o.TryGetValue(key, out JToken t) || t.Type == JTokenType.Null) return def;
            if (t.Type == JTokenType.Boolean || t.Type == JTokenType.Integer || t.Type == JTokenType.String)
            {
                try { return t.ToObject<bool>(); }
                catch (Exception) { }
            }
            Log?.Warning("Beaten Path: settings.json " + key + " isn't true or false, so " + otherwise);
            return def;
        }

        private static Settings LoadSettings(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    string text = File.ReadAllText(path);
                    Settings s = JsonConvert.DeserializeObject<Settings>(text) ?? new Settings();
                    // Json.NET has just read the text, so it parses; an empty file is the defaults, as before.
                    JObject read = string.IsNullOrWhiteSpace(text) ? null : JToken.Parse(text) as JObject;
                    s.clearByGrowth = ReadClearByGrowth(read);
                    s.deadEndVisitIsPass = ReadDeadEndVisitIsPass(read);
                    s.debugLog = ReadDebugLog(read);
                    return s;
                }
            }
            catch (Exception e) { Log?.Warning("Beaten Path: couldn't read settings.json, using defaults: " + PathClean.CleanText(e.Message)); return new Settings(); }
            // No file yet, so write one with the defaults, so players can find and edit it. Never in the zip, so an
            // update can't overwrite someone's own value; an existing file (even an unreadable one) is never touched.
            Settings d = new Settings();
            try
            {
                string tmp = path + ".tmp";
                JObject o = JObject.FromObject(d);
                o[Settings.ClearByGrowthKey] = d.clearByGrowth;   // JsonIgnore'd, so written by hand: players can find it
                o[Settings.DeadEndVisitIsPassKey] = d.deadEndVisitIsPass;
                o[Settings.DebugLogKey] = d.debugLog;
                try
                {
                    File.WriteAllText(tmp, o.ToString(Formatting.Indented));
                    File.Move(tmp, path);
                }
                finally { RemoveTemp(tmp); }
                Log?.Info("Beaten Path: wrote settings.json with the defaults (tonsPerHour 125, clearByGrowth false, deadEndVisitIsPass true)");
            }
            catch (Exception e) { Log?.Warning("Beaten Path: couldn't write a default settings.json (the defaults apply anyway): " + PathClean.CleanText(e.Message)); }
            return d;
        }
    }

    // Everything typed by SettingsSection.cs (and so by the game's UI) lives here, off Main, in a field typed
    // object, and is only touched from these NoInlining methods, which Main calls inside a try. On Mono a static field of
    // a type that no longer loads fails its whole class, and a method that names one fails where it's called, so a game
    // update that breaks the section can't take the traffic patch with it. tonsPerHour is read on every traffic sample,
    // so a save applies at once.
    internal static class SettingsUi
    {
        private static object _section;   // a SettingsSection

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Start(Harmony harmony, string settingsPath)
        {
            Stop();
            _section = Make(settingsPath);
            PreferencesModsTab.Add(harmony, b => (_section as SettingsSection)?.Build(b, true), m => Main.Log?.Warning("Beaten Path: " + m));
        }

        // The section with this mod's rows. Apart from Start so tools/drive can make and save it off the game, where the
        // Mods tab can't be patched.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static object Make(string settingsPath)
        {
            var fields = new[]
            {
                SettingField.Float("tonsPerHour", "Tons per hour cleared", 125, 0, 5000, 25, 1, true,
                    "Tons of train that undo one hour of regrowth. 0 turns the mod off."),
                // The section has on/off, whole and decimal fields, so the two modes are one toggle: off is Flat.
                SettingField.Bool(Settings.ClearByGrowthKey, "Traffic clearing by growth", false, true,
                    "When on, the more grown in the track, the more a pass clears."),
                SettingField.Bool(Settings.DeadEndVisitIsPassKey, "Dead-end visit is a pass", true, true,
                    "When on, a car that backs out of a dead end counts as one full pass."),
                // The row is the shared switch, which any mod with this row can flip: Mirror shows the live switch every
                // time the section draws and Save writes it only when the player changed it here, so saving another
                // setting can never switch the shared log off from a stale row.
                SettingField.Bool(Settings.DebugLogKey, "Debug log (for bug reports)", false, true,
                    "Writes a file in Documents/Railroader/Logs to send with a bug report.").Mirror(() => DebugLog.On ? 1 : 0),
            };
            return new SettingsSection("Beaten Path", settingsPath, fields, Main.Applied, m => Main.Log?.Warning("Beaten Path: " + m),
                "In multiplayer only the host's settings count.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Stop()
        {
            PreferencesModsTab.Remove();
            _section = null;
        }
    }
}
