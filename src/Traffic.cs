using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Game;
using Game.Mow;
using Game.State;
using HarmonyLib;
using Model;
using Track;

namespace BeatenPath
{
    // Every train slows the right-of-way vegetation on the track it uses, the way traffic keeps real ballast bare
    // (wind, vibration, oil and brake dust; cinders in steam days), while a siding nobody uses goes green.
    //
    // 0.6's vegetation is one value per segment from "days since last maintained"
    // (TrackConditionController.GetRightOfWayClearing: the MOW profile's curve: clear for 3 growth days, gone at 30 in 0.6.3). The
    // host samples every moving car every 5 s (Loop -> ApplyWearFromMovingCars(5) -> ApplyTraffic(speed, derailed,
    // tons, segment, car, dt)), which is where the game wears the track. After it, this undoes a little regrowth
    // through the game's own ClearVegetationIncremental, the call the MoW crews' clearing uses, so it's saved and sent
    // to clients the same way. Per sample a car covers speed x dt of the segment; a fast car is sampled less often on a
    // short segment but covers more of it each time, so the expected credit per car crossing is exactly its tons,
    // whatever the speed or segment length. (No cap on a single sample: ClearVegetationIncremental never moves past
    // now.)
    //
    // 1.0.8, "Traffic clearing" (Settings.clearByGrowth): Flat (the default, as 1.0.6) undoes tons / tonsPerHour hours
    // per pass; By growth scales that by growth / (1 - growth), at most 20, growth = 1 - the game's own clearing for the segment
    // (GetRightOfWayClearing, the MOW profile's curve over days since last maintained: 1 clear, 0 fully overgrown,
    // bound by reflection; if it's missing or throws, By growth works as Flat and says so once). Half grown matches
    // Flat, nearly clear barely moves, and it climbs steeply toward fully overgrown (20 times Flat from 95% grown), so any
    // regular traffic keeps a segment short of fully overgrown and it takes heavy traffic to hold it under half grown
    // (design decision: "the more growth the more it undoes and the less the less"; "even a little runs keep it from being 100% but
    // you need significant traffic to get it lower than 50%").
    //
    // 1.0.9, "Dead-end visit is a pass" (Settings.deadEndVisitIsPass, on by default): on a dead-end segment, a car's visit
    // is topped up to one full pass when it ends, since cars run partway into a spur, stop and back out (DeadEnd.cs,
    // DeadEndVisits.cs). Through track is untouched: every sample pays exactly what it paid in 1.0.8, through Undo.
    [HarmonyPatch(typeof(TrackConditionController), "ApplyTraffic")]
    internal static class Traffic
    {
        private const float MphToMetersPerSecond = 0.44704f;
        private const float HalfGrown = 0.5f;   // By growth undoes exactly Flat's hours at this growth
        private const float MaxGrowth = 20f / 21f; // growth / (1 - growth) is 20 here: the cap, so fully overgrown still clears (not Infinity)
        private static Action<TrackConditionController, TrackSegment, float> _clear;
        // The game's GetRightOfWayClearing; null when this game version has no such call, and By growth then works as Flat.
        private static Func<TrackConditionController, TrackSegment, float> _clearing;
        // The game's Weed Growth state (Settings > Features in 0.6.3, on/off and days to full growth), read from the
        // controller's own cached copy: Enabled and FullGrowthDays are public members of the public struct.
        private static Func<TrackConditionController, WeedGrowthState> _weed;
        // The game's GetDaysSinceCleared(TrackSegment), for the debug log only; null when this game version has no such
        // call (the log then shows -1 for days).
        private static Func<TrackConditionController, TrackSegment, float> _days;
        // The controller's MOW profile and its clearingMaxDays (the growth days from clear to fully overgrown), for the debug
        // log only; null when this game version has no such fields (the log then shows -1).
        private static FieldInfo _profile, _maxDays;
        private static bool _disabled;
        private static bool _deadEndOff;    // the dead-end path failed this session; per-ton clearing goes on
        private static bool _deadEndUsed;   // the dead-end book may hold visits
        private static bool _feedOff;       // the feed's recording failed this session; clearing goes on

