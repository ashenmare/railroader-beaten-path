using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace BeatenPath
{
    // Beaten Path's public feed, in the ashenmare feed shape (release/FEEDS.md, shipped in the zip): other mods read it by
    // reflection, so neither depends on the other. Version is the schema version (fields are only added within one),
    // Feed the stable id. Read() answers plain BCL data, a new dictionary on every call, never throws (on a failure
    // { api, feed, error }), changes nothing, and works only when called.
    //
    // Read names only BCL types, PathClean (BCL only) and this class. Main's fields name the loader's and Harmony's types,
    // and on Mono compiling a method that names a class loads its field types, so a failure there would throw at the
    // CALLER, before any try in it runs. So Read reaches Main and the game only through ReadFeed and LogOnce, NoInlining,
    // called inside Read's own try (the house class-load rule).
    public static class Api
    {
        public const int Version = 1;
        public const string Feed = "beaten-path";

        // One log line per load; reset by Main.OnModLoad (statics survive a mod-set change).
        private static bool _logged;

        // Built at load, so the answer when even a new error dictionary can't be built is still a dictionary, never null.
        private static readonly Dictionary<string, object> Fallback =
            new Dictionary<string, object> { { "api", Version }, { "feed", Feed }, { "error", "the feed failed" } };

        internal static void Reset() => _logged = false;

        public static object Read()
        {
            try { return ReadFeed(); }
            catch (Exception e)
            {
                string why;
                try { why = e.GetType().Name + ": " + PathClean.CleanText(e.Message); }
                catch (Exception) { why = "the feed failed"; }
                if (!_logged)
                {
                    _logged = true;
                    try { LogOnce(why); } catch (Exception) { }
                }
                try { return new Dictionary<string, object> { { "api", Version }, { "feed", Feed }, { "error", why } }; }
                catch (Exception) { return Fallback; }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static object ReadFeed()
        {
            Settings s = Main.Settings;
            return FeedReader.Read(s.tonsPerHour, s.clearByGrowth);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void LogOnce(string why) => Main.Log?.Warning("Beaten Path: the feed couldn't answer: " + why);
    }
}
