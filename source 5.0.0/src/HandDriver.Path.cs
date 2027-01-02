using System;
using EFT;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// 1.2.1 (2026-11-28): the hand's way between its normal grip and the in-between point off the scope part goes round
    /// the gun's side instead of in a straight line, which cut a little through the handguard / rail on many sights
    /// (FLIR RS-32, PSO-1, Specter DR, ECHO1, Walther MRS, Kobra...). The way: down from under the handguard, out to
    /// the hand's side of the gun, up that side to the part's height, then in to the in-between point. Going home is the
    /// same way backwards. One smooth curve (centripetal Catmull-Rom) walked at an even speed.
    /// </summary>
    internal static partial class HandDriver
    {
        private const int PathSamples = 32;
        private static readonly Vector3[] pathPoints = new Vector3[7];   // phantom, grip, under, side low, side high, via, phantom
        private static readonly Vector3[] pathSamples = new Vector3[PathSamples + 1];
        private static readonly float[] pathLengths = new float[PathSamples + 1];

        /// <summary>The hand at t (0 = normal grip, 1 = the in-between point off the part).</summary>
        private static Vector3 RoundTheGun(Player p, Vector3 grip, Vector3 via, float t)
        {
            Vector3 straight = Vector3.Lerp(grip, via, t);
            // The game took the hand (reload, mag check): straight back within 0.15 s, the game's own move follows.
            if (!Settings.RoundGun || gunTookHand || controller == null || plan == null || plan.Anchor == null) return straight;
            if (!GunFrame(p, out Vector3 origin, out Vector3 up, out Vector3 outward)) return straight;

            float sideAt = Mathf.Max(Settings.RoundSide, Vector3.Dot(grip - origin, outward), Vector3.Dot(via - origin, outward));
            Vector3 under = grip - up * Settings.RoundDrop;
            Vector3 sideLow = under + outward * (sideAt - Vector3.Dot(grip - origin, outward));
            Vector3 sideHigh = via + outward * (sideAt - Vector3.Dot(via - origin, outward));

            pathPoints[1] = grip;
            pathPoints[2] = under;
            pathPoints[3] = sideLow;
            pathPoints[4] = sideHigh;
            pathPoints[5] = via;
            pathPoints[0] = grip + (grip - under);   // leave / arrive straight up or down at the grip
            pathPoints[6] = via + (via - sideHigh);  // and level at the in-between point

            // Even speed along the curve: sample it, then walk t of its length.
            int perSegment = PathSamples / 4;
            pathSamples[0] = grip;
            pathLengths[0] = 0f;
            for (int i = 1; i <= PathSamples; i++)
            {
                int segment = Mathf.Min(3, (i - 1) / perSegment);
                float u = (i - segment * perSegment) / (float)perSegment;
                pathSamples[i] = CatmullRom(pathPoints[segment], pathPoints[segment + 1], pathPoints[segment + 2], pathPoints[segment + 3], u);
                pathLengths[i] = pathLengths[i - 1] + Vector3.Distance(pathSamples[i - 1], pathSamples[i]);
            }
            float total = pathLengths[PathSamples];
            if (total < 1e-4f) return straight;
            float want = Mathf.Clamp01(t) * total;
            for (int i = 1; i <= PathSamples; i++)
            {
                if (pathLengths[i] < want) continue;
                float span = pathLengths[i] - pathLengths[i - 1];
                return span < 1e-6f ? pathSamples[i] : Vector3.Lerp(pathSamples[i - 1], pathSamples[i], (want - pathLengths[i - 1]) / span);
            }
            return via;
        }

        // Max Hand Height (0.9.51, a player report 2026-12-02: after flipping the HHS-1 magnifier the hand went home "quite
        // high above the gun"). Highest heights this move, for the log: as driven, and as it would have been.
        private static float heightMax, heightWouldBe, heightPart;
        private static bool heightSeen;

        /// <summary>
        /// On the way to the part and back (Reach / Return), the hand target never goes higher above the barrel line than
        /// Max Hand Height, but never below the spot it is going to / coming from (this frame's posed or turned spot) +
        /// the margin over the part, so it still lands on the part. Straight down along the gun's up; holding / pressing is not touched.
        /// </summary>
        private static Vector3 CapHandHeight(Player p, Vector3 pos, Vector3 partPos)
        {
            if ((phase != Phase.Reach && phase != Phase.Return) || controller == null || plan == null || plan.Anchor == null) return pos;
            if (!GunFrame(p, out Vector3 origin, out Vector3 up, out _)) return pos;
            float h = Vector3.Dot(pos - origin, up);
            float part = Vector3.Dot(partPos - origin, up);
            float limit = HeightLimit(partPos, origin, up);
            float driven = Mathf.Min(h, limit);
            if (!heightSeen || h > heightWouldBe) heightWouldBe = h;
            if (!heightSeen || driven > heightMax) heightMax = driven;
            if (!heightSeen || part > heightPart) heightPart = part;
            heightSeen = true;
            return h > limit ? pos - up * (h - limit) : pos;
        }

        private static float HeightLimit(Vector3 partPos, Vector3 origin, Vector3 up)
        {
            float cap = Settings.MaxHandHeight;
            return cap > 0.0005f ? Mathf.Max(cap, Vector3.Dot(partPos - origin, up) + Mathf.Max(0f, Settings.MaxHandHeightMargin)) : float.MaxValue;
        }

        /// <summary>Stop: Debug Log line with how high the hand went this move.</summary>
        private static void ReportHandHeight()
        {
            if (!heightSeen) return;
            heightSeen = false;
            float cap = Settings.MaxHandHeight;
            Log($"this move: the hand went at most {heightMax * 1000f:0} mm above the barrel line " +
                $"(without the limit {heightWouldBe * 1000f:0} mm; on the part {heightPart * 1000f:0} mm; " +
                (cap > 0.0005f ? $"Max Hand Height {cap * 1000f:0} mm, margin {Settings.MaxHandHeightMargin * 1000f:0} mm)" : "no Max Hand Height)"));
        }

        /// <summary>The gun's bore line (a point on it), its up (bore -> scope) and the hand's side, this frame.</summary>
        private static bool GunFrame(Player p, out Vector3 origin, out Vector3 up, out Vector3 outward)
        {
            origin = up = outward = Vector3.zero;
            Vector3 forward = controller.WeaponDirection;
            if (forward.sqrMagnitude < 0.5f) return false;
            forward.Normalize();
            try
            {
                origin = controller.FireportPosition;
            }
            catch (Exception)
            {
                return false;
            }
            Transform view = ViewTransform(p);
            up = Vector3.ProjectOnPlane(plan.Centre - origin, forward);
            if (up.sqrMagnitude < 1e-6f || Vector3.Dot(up, view.up) < -0.2f * up.magnitude) up = Vector3.ProjectOnPlane(view.up, forward);
            if (up.sqrMagnitude < 1e-6f) return false;
            up.Normalize();
            // Cross(forward, up) is the gun's left for any world vectors (Unity's handedness). No camera test: with the head
            // turned far to one side (free look) the camera's right runs along the gun and the test was a coin toss
            // (2026-11-29).
            Vector3 left = Vector3.Cross(forward, up).normalized;
            outward = side == HandSide.Left ? left : -left; // this hand's side of the gun
            return true;
        }

        /// <summary>Centripetal Catmull-Rom between p1 and p2 (no loops or overshoot when the points are unevenly spaced).</summary>
        private static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float u)
        {
            float t0 = 0f;
            float t1 = t0 + Knot(p0, p1);
            float t2 = t1 + Knot(p1, p2);
            float t3 = t2 + Knot(p2, p3);
            float t = Mathf.Lerp(t1, t2, u);
            Vector3 a1 = Blend(p0, p1, t0, t1, t), a2 = Blend(p1, p2, t1, t2, t), a3 = Blend(p2, p3, t2, t3, t);
            Vector3 b1 = Blend(a1, a2, t0, t2, t), b2 = Blend(a2, a3, t1, t3, t);
            return Blend(b1, b2, t1, t2, t);
        }

        private static float Knot(Vector3 a, Vector3 b) => Mathf.Max(1e-3f, Mathf.Sqrt(Vector3.Distance(a, b)));

        private static Vector3 Blend(Vector3 a, Vector3 b, float ta, float tb, float t) =>
            tb - ta < 1e-6f ? a : (tb - t) / (tb - ta) * a + (t - ta) / (tb - ta) * b;
    }
}