        // The game members Prepare resolved (_clear, _clearing, _weed, _days, _profile, _maxDays) are kept: the patch goes on once per process, so
        // Prepare doesn't run again on a reload, and the game's code can't change inside one process.
        internal static void Reset() { _sumHour = int.MinValue; _weedSaid = int.MinValue; _said?.Clear(); _sumCredits = _sumTopUps = _sumSkips = _sumWeedOff = 0; _sumTons = _sumGameHours = _sumGrowthHours = 0.0; _disabled = false; _deadEndOff = false; _deadEndUsed = false; _feedOff = false; Stats.Clear(); }

        // A failed patch leaves the postfix off for this session (Reset, at the next load, clears it).
        internal static void Off() { _disabled = true; }

        // True once Prepare has resolved every game member the postfix needs (set at its end, so a Prepare that stopped part way reads false).
        private static bool _prepared;
        internal static bool Hooked => _prepared;

        // Resolved before patching, so a renamed method fails loudly at load instead of on the first train.
        private static bool Prepare()
        {
            _prepared = false;
            // __4 needs a fifth parameter: without one Harmony fails the whole patch, so say so and patch nothing.
            MethodInfo apply = AccessTools.Method(typeof(TrackConditionController), "ApplyTraffic");
            if (apply == null || apply.GetParameters().Length <= CarArg)
            { Main.Log?.Warning("Beaten Path: ApplyTraffic isn't shaped as expected; vegetation stays vanilla"); return false; }
            MethodInfo m = AccessTools.Method(typeof(TrackConditionController), "ClearVegetationIncremental");
            if (m == null) { Main.Log?.Warning("Beaten Path: ClearVegetationIncremental not found; vegetation stays vanilla"); return false; }
            _clear = OpenDelegate.Of<Action<TrackConditionController, TrackSegment, float>>(m);
            // The controller's WeedGrowth (internal instance property, 0.6.3). Without it the mod can't follow the
            // game's growth clock, so it patches nothing (vegetation stays vanilla) rather than clear on a wrong clock.
            MethodInfo wg = AccessTools.PropertyGetter(typeof(TrackConditionController), "WeedGrowth");
            if (wg == null || wg.ReturnType != typeof(WeedGrowthState))
            { Main.Log?.Warning("Beaten Path: the game's Weed Growth state isn't on this game version; vegetation stays vanilla"); return false; }
            _weed = OpenDelegate.Of<Func<TrackConditionController, WeedGrowthState>>(wg);
            _clearing = ClearingReader();
            _days = DaysReader();
            try
            {
                FieldInfo profile = AccessTools.Field(typeof(TrackConditionController), "profile");
                FieldInfo maxDays = profile == null ? null : AccessTools.Field(profile.FieldType, "clearingMaxDays");
                if (maxDays != null && maxDays.FieldType == typeof(int)) { _profile = profile; _maxDays = maxDays; }
            }
            catch (Exception) { }
            _prepared = true;
            return true;
        }

        // Binds GetDaysSinceCleared(TrackSegment) -> float (instance) for the debug log. Its absence costs only the days in
        // that log. Never throws.
        private static Func<TrackConditionController, TrackSegment, float> DaysReader()
        {
            try
            {
                MethodInfo m = AccessTools.Method(typeof(TrackConditionController), "GetDaysSinceCleared", new[] { typeof(TrackSegment) });
                if (m != null && !m.IsStatic && m.ReturnType == typeof(float))
                    return OpenDelegate.Of<Func<TrackConditionController, TrackSegment, float>>(m);
            }
            catch (Exception) { }
            return null;
        }

