using EFT;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// 1.5.0 (dev 0.9.127, user 2026-12-21: "from the grip to the scope the right hand moves like lightning, and so on
    /// the way back"). The shared way there spends half the time on the way round the gun's side (from the grip about half a
    /// metre) and the other half on the last 7 cm onto the part: the first stretch was several times too fast, the last one
    /// slow. The right hand takes the same route as ONE curve through all its points, at one pace: it starts gently, is
    /// fastest half way and slows down onto the part (and the same backwards), with its own times (F12). Hurried only when
    /// something waits for it: a shot (Fire: Hand Back In), a reload / door or sprinting (the shared Return Time).
    /// </summary>
    internal static partial class HandDriver
    {
        private const int RightSamples = 48;
        private static readonly Vector3[] rightCurve = new Vector3[RightSamples + 1];
        private static readonly float[] rightLengths = new float[RightSamples + 1];
        private static float rightGone, rightWhole; // m, this frame: from the grip along the way / the whole way

        private static float rightMoveEndedAt = -10f; // HandTurns.DropReason: commands kept meanwhile wait 2 s from here

        private static float RightReachSeconds => Settings.RightReachTime;

        private static float RightReturnSeconds(Player p) =>
            CommandsWaiting || p.IsSprintEnabled ? Mathf.Min(Settings.RightReturnTime, Settings.ReturnTime.Value) : Settings.RightReturnTime;

        /// <summary>
        /// The way as one round curve (0.9.130, user 2026-12-22: "rounder, no corners"): a single cubic arc that leaves the grip
        /// outwards and a little down, swings round the gun's side and comes onto the part slantwise along dir. Returns its length.
        /// Max Hand Height (0.9.132, user 2026-12-22): the arc itself gets flatter until it stays under it, no flat top cut into it.
        /// turned (0.9.146) = degrees between the hand on the grip and on the part, for knobs, levers and buttons; -1 = flip
        /// magnifiers, whose way the planner tries out. User 2026-12-22, TAC30 with the hand on top of its ring: "like a cramp"
        /// on leaving / landing there. The hand has to turn 129 deg there (95 at the ring's side) and did it all in the middle of
        /// the way while it dropped: the fingertips swept right, left and right again (324 mm to and fro) and through the scope.
        /// Now it turns over (nearly) the whole way (PlainTurnFrom), leaves the part without the hook upwards, and swings the
        /// wider and higher round the gun the more it has to turn, so the fingers come round over the scope.
        /// </summary>
        private static float BuildRightCurve(Vector3 grip, Vector3 part, Vector3 dir, Vector3 origin, Vector3 up, Vector3 outward, float turned = -1f)
        {
            float chord = Vector3.Distance(grip, part), pull = Mathf.Clamp(chord, 0.1f, 0.3f), room = RightRoom(part, origin, up);
            Vector3 p1 = grip + outward * Mathf.Clamp(chord * 0.55f, 0.1f, 0.16f) - up * Settings.RoundDrop;
            if (turned >= 0f)
            {
                float over = Mathf.InverseLerp(95f, 130f, turned);
                pull = Mathf.Min(0.1f, chord * 0.5f);
                p1 = grip + outward * Mathf.Clamp(chord * (0.7f + 0.25f * over), 0.1f, 0.32f) + up * (chord * 0.3f * over);
            }
            float h0 = Vector3.Dot(grip - part, up), h1 = Vector3.Dot(p1 - part, up), rise = Vector3.Dot(dir, up);
            if (rise > 0f && Peak(h0, h1, rise * pull) > room)
            {
                float low = Mathf.Min(0.04f, pull), high = pull;
                for (int i = 0; i < 12; i++)
                {
                    float middle = (low + high) * 0.5f;
                    if (Peak(h0, h1, rise * middle) > room) high = middle;
                    else low = middle;
                }
                pull = low;
            }
            return FillRightCurve(grip, p1, part + dir * pull, part);
        }

        private static float FillRightCurve(Vector3 grip, Vector3 p1, Vector3 p2, Vector3 part)
        {
            rightCurve[0] = grip;
            rightLengths[0] = 0f;
            for (int i = 1; i <= RightSamples; i++)
            {
                float t = (float)i / RightSamples, s = 1f - t;
                rightCurve[i] = s * s * s * grip + 3f * s * s * t * p1 + 3f * s * t * t * p2 + t * t * t * part;
                rightLengths[i] = rightLengths[i - 1] + Vector3.Distance(rightCurve[i - 1], rightCurve[i]);
            }
            return rightLengths[RightSamples];
        }

        /// <summary>How far above its spot on the part the hand may go (m): Max Hand Height / Margin Over Part, as for the left hand.</summary>
        private static float RightRoom(Vector3 part, Vector3 origin, Vector3 up)
        {
            float cap = Settings.MaxHandHeight;
            return cap > 0.0005f ? Mathf.Max(cap - Vector3.Dot(part - origin, up), Mathf.Max(0f, Settings.MaxHandHeightMargin)) : float.MaxValue;
        }

        /// <summary>Highest point of the arc above the part (0), from the heights of its other three points.</summary>
        private static float Peak(float h0, float h1, float h2)
        {
            float peak = float.MinValue;
            for (int i = 0; i <= 40; i++)
            {
                float t = i / 40f, s = 1f - t;
                peak = Mathf.Max(peak, s * s * s * h0 + 3f * s * s * t * h1 + 3f * s * t * t * h2);
            }
            return peak;
        }

        private static Vector3 OnRightCurve(float gone)
        {
            for (int i = 1; i <= RightSamples; i++)
            {
                if (rightLengths[i] < gone) continue;
                float span = rightLengths[i] - rightLengths[i - 1];
                return span < 1e-6f ? rightCurve[i] : Vector3.Lerp(rightCurve[i - 1], rightCurve[i], (gone - rightLengths[i - 1]) / span);
            }
            return rightCurve[RightSamples];
        }

        /// <summary>The right hand at e of its move (0 = on the grip, 1 = on the part); turned = degrees between its two ends.</summary>
        private static Vector3 RightHandAt(Player p, Vector3 grip, Vector3 via, Vector3 part, float e, float turned)
        {
            float t = Ease(e);
            if (!Settings.RoundGun || gunTookHand || controller == null || plan == null || plan.Anchor == null ||
                !GunFrame(p, out Vector3 origin, out Vector3 up, out Vector3 outward))
            {
                rightWhole = Vector3.Distance(grip, part);
                rightGone = t * rightWhole;
                return Vector3.Lerp(grip, part, t);
            }
            Vector3 dir = rightClear ? ClearDirection() : rightOver ? OverDirection(up, outward) : rightCover ? CoverDirection(up, outward) : ThumbPushes && !rightBehind && !rightOverGun ? AcrossDirection(up, outward) : ((via - part).normalized + outward * 0.6f).normalized;
            rightWhole = rightBehind ? BuildBehindCurve(grip, part, up, outward, BehindLeave, BehindLand) : rightOverGun ? BuildBehindCurve(grip, part, up, outward, OverGunLeave, OverGunLand) :
                BuildRightCurve(grip, part, dir, origin, up, outward, rightClear ? -1f : turned);
            rightGone = t * rightWhole;
            return OnRightCurve(rightGone);
        }
    }
}
