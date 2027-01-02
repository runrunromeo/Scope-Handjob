using System;
using EFT;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// 1.5.0 (dev 0.9.195, user 2027-01-02, HHS-1 and SkeetIR): the same speed to a flip magnifier whether it is in line or folded aside. Both took the
    /// same time, but folded aside the HHS-1 is much farther from the left hand's grip, so the hand shot over there and back (3.6 m/s, in line 1.9).
    /// Left hand: Reach Time / Return Time are for the nearer of the two places, the farther one takes longer. That is the folded one on the HHS-1, but the
    /// one in line on the SkeetIR, which folds to the left (3.4 m/s in line before): never as fast as what he complained about. Its last stretch onto
    /// the part and its first one off it keep their time: the hand makes and loosens its shape there (src/HandShape.cs). Right hand: in line as it was, folded
    /// aside by the length of the way (nearer, so shorter). Worked out once a move, from the same points the hand follows. Somebody waits for the
    /// hand (shot, reload, sprint): the plain times.
    /// </summary>
    internal static partial class HandDriver
    {
        private const float PaceLeast = 0.6f, PaceMost = 2.5f;
        private static bool paceKnown;       // the two ways of this move are measured
        private static float paceInLine = 1f, paceAside = 1f; // times the F12 time, magnifier in line / folded aside
        private static readonly ErrorGate paceErrors = new ErrorGate("the speed to a folded magnifier");

        /// <summary>The time of this frame's stretch of the way there or back.</summary>
        private static float AtOnePace(Player p, float distance2Camera, float time)
        {
            if (editing || paceErrors.Off || target == null || plan?.Flip == null || plan.Anchor == null || rig == null || !PeelsOff || gunTookHand || fireWaiting ||
                (phase == Phase.Return && (CommandsWaiting || p.IsSprintEnabled))) return time;
            try
            {
                if (!paceKnown)
                {
                    paceKnown = true;
                    MeasureWays(p, distance2Camera);
                }
                if (side == HandSide.Left && (phase == Phase.Reach ? weight >= 0.5f : weight > 0.5f)) return time; // between the in-between point and the part
                return time * (ClearState() == 1 ? paceAside : paceInLine);
            }
            catch (Exception error)
            {
                paceErrors.Fault(error);
                return time;
            }
        }

        private static void MeasureWays(Player p, float distance2Camera)
        {
            paceInLine = paceAside = 1f;
            if (side == HandSide.Right && !rightClear) return;
            if (!GunFrame(p, out Vector3 origin, out Vector3 up, out Vector3 outward)) return;
            BasePose(p, (int)side, distance2Camera, out Vector3 grip, out _);
            float inLine = WayTo(p, 0, grip, origin, up, outward), aside = WayTo(p, 1, grip, origin, up, outward);
            if (inLine < 0.05f || aside < 0.05f) return;
            float plain = side == HandSide.Left ? Mathf.Min(inLine, aside) : inLine; // the way the F12 time is for
            paceInLine = Mathf.Clamp(inLine / plain, PaceLeast, PaceMost);
            paceAside = Mathf.Clamp(aside / plain, PaceLeast, PaceMost);
            Log($"the way from the grip {(side == HandSide.Left ? "to the point off the magnifier" : "to the magnifier")} ({side} hand): in line {inLine * 1000f:0} mm, folded aside {aside * 1000f:0} mm: it takes {paceInLine:0.00} / {paceAside:0.00} x the time");
        }

        /// <summary>Length of the way from the grip, magnifier in line (0) or aside (1): right hand all of it, left hand up to the in-between point.</summary>
        private static float WayTo(Player p, int state, Vector3 grip, Vector3 origin, Vector3 up, Vector3 outward)
        {
            Vector3 part = PartBone(state, out _);
            if (side == HandSide.Right)
                return BuildRightCurve(grip, part, (plan.Flip.Rotation(state) * plan.Anchor.TransformDirection(clearWay[state].DirLocal)).normalized, origin, up, outward);
            Vector3 approach = plan.Anchor.TransformVector(plan.ApproachLocal), via = part + NotPastIt(approach, plan.Flip.Rotation(state) * approach);
            if (!Settings.RoundGun) return Vector3.Distance(grip, via);
            RoundTheGun(p, grip, via, 0f); // fills pathSamples
            float limit = HeightLimit(part, origin, up), length = 0f;
            Vector3 last = Vector3.zero;
            for (int i = 0; i <= PathSamples; i++)
            {
                Vector3 at = pathSamples[i] - up * Mathf.Max(0f, Vector3.Dot(pathSamples[i] - origin, up) - limit);
                if (i > 0) length += Vector3.Distance(last, at);
                last = at;
            }
            return length;
        }
    }
}