        // Binds the game's GetRightOfWayClearing(TrackSegment) -> float (instance or static) by reflection, so its
        // absence costs only By growth (which then works as Flat, said once in the log), never the patch. Never throws.
        private static Func<TrackConditionController, TrackSegment, float> ClearingReader()
        {
            const string name = "GetRightOfWayClearing";
            try
            {
                MethodInfo m = AccessTools.Method(typeof(TrackConditionController), name, new[] { typeof(TrackSegment) });
                if (m != null && m.ReturnType == typeof(float))
                {
                    if (!m.IsStatic) return OpenDelegate.Of<Func<TrackConditionController, TrackSegment, float>>(m);
                    Func<TrackSegment, float> read = OpenDelegate.Of<Func<TrackSegment, float>>(m);
                    return (controller, segment) => read(segment);
                }
                // Say what is there, so the next game version's change is plain from the log.
                var found = new List<string>();
                foreach (MethodInfo c in typeof(TrackConditionController).GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                    if (c.Name == name) found.Add(c.ToString());
                Main.LogOnce("clearing", "Beaten Path: TrackConditionController." + name + "(TrackSegment) returning float isn't on this game version"
                    + (found.Count > 0 ? " (found: " + string.Join("; ", found.ToArray()) + ")" : "")
                    + ", so Traffic clearing by growth works as Flat");
            }
            catch (Exception e)
            {
                Main.LogOnce("clearing", "Beaten Path: couldn't bind TrackConditionController." + name + ", so Traffic clearing by growth works as Flat: " + PathClean.CleanText(e.Message));
            }
            return null;
        }

        // Harmony binds by name: ApplyTraffic(float velocityMphAbs, bool isDerailed, float tons, TrackSegment segment, Car car,
        // float dt) on 0.6.2 and 0.6.3. The car is bound by position (__4, as object) and type-checked in Credit, so a game update
        // that renames it costs only the dead-end visits, where binding it by name would have failed the whole patch.
        // __4 is used instead of object[] __args, which allocates on every call. __4 allocates nothing on Harmony 2.2.2
        // and 2.3.6. CarArg is __4's index, and Prepare checks the method has it.
        private const int CarArg = 4;

        private static void Postfix(TrackConditionController __instance, float velocityMphAbs, bool isDerailed, float tons, TrackSegment segment, float dt, object __4)
        {
            if (!PatchOnce.Live || _disabled) return;   // an unticked mod's hook does nothing
            // The game's Loop is a coroutine with no catch, so anything thrown out of here would end it for the session:
            // its own track wear, the MoW crews' work and the sync to clients, not just this mod. So the work is all in
            // Credit, NoInlining: a game member it uses that's renamed or gone fails when Credit is compiled, which
            // happens inside this try.
            try { Credit(__instance, velocityMphAbs, isDerailed, tons, segment, __4, dt); }
            catch (Exception e)
            {
                _disabled = true;   // this session only; the game is unaffected and the next load tries again
                Main.LogOnce("traffic", "Beaten Path: couldn't clear vegetation, traffic leaves it as vanilla this session: " + PathClean.CleanText(e.ToString(), 4000));
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Credit(TrackConditionController controller, float velocityMphAbs, bool isDerailed, float tons, TrackSegment segment, object carArg, float dt)
        {
            if (!StateManager.IsHost) return;
            Settings settings = Main.Settings;   // one read: a save in Preferences swaps the whole object
            // Before the guards below, so a car stepping onto track this skips still ends its dead-end visit.
            // No car (not a Car at the argument's place, or null) skips the visits for this sample and keeps the
            // book; only the setting turned off (or the dead-end path stopping) clears it. Never happens on 0.6.2 or 0.6.3.
            Car car = carArg as Car;
            bool want = settings.deadEndVisitIsPass && !_deadEndOff;
            bool visits = want && !ReferenceEquals(car, null);
            if (want && !visits)
                Main.LogOnce("deadend-car", "Beaten Path: the game's traffic call gave no car, so those samples count dead ends by distance covered");
            if (visits || (_deadEndUsed && !want))
            {
                try
                {
                    if (visits) { _deadEndUsed = true; DeadEndBegin(controller, car, segment, settings); }
                    else { _deadEndUsed = false; DeadEndClear(); }
                }
                catch (Exception e) { DeadEndFailed(e); visits = false; }
            }
            if (isDerailed || !segment.IsRightOfWay) return;
            float tonsPerHour = settings.tonsPerHour;
            float length = segment.GetLength();
            // Written as !(x > 0) so NaN fails too: a NaN here would freeze the segment's clock for good.
            if (!(tonsPerHour > 0f) || !(length >= 1f) || !(tons > 0f) || !(velocityMphAbs > 0f) || !(dt > 0f)) return;
            float covered = velocityMphAbs * MphToMetersPerSecond * dt / length;   // share of the segment this sample
            if (visits)
            {
                try { DeadEndOn(car, segment, tons, covered); }
                catch (Exception e) { DeadEndFailed(e); }
            }
            Undo(controller, segment, tons / tonsPerHour * covered, tons * covered, settings, false);
        }

        // A dead-end visit just ended tonsShort tons short of one full pass; undo that many tons' worth at today's
        // rate, scaled by growth as a sample would be. Called from DeadEnd.Begin.
        internal static void TopUp(TrackConditionController controller, TrackSegment segment, float tonsShort, Settings settings)
        {
            float tonsPerHour = settings.tonsPerHour;
            if (!(tonsPerHour > 0f) || !(tonsShort > 0f) || segment == null) return;
            Undo(controller, segment, tonsShort / tonsPerHour, tonsShort, settings, true);
        }

        // The only places Traffic names DeadEnd. Its static fields name game types (Car, Graph, TrackConditionController),
        // and on Mono a class whose static field type won't load fails wherever it's named; named only from these
        // NoInlining methods, that fails at their call, inside Credit's dead-end try, so it costs only the dead-end
        // path and Credit itself still compiles.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void DeadEndBegin(TrackConditionController controller, Car car, TrackSegment segment, Settings settings) => DeadEnd.Begin(controller, car, segment, settings);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void DeadEndOn(Car car, TrackSegment segment, float tons, float covered) => DeadEnd.On(car, segment, tons, covered);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void DeadEndClear() => DeadEnd.Clear();

        private static void DeadEndFailed(Exception e)
        {
            _deadEndOff = true;
            _deadEndUsed = false;
            try { DeadEndClear(); } catch (Exception) { }
            Main.LogOnce("deadend", "Beaten Path: dead-end visits stopped counting as passes this session (dead ends clear by distance covered, as before 1.0.9): " + PathClean.CleanText(e.ToString(), 4000));
        }

        // Undoes `hours` of regrowth on segment (Flat), or that scaled by how grown in it is (By growth). 1.0.8's tail of
        // Credit, moved here unchanged so a sample and a dead-end top-up clear the same way.
        private static void Undo(TrackConditionController controller, TrackSegment segment, float hours, float tonsCounted, Settings settings, bool topUp)
        {
            // Follows the game's Weed Growth setting. Off: the game grows no weeds, so there is nothing to undo and
            // nothing is counted. On: the game's growth clock runs clearingMaxDays / FullGrowthDays growth days per game
            // day, so `hours` of game time is that many growth hours, and ClearVegetationIncremental's percent is of
            // clearingMaxDays growth days: percent = hours x (maxDays / D) / (24 x maxDays) = hours / (24 x D). The
            // profile's clearingMaxDays cancels, so it is not read.
            WeedGrowthState weed = _weed(controller);
            if (DebugLog.On) LogWeed(controller, weed.Enabled, weed.FullGrowthDays);
            if (!weed.Enabled) return;
            float flatHours = hours;   // what Flat undoes for these tons, before By growth scales it
            Func<TrackConditionController, TrackSegment, float> clearing = _clearing;
            float growthSeen = -1f;   // By growth's growth for this credit, for the debug log; -1 under Flat
            if (settings.clearByGrowth && clearing != null)
            {
                // By growth: growth 0 (clear) to 1 (fully overgrown), from the game's own clearing for this segment, so
                // it's the curve the player sees. A NaN from the game clears nothing, like the guards above. If the call
                // throws, By growth stands down for the session and this sample counts as Flat: Flat still works.
                float growth;
                try { growth = 1f - clearing(controller, segment); }
                catch (Exception e)
                {
                    _clearing = null;
                    Main.LogOnce("clearing-call", "Beaten Path: the game's GetRightOfWayClearing failed, so Traffic clearing by growth works as Flat this session: " + PathClean.CleanText(e.ToString(), 4000));
                    growth = HalfGrown;
                }
                if (float.IsNaN(growth)) { if (DebugLog.On) LogSkip(segment, tonsCounted, topUp, growth); return; }
                if (growth < 0f) growth = 0f;
                else if (growth > MaxGrowth) growth = MaxGrowth;
                growthSeen = growth;
                hours *= growth / (1f - growth);   // 0 clear, 1 at half grown (= Flat), 20 from 95% grown up
            }
            if (!(hours > 0f) || float.IsInfinity(hours)) { if (DebugLog.On) LogSkip(segment, tonsCounted, topUp, growthSeen); return; }
            // ClearVegetationIncremental moves the segment's last-cleared time forward by percent x clearingMaxDays growth
            // days from max(last cleared, growth now - clearingMaxDays), never past growth now: percent = hours / (24 x D)
            // undoes exactly that many game hours of regrowth at the game's current growth rate.
            float before = -1f;   // days since cleared before this credit (debug log only; -1 when the log is off or unreadable)
            before = DebugLog.On ? DaysSince(controller, segment) : -1f;
            _clear(controller, segment, hours / (24f * weed.FullGrowthDays));
            if (DebugLog.On) LogCredit(controller, segment, tonsCounted, flatHours, hours, topUp, before, growthSeen, weed.FullGrowthDays);
            if (!_feedOff)
            {
                try { Record(segment, tonsCounted, hours); }
                catch (Exception e)
                {
                    _feedOff = true;   // this session only; the feed then shows what it had
                    Main.LogOnce("feed-record", "Beaten Path: couldn't keep the feed's per-segment totals, the feed shows what it has: " + PathClean.CleanText(e.ToString(), 4000));
                }
            }
        }

        // ---- The debug log (DebugLog.cs). Callers test DebugLog.On, so with the log off none of this runs and
        // nothing is allocated. Player.log gets none of it. A log that fails never reaches the traffic loop.
        //
        // The debug log lines:
        //   weed-growth   the game's Weed Growth as the mod saw it, when it is first seen and each time it changes
        //   credit        one clearing: what the mod saw (tons, growth, the game's days), what it asked (flatHours, gameHours)
        //                 and what the game did (daysBefore, daysAfter, growthHoursUndone)
        //   skip          a credit that cleared nothing, and why (growth 0 or not a number)
        //   hour          the totals of the game hour just ended
        // A dead-end visit's top-up is one event, so every one is written. A pass is a car on a segment in one 5 s sample:
        // those are written once per segment per game minute (the first one), and the next line for that segment says how
        // many were left out since (unwritten); the hour line counts them all.

        private const int MaxSaid = 4096;             // segments held for the per-minute rule (the stock map has 1,901)
        private static int _sumHour = int.MinValue;   // the game hour the summary below is counting (absolute, hours since day 0)
        private static int _weedSaid = int.MinValue;  // what the last weed-growth line said: FullGrowthDays, or -1 for off
        private static int _sumCredits, _sumTopUps, _sumSkips, _sumWeedOff;
        private static double _sumTons, _sumGameHours, _sumGrowthHours;
        // Per segment id: the game minute of its last written pass line and the passes left out since. Made on the first line
        // with the log on; ids only, so it holds no game object. Emptied when the game hour changes and on a new load.
        private static Dictionary<string, Said> _said;

        private struct Said { internal int Minute, Unwritten; }

        private static float DaysSince(TrackConditionController controller, TrackSegment segment)
        {
            try { Func<TrackConditionController, TrackSegment, float> days = _days; return days == null ? -1f : days(controller, segment); }
            catch (Exception) { return -1f; }
        }

        // The MOW profile's clearingMaxDays, -1 when it can't be read. Boxes, so only for a line that is written rarely.
        private static int MaxDays(TrackConditionController controller)
        {
            try
            {
                FieldInfo profile = _profile, maxDays = _maxDays;
                object p = profile == null || maxDays == null ? null : profile.GetValue(controller);
                return p == null ? -1 : (int)maxDays.GetValue(p);
            }
            catch (Exception) { return -1; }
        }

        // The game's clock in seconds; NaN when it can't be read. Apart and NoInlining: it names a game type, and
        // tools/drive stands in for it off the game.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static double GameSeconds()
        {
            try { return TimeWeather.Now.TotalSeconds; }
            catch (Exception) { return double.NaN; }
        }

        // Rolls the hour summary and gives the game minute now. int.MinValue when the clock can't be read: no summary then,
        // and every credit is written. Never throws.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int MinuteNow()
        {
            try
            {
                double seconds = GameSeconds();
                if (double.IsNaN(seconds) || double.IsInfinity(seconds)) return int.MinValue;
                Roll((int)Math.Floor(seconds / 3600.0));
                return (int)Math.Floor(seconds / 60.0);
            }
            catch (Exception) { return int.MinValue; }
        }

        // One summary line when the game hour changes (for the hour just ended), then a fresh count. Only runs while the log is
        // on, so an hour with no credit writes none.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Roll(int hour)
        {
            if (hour == _sumHour) return;
            bool any = _sumHour != int.MinValue && _sumCredits + _sumSkips + _sumWeedOff > 0;
            if (DebugLog.On && any) DebugLog.Event(Main.Id, "hour", "gameHour", _sumHour, "credits", _sumCredits, "visitTopUps", _sumTopUps, "tons", _sumTons,
                "gameHoursUndone", _sumGameHours, "growthHoursUndone", _sumGrowthHours, "skipped", _sumSkips, "weedGrowthOff", _sumWeedOff);
            _sumHour = hour;
            _sumCredits = _sumTopUps = _sumSkips = _sumWeedOff = 0;
            _sumTons = _sumGameHours = _sumGrowthHours = 0.0;
            _said?.Clear();
        }

        // The per-minute rule for pass lines: true when this segment has no pass line in this game minute yet (unwritten is then
        // how many of its passes were left out since its last line), false when it has one (this pass is counted as left out).
        private static bool Due(string segmentId, int minute, out int unwritten)
        {
            unwritten = 0;
            if (minute == int.MinValue || segmentId == null) return true;
            Dictionary<string, Said> said = _said ?? (_said = new Dictionary<string, Said>(256, StringComparer.Ordinal));
            if (said.TryGetValue(segmentId, out Said s) && s.Minute == minute)
            {
                s.Unwritten++;
                said[segmentId] = s;
                return false;
            }
            unwritten = s.Unwritten;
            if (said.Count >= MaxSaid) said.Clear();
            s.Minute = minute;
            s.Unwritten = 0;
            said[segmentId] = s;
            return true;
        }

        // One credit, at the moment the game has cleared: the segment, a normal pass or a dead-end visit's top-up, the tons
        // counted, the hours Flat gives for them (tons / tonsPerHour) and the game hours asked for (the same under Flat, scaled
        // by growth / (1 - growth) under By growth; growth is -1 under Flat), the game's Weed Growth days, the days since
        // cleared before and after (the game's own numbers) and the growth hours between them, which is what the game really
        // undid: less than asked when it reached "now" (daysAfter 0). gameMinute is the game clock in whole minutes (-1 when
        // it can't be read), unwritten the passes on this segment left out since its last line.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void LogCredit(TrackConditionController controller, TrackSegment segment, float tons, float flatHours, float gameHours, bool topUp, float before, float growth, int fullGrowthDays)
        {
            try
            {
                int minute = MinuteNow();
                float after = DaysSince(controller, segment);
                float undone = before >= 0f && after >= 0f ? (before - after) * 24f : -1f;
                _sumCredits++;
                if (topUp) _sumTopUps++;
                _sumTons += tons;
                _sumGameHours += gameHours;
                if (undone > 0f) _sumGrowthHours += undone;
                string id = segment.id;
                int unwritten = 0;
                if (!topUp && !Due(id, minute, out unwritten)) return;
                DebugLog.Event(Main.Id, "credit", "seg", id, "kind", topUp ? "visit-topup" : "pass", "tons", tons, "flatHours", flatHours, "gameHours", gameHours,
                    "growth", growth, "fullGrowthDays", fullGrowthDays, "daysBefore", before, "daysAfter", after, "growthHoursUndone", undone,
                    "gameMinute", minute == int.MinValue ? -1 : minute, "unwritten", unwritten);
            }
            catch (Exception) { }
        }

        // A credit that undid nothing: By growth at growth 0 (a clear segment), or a growth the game gave that is not a number.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void LogSkip(TrackSegment segment, float tons, bool topUp, float growth)
        {
            try
            {
                MinuteNow();
                _sumSkips++;
                DebugLog.Event(Main.Id, "skip", "seg", segment.id, "kind", topUp ? "visit-topup" : "pass", "tons", tons, "growth", growth);
            }
            catch (Exception) { }
        }

        // The game's Weed Growth as this credit saw it: one line the first time and whenever it changes (on or off, or the
        // days), with the profile's clearingMaxDays. While it is off nothing grows, so nothing is credited: each such call is
        // counted in the hour's summary.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void LogWeed(TrackConditionController controller, bool enabled, int fullGrowthDays)
        {
            try
            {
                if (!enabled) { MinuteNow(); _sumWeedOff++; }
                int now = enabled ? fullGrowthDays : -1;
                if (now == _weedSaid) return;
                _weedSaid = now;
                DebugLog.Event(Main.Id, "weed-growth", "enabled", enabled, "fullGrowthDays", fullGrowthDays, "clearingMaxDays", MaxDays(controller));
            }
            catch (Exception) { }
        }

        // The feed's per-segment totals (Stats, release/FEEDS.md). NoInlining and called inside a try: it names
        // game members. Rows go with the world (the track graph it was counted in).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Record(TrackSegment segment, float tonsCounted, float hours)
        {
            object world = Graph.Shared;
            if (!ReferenceEquals(world, Stats.World)) { Stats.Clear(); Stats.World = world; }
            Stats.Add(segment.id, tonsCounted, hours, TimeWeather.Now.Day);
        }
    }
}
