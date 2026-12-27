using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;

namespace ScopeHandjob
{
    /// <summary>
    /// The first press after a game start used to cost one frame of about 0.1 s: code is made ready the first time it is used, and
    /// the first press uses hundreds of methods at once. So it is made ready beforehand, a little every frame: nothing of it
    /// runs, no hand moves.
    /// </summary>
    internal static class Warmup
    {
        private const double Slice = 1.5; // ms a frame
        private const BindingFlags All = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        private static readonly ErrorGate errors = new ErrorGate("getting ready before the first press");
        private static IEnumerator<bool> work;
        private static int stage, items, frames;
        private static double spent, longest; // ms

        /// <summary>Plugin.Update, every frame until all is done.</summary>
        internal static void Tick()
        {
            if (stage > 1 || !Settings.Active) return;
            if (work == null)
            {
                if (stage == 1 && !HandDriver.GunInHands) return;
                work = stage == 0 ? Compile() : HandDriver.LookOnce();
            }
            long from = Stopwatch.GetTimestamp();
            double ms = 0;
            bool more = true;
            try
            {
                while (more && ms < Slice)
                {
                    more = work.MoveNext();
                    items++;
                    ms = (Stopwatch.GetTimestamp() - from) * 1000.0 / Stopwatch.Frequency;
                }
            }
            catch (Exception error)
            {
                more = false; // the rest gets ready when it is used, as before
                errors.Fault(error);
            }
            frames++;
            spent += ms;
            longest = Math.Max(longest, ms);
            if (more) return;
            HandDriver.Log($"ready beforehand, part {stage + 1}: {items} steps, {spent:0} ms over {frames} frames, at most {longest:0.0} ms in one");
            work = null;
            stage++;
            items = frames = 0;
            spent = longest = 0;
        }

        /// <summary>The mod's own methods.</summary>
        private static IEnumerable<MethodBase> Own()
        {
            foreach (Type t in typeof(Warmup).Assembly.GetTypes())
            {
                if (t.ContainsGenericParameters) continue;
                foreach (MethodInfo m in t.GetMethods(All)) yield return m;
                foreach (ConstructorInfo c in t.GetConstructors(All & ~BindingFlags.Static)) yield return c;
            }
        }

        private static IEnumerator<bool> Compile()
        {
            foreach (MethodBase m in Own())
            {
                try
                {
                    if (!m.IsAbstract && !m.ContainsGenericParameters && m.GetMethodBody() != null) m.MethodHandle.GetFunctionPointer(); // Mono compiles it here
                }
                catch (Exception)
                {
                    // this one gets ready when it is used
                }
                yield return true;
            }
        }
    }
}
