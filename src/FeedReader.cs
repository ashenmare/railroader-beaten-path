using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Game;

namespace BeatenPath
{
    // What the traffic postfix has credited, per segment, for the feed. BCL types only (no game-typed field), so Api
    // can reach it without a class-load risk. Written on the main thread by Traffic.Record, read there by FeedReader.
    internal static class Stats
    {
        internal sealed class Row { internal float Tons; internal float Hours; internal int Day = -1; }

        // More segments than any 0.6 map has; past it new segments aren't added (Truncated says so).
        internal const int MaxRows = 20000;
        internal static readonly Dictionary<string, Row> Rows = new Dictionary<string, Row>();
        internal static object World;       // the track graph the rows belong to (compared by reference only)
        internal static bool Truncated;
        internal static int LastDay = -1;

        internal static void Clear() { Rows.Clear(); World = null; Truncated = false; LastDay = -1; }

        // The sample's tons counted (tons x share of the segment covered, so a car crossing counts its own tons once) and
        // the hours of regrowth undone; day is the game's day number.
        internal static void Add(string id, float tons, float hours, int day)
        {
            if (id == null) return;
            if (!Rows.TryGetValue(id, out Row r))
            {
                if (Rows.Count >= MaxRows) { Truncated = true; return; }
                r = new Row();
                Rows.Add(id, r);
            }
            if (tons > 0f && !float.IsInfinity(tons)) r.Tons += tons;
            if (hours > 0f && !float.IsInfinity(hours)) r.Hours += hours;
            if (hours > 0f && !float.IsInfinity(hours)) { r.Day = day; if (day > LastDay) LastDay = day; }
        }
    }

    // The feed's data (release/FEEDS.md). Only called through Api.ReadFeed, inside Api.Read's try.
    internal static class FeedReader
    {
        internal static object Read(float tonsPerHour, bool clearByGrowth)
        {
            int day = Stats.LastDay;
            try { int d = GameDay(); if (d >= 0) day = d; }   // outside a loaded world the last credited day stands
            catch (Exception) { }
            var ids = new List<string>(Stats.Rows.Keys);
            ids.Sort(StringComparer.Ordinal);
            var segments = new List<object>(ids.Count);
            int today = 0;
            foreach (string id in ids)
            {
                Stats.Row r = Stats.Rows[id];
                if (r.Day == day) today++;
                segments.Add(new Dictionary<string, object>
                {
                    { "id", id },
                    { "tons", Finite(r.Tons) },
                    { "hoursCleared", Finite(r.Hours) },
                    { "lastDay", r.Day },
                });
            }
            return new Dictionary<string, object>
            {
                { "api", Api.Version },
                { "feed", Api.Feed },
                { "tonsPerHour", Finite(tonsPerHour) },
                { "clearByGrowth", clearByGrowth },
                { "day", day >= 0 ? (object)day : null },
                { "segmentsClearedToday", today },
                { "truncated", Stats.Truncated },
                { "segments", segments },
            };
        }

        // Finite floats only, as doubles (the feed convention).
        private static double Finite(float v) => float.IsNaN(v) || float.IsInfinity(v) ? 0.0 : v;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int GameDay() => TimeWeather.Now.Day;
    }
}
