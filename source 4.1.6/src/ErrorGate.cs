using System;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// The errors of one place in the mod that runs again and again (every frame, every step of the game). The first few are
    /// logged, later ones only counted (the 10th, 100th...), so an error that comes back every frame cannot fill the log.
    /// 50 errors within 10 s (only something that fails every frame gets there; key presses cannot) switch the place off
    /// until the game is started again. A place the hand cannot work without switches the whole mod off with it: the game
    /// goes on as without the mod, instead of waiting for a hand that never comes.
    /// </summary>
    internal sealed class ErrorGate
    {
        private const int Told = 3, TooMany = 50;
        private const float Within = 10f; // s

        /// <summary>A place the hand needs was switched off: the mod stands aside (Settings.Active).</summary>
        internal static bool GaveUp { get; private set; }

        private readonly string what;
        private readonly bool needed;
        private int total, lately;
        private float since;

        internal bool Off { get; private set; }

        internal ErrorGate(string what, bool needed = false)
        {
            this.what = what;
            this.needed = needed;
        }

        internal void Fault(Exception error)
        {
            float now = Time.realtimeSinceStartup;
            if (lately == 0 || now - since > Within)
            {
                since = now;
                lately = 0;
            }
            lately++;
            total++;
            if (total == 1) Plugin.Log.LogError(Plugin.LogTag + " " + what + " failed: " + error);
            else if (total <= Told) Plugin.Log.LogWarning(Plugin.LogTag + " " + what + " failed again: " + error.Message);
            else if (total == 10 || total == 100 || total == 1000 || total == 10000)
                Plugin.Log.LogWarning(Plugin.LogTag + " " + what + " failed " + total + " times so far (not logged one by one)");
            if (lately < TooMany || Off) return;
            Off = true;
            if (needed) GaveUp = true;
            Plugin.Log.LogError(Plugin.LogTag + " " + what + " keeps failing: " + (needed ? "the mod stands aside" : "switched off") +
                " until the game is started again");
        }
    }
}
