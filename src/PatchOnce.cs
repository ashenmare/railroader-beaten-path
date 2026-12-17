using System;
using System.Collections.Generic;
using HarmonyLib;

namespace BeatenPath
{
    // The patch-once rule. The game reloads every mod's pack when a mod is ticked or unticked in game (OnModUnload, then OnModLoad again on the SAME assembly: statics
    // survive), and a Harmony unpatch and re-patch of a detoured method left a stub that jumps to address 0 (the 12-04 crash). So nothing here is ever unpatched: the patch
    // goes on once per game process, and a load or unload only turns the work on or off.
    //   Live        one flag for the whole mod: OnModUnload sets it false first, OnModLoad true once the load is done; every patch body starts with a test of it, so an unticked
    //                mod's patch is inert (the game's own answers) until the game restarts.
    //   PatchOnce    the latch (game-free): Begin says whether to patch now, Done latches it, Failed leaves the group off.
    internal static class PatchOnce
    {
        internal static bool Live;
        private static readonly Dictionary<string, string> In = new Dictionary<string, string>();    // key -> Harmony id, for the groups that went on whole
        private static readonly Dictionary<string, string> Bad = new Dictionary<string, string>();   // key -> Harmony id, for the groups that threw part way
        internal const string Restart = "the hook of an earlier load is still on, so restart the game";

        // True: patch now (then call Done, or Failed on a throw). False: don't. `why` is null when the group is already in (patched earlier this process: the caller carries on),
        // else the reason the group stays off (a half set from a failed load, or hooks this process's latch doesn't know of).
        internal static bool Begin(string key, out string why, string id = null)
        {
            why = null;
            if (In.ContainsKey(key)) return false;
            if (Bad.ContainsKey(key)) { why = Restart; return false; }
            id = id ?? key;
            bool known = In.ContainsValue(id) || Bad.ContainsValue(id), any = false;
            if (!known) { try { any = Harmony.HasAnyPatches(id); } catch (Exception) { } }
            if (any) { Bad[key] = id; why = Restart; return false; }
            return true;
        }

        internal static void Done(string key, string id = null) { In[key] = id ?? key; }
        internal static void Failed(string key, string id = null) { Bad[key] = id ?? key; }
        internal static bool IsIn(string key) => In.ContainsKey(key);
    }
}
