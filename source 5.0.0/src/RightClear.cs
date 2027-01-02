using System;
using System.Collections.Generic;
using EFT;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// 1.5.0 (dev 0.9.128, round since 0.9.130; user 2026-12-22): the RIGHT hand on a flip magnifier must not pull its
    /// fingers through it, nor go straight up and then sideways like a machine. It peels off: the fingers open and lift first,
    /// the palm last, while the hand leaves slantwise (about 45 degrees up and to the right) on the one round curve of
    /// src/RightPath.cs; coming to it the same backwards, the fingers close last. Magnifier aside: the same, turned with it.
    /// At the first move on a sight the whole move is tried out with the hand's real shape in this pose (finger and palm
    /// capsules) against the real surfaces of the magnifier and the sight, and the gentlest way that touches nothing is kept.
    /// Max Hand Height (0.9.132, user: "it goes too high"): the arc itself stays under it, measured at the wrist. The fingers
    /// lift and open above it as in 0.9.130 (0.9.132 kept them down too; the user wanted the old finger movement back).
    /// The gun itself (0.9.140, src/RightGun.cs): the hand goes up beside the gun as it held the grip, fingers forward, and
    /// only then turns over onto the sight; the whole way is tried against the gun's real shape, attachments and all.
    /// </summary>
    internal static partial class HandDriver
    {
        private const float GunHalfWidth = 0.035f;    // m, receiver and handguard: used only if the gun's own shape could not be read
        private const float OpenOver = 0.04f;         // m off its spot at which the fingers are open
        private const float TouchAllowed = 0.003f;    // m, how deep a finger may go on the way (user 2026-12-22: up to 3 mm is fine, the flip is one quick move)
        private const float DepthCost = 15f;          // 1 mm deeper than allowed counts as much as the hand going 15 mm higher
        // 0.9.141 (user 2026-12-22: "it remembers to relax only once it is somewhere"): the hand relaxes from the moment it
        // leaves, by time, straight into the loose shape and stays in it. 0.9.140 opened it wide and swung it out over 16 cm
        // and then took both back: a needless wriggle.
        private const float LooseBy = 0.25f;          // share of the reach time at which every finger is loose
        private const float FingersGripFrom = 0.4f;   // going home: share of the time still left when they begin to close on the grip (the trigger finger: F12, mm)
        private const float RightShapeFrom = 0.45f;   // share of the reach time at which the loose hand starts to make the posed shape

        /// <summary>How the hand leaves the magnifier (and comes to it), one for in line and one for aside.</summary>
        private sealed class ClearWay
        {
            internal Vector3 DirLocal;                // Anchor space, in-line terms (the flip turns it)
            internal float Tilt, Open;                // deg the fingers lift; deg per joint they open
            internal float From, Turn;                // shares of the way: from the first to the second one the hand turns to the part
            internal float Shape = RightShapeFrom;    // share of the reach time at which the loose hand starts to make the posed shape
            internal bool Pronate;                    // turns the way a forearm can when that is (nearly) half a turn (src/RightBehind.cs)
            internal float Excess = float.MaxValue;   // m deeper than allowed anywhere (0 or less = clean)
        }

        // The curve bends away at once: without a height limit 52 gives about 45 degrees over the first 6 cm. Peels: deg
        // lifted, deg opened. The gentlest peel that is clean on any rise comes first (0.9.133 went to 50 / 35 before 38 deg);
        // a gentler one tried before it is still taken if it only just touches and keeps the hand much lower (0.9.138: on the
        // Sandstorm Kobra + 2x the thumb tip brushed it by 1 mm, so the hand rose 12 cm instead of 5).
        private static readonly float[] ClearRises = { 52f, 45f, 38f, 30f, 60f, 68f };
        private static readonly Vector2[] ClearPeels = { new Vector2(20f, 20f), new Vector2(35f, 20f), new Vector2(35f, 30f), new Vector2(50f, 35f) };

        // Shares of the way between which the hand turns. Before the first one it goes up beside the gun, fingers forward.
        // Up to 0.9.139 it turned from 0 on and swept its fingers through the receiver.
        private const float TurnFrom = 0.3f, TurnDone = 0.9f;
        private const float PlainTurnFrom = 0.15f, PlainTurnDone = 1f; // knobs, levers, buttons (0.9.146: BuildRightCurve)
        private static readonly Vector2[] ClearTurns =
            { new Vector2(TurnFrom, TurnDone), new Vector2(0.2f, 0.9f), new Vector2(0.4f, 0.9f), new Vector2(0.3f, 0.98f), new Vector2(0.4f, 0.8f) };

        private const float SwingOver = 0.1f;         // m from the grip over which the fingers swing away from the gun; they stay so until the part
        private const float SwingMost = 20f;          // deg of that beside the gun

        private static bool rightClear;               // this move uses it

        // 0.9.149 (user 2026-12-23: "over the top of the sight"): the right hand on a lever or button at the LEFT of the sight,
        // palm down above it, the fingers reaching down its far side. The plain way of knobs / levers / buttons dragged the
        // fingers 8 mm deep through the sight on 10 of 10 sights tried: they have to come over it. So they lift and open on the
        // way as on a flip magnifier (one of the ways tried there), and the hand leaves slantwise. Fixed values, nothing is read
        // or tried in game: clean in the simulation on all ten, on 0 / 18 / 36 mm risers and with the poses changed a little.
        private const float OverRise = 50f, OverTilt = 35f, OverOpen = 30f, OverAcross = 0.6f;
        private static readonly ClearWay OverTheTop = new ClearWay { Tilt = OverTilt, Open = OverOpen, From = PlainTurnFrom, Turn = PlainTurnDone };
        private static bool rightOver;                // this move goes that way

        /// <summary>How this right-hand move's hand lifts and opens on the way; null = the plain way.</summary>
        private static ClearWay RightWay() => rightClear ? clearWay[ClearState()] : rightBehind ? BehindWay : rightOverGun ? OverGunWay : rightOver ? OverTheTop : rightCover ? ThumbToCover : ThumbPushes ? ThumbAcross : null;

        // 0.9.150 (user 2026-12-23: the Aimpoint CS cover too): the right thumb flicks a lens cover open from behind right,
        // reaching across under the lens to the tab at its lower left. The plain way pulled the thumb 8 mm deep through the
        // cover and the receiver; coming in from the right, a little from below and behind, with the fingers slightly lifted
        // and open, it touches nothing there and back (simulated on the real sight and his gun). Fixed values as above. The
        // closing (index finger, from in front of the open cover) is clean on the plain way.
        private static readonly ClearWay ThumbToCover = new ClearWay { Tilt = 20f, Open = 20f, From = PlainTurnFrom, Turn = PlainTurnDone };
        private static bool rightCover;               // this move goes that way

        // 0.9.177 (user 2026-12-31: the thumb's stroke on the MRS and the SUSAT for the right hand too, src/ThumbLever.cs): the thumb
        // lies flat across the sight, so the plain way, in from the side, pulled it 11 mm deep through the MRS. It comes in and leaves
        // along the gun, from behind, as the left one does. Tried outside the game on both sights and his gun, on 0 and 30 mm risers,
        // from both ends of the stroke: no deeper in the sight than the pose itself (2.6 mm), and leaving the grip it brushes the receiver
        // less than the plain way does (4.6 mm at most against 6.8).
        private static readonly ClearWay ThumbAcross = new ClearWay { Tilt = 0f, Open = 0f, From = 0.3f, Turn = 1f, Shape = 0.35f };

        private static Vector3 AcrossDirection(Vector3 up, Vector3 outward) => (outward * 0.5f + up * 0.2f - controller.WeaponDirection.normalized * 0.84f).normalized;

        private static Vector3 CoverDirection(Vector3 up, Vector3 outward) => (outward - up * 0.3f - controller.WeaponDirection.normalized * 0.5f).normalized;

        private static Vector3 OverDirection(Vector3 up, Vector3 outward) =>
            outward * Mathf.Cos(OverRise * Mathf.Deg2Rad) + up * Mathf.Sin(OverRise * Mathf.Deg2Rad);

        /// <summary>Is the posed hand (lever, button) above the sight with its palm down and its fingers across to the far side?</summary>
        private static bool ReachesOver(Player p)
        {
            if (side != HandSide.Right || target == null || (target.Kind != PartKind.Lever && target.Kind != PartKind.Button) || plan == null ||
                plan.Anchor == null || rig == null || !rig.FingersFound || !GunFrame(p, out _, out Vector3 up, out Vector3 outward)) return false;
            Quaternion root = plan.Anchor.rotation * plan.RootRot;
            float across = -Vector3.Dot(root * rig.ForwardLocal, outward), down = -Vector3.Dot(root * rig.NormalLocal, up);
            // 0.9.178 (user 2026-12-31): a button on the hand's own side, pressed by the thumb with the fingers lying over the sight
            // (EKP-8-18, EKP-8-02, REAP-IR as his HE509T mirrored). Lifting and opening them dragged them 6-12 mm through it: straight in from the side.
            // 0.9.185 (4.1.6: 0.9.179): asked of the sight itself (the button is on its right face), not of the line from the barrel to the button: on a side rail (EKP-8-02)
            // that line leans 40 degrees and the hand was sent over the top. Every sight with its button at the right goes one way (his standard).
            bool ownSide = target.Kind == PartKind.Button && poseFrame != null && poseFrame.Anchor == plan.Anchor && Vector3.Dot(plan.PressDirLocal, poseFrame.RightLocal) < -0.9f;
            bool over = across > OverAcross && down > OverAcross && !ownSide;
            if (!editing) Log($"[right hand] {target.Name}: fingers {across:0.00} across the gun, palm {down:0.00} down: {(over ? "over the top of the sight, fingers lifted on the way" : ownSide ? "button on this hand's side, the plain way" : "the plain way")}");
            return over;
        }
        private static readonly ClearWay[] clearWay = new ClearWay[2];

        /// <summary>What was worked out for one magnifier + gun + pose: two ways, nothing else is kept of it.</summary>
        private sealed class ClearPlan
        {
            internal int Housing;                     // the magnifier's mesh
            internal PartSpot[] Gun;                  // the gun's parts (GunParts)
            internal float Height, Margin;            // F12
            internal Vector3 Pos;                     // the pose
            internal Quaternion Rot;
            internal Quaternion[] Fingers;
            internal readonly ClearWay[] Ways = new ClearWay[2];

            internal bool Same(ClearPlan o) => Housing == o.Housing && SameHeights(o) && SamePose(o) && SameGun(Gun, o.Gun);
            internal bool SameHeights(ClearPlan o) => Height == o.Height && Margin == o.Margin;
            internal bool SamePose(ClearPlan o) =>
                (Pos - o.Pos).sqrMagnitude < 1e-6f && Mathf.Abs(Quaternion.Dot(Rot, o.Rot)) > 0.9999f && SameFingers(Fingers, o.Fingers);
        }

        private static readonly List<ClearPlan> clearPlans = new List<ClearPlan>(); // the last one used at the end

        private static int ClearState()
        {
            float f = swinging ? MagnifierAt(actProgress) : modeDone && actProgress >= 1f ? MagnifierAt(1f) : MagnifierAt(0f);
            return f > 0.5f ? 1 : 0;
        }

        private static Vector3 ClearDirection()
        {
            int state = ClearState();
            return (plan.Flip.Rotation(state) * plan.Anchor.TransformDirection(clearWay[state].DirLocal)).normalized;
        }

        private static bool SameFingers(Quaternion[] a, Quaternion[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            // From 1: number 0 is the whole hand as it was turned when the plan was made, so where the player looked. Up to
            // 0.9.142 it counted, and the same gun was read again after every turn of more than 1.6 degrees.
            for (int i = 1; i < a.Length; i++) if (Mathf.Abs(Quaternion.Dot(a[i], b[i])) < 0.9999f) return false;
            return true;
        }

        /// <summary>Log: why the gun has to be read, against the last time with this magnifier.</summary>
        private static string WhyRead(ClearPlan wanted)
        {
            for (int i = clearPlans.Count - 1; i >= 0; i--)
            {
                ClearPlan known = clearPlans[i];
                if (known.Housing != wanted.Housing) continue;
                var why = new List<string>();
                if (!wanted.SamePose(known)) why.Add("the hand pose");
                if (!wanted.SameHeights(known)) why.Add("the height settings");
                if (!SameGun(wanted.Gun, known.Gun)) why.Add($"the gun's parts ({known.Gun.Length} then, {wanted.Gun.Length} now; new or moved: {NewParts(wanted.Gun, known.Gun)})");
                return "changed since the last time: " + string.Join(", ", why);
            }
            return "first time with this magnifier";
        }

        /// <summary>Start of a right-hand move. gripPos / gripRot = the hand bone on the grip now.</summary>
        private static void PlanRightClear(Player p, Transform weaponRoot, Vector3 gripPos, Quaternion gripRot)
        {
            rightClear = false;
            clearJob = null;
            PlanBehind(p, weaponRoot);
            PlanTilt();
            rightOver = !rightBehind && ReachesOver(p);
            rightOverGun = rightTilts && !rightOver && rig != null && rig.FingersFound;
            if (rightOverGun && !editing) Log($"[right hand] {target.Name}: the hand stands over the gun behind the sight: up beside the gun and over it, there and back");
            rightCover = !rightBehind && side == HandSide.Right && target != null && target.IsCover && plan != null && plan.FlipMover == FlipMover.ThumbOnly && rig != null && rig.FingersFound;
            if (side != HandSide.Right || target == null || target.Kind != PartKind.Magnifier || plan?.Flip == null || plan.Anchor == null || rig == null ||
                !rig.FingersFound || plan.Fingers == null || plan.FlipMover != FlipMover.WholeHand || plan.CloseFlip || plan.FlipFollow < 0.99f) return;
            try
            {
                if (!LooseReady() || !GunFrame(p, out _, out Vector3 up, out Vector3 outward)) return;
                // The usual first way, until (and unless) something better is known.
                clearWay[0] = clearWay[1] = NewWay(ClearPeels[0], ClearTurns[0], ClearRises[0], up, outward);
                rightClear = true;
                if (editing) return; // posing: the hand sits on the part, its way does not matter
                var clock = System.Diagnostics.Stopwatch.StartNew();
                Transform home = target.HomeHousing != null ? target.HomeHousing : target.Home;
                MeshFilter shape = home.GetComponent<MeshFilter>() ?? home.GetComponentInChildren<MeshFilter>(true);
                List<GunPart> parts = GunParts(weaponRoot, up, outward, out PartSpot[] spots);
                var wanted = new ClearPlan
                {
                    Housing = shape != null && shape.sharedMesh != null ? shape.sharedMesh.GetInstanceID() : 0, Gun = spots,
                    Height = Settings.MaxHandHeight, Margin = Settings.MaxHandHeightMargin, Pos = plan.RootPos, Rot = plan.RootRot, Fingers = (Quaternion[])plan.Fingers.Clone(),
                };
                int at = clearPlans.FindIndex(wanted.Same);
                clearLookup = clock.Elapsed.TotalMilliseconds;
                if (at >= 0)
                {
                    ClearPlan known = clearPlans[at];
                    clearPlans.RemoveAt(at);
                    clearPlans.Add(known);
                    clearWay[0] = known.Ways[0];
                    clearWay[1] = known.Ways[1];
                    Log($"[right hand] this gun and sight are known, nothing read (looked up in {clearLookup:0.00} ms)");
                    return;
                }
                Log($"[right hand] the gun is read now, {WhyRead(wanted)}");
                // The gun moves while this goes on (pulled in, sway): the grip is kept relative to it.
                clearFrames = 0;
                clearLongest = clearTotal = clearReading = clearPoints = 0d;
                clearJob = WorkOutRightClear(p, wanted, parts, plan.Anchor.InverseTransformPoint(gripPos), Quaternion.Inverse(plan.Anchor.rotation) * gripRot);
            }
            catch (Exception error)
            {
                Plugin.Log.LogWarning(Plugin.LogTag + " [right hand] the way round the gun and the magnifier was not worked out, the usual first way: " + error);
            }
        }

        private static ClearWay NewWay(Vector2 peel, Vector2 turn, float rise, Vector3 up, Vector3 outward) => new ClearWay
        {
            DirLocal = plan.Anchor.InverseTransformDirection(outward * Mathf.Cos(rise * Mathf.Deg2Rad) + up * Mathf.Sin(rise * Mathf.Deg2Rad)).normalized,
            Tilt = peel.x, Open = peel.y, From = turn.x, Turn = turn.y,
        };

        /// <summary>The work itself, one small step at a time (StepRightClear, src/RightGun.cs).</summary>
        private static IEnumerator<bool> WorkOutRightClear(Player p, ClearPlan result, List<GunPart> parts, Vector3 gripLocal, Quaternion gripTurn)
        {
            IEnumerator<bool> read = ReadHousing();
            while (read.MoveNext()) yield return true;
            if (housing.Count < 8 || !GunFrame(p, out Vector3 origin, out Vector3 up, out Vector3 outward)) yield break;
            gunBody = null;
            read = HandRoom(p, gripLocal, gripTurn);
            while (read.MoveNext()) yield return true;
            read = ReadGun(parts);
            while (read.MoveNext()) yield return true;
            for (int state = 0; state < 2; state++)
            {
                ClearWay best = null;
                string bestBy = null;
                float bestAngle = 0f, bestWrist = 0f, bestTop = 0f, bestCost = float.MaxValue;
                bool clean = false;
                int tried = 0;
                foreach (Vector2 peel in ClearPeels)
                foreach (Vector2 turn in ClearTurns)
                foreach (float rise in ClearRises)
                {
                    if (clean) break;
                    if (!GunFrame(p, out origin, out up, out outward)) yield break;
                    ClearWay way = NewWay(peel, turn, rise, up, outward);
                    way.Excess = TryRightWay(way, state, plan.Anchor.TransformPoint(gripLocal), plan.Anchor.rotation * gripTurn, origin, up, outward, bestCost,
                        out string by, out float angle, out float wrist, out float top, out float cost, out bool gaveUp);
                    tried++;
                    if (!gaveUp) // else dearer than the best one so far
                    {
                        clean = way.Excess <= 0.0005f; // half a millimetre is not worth trying the rest
                        bestCost = cost;
                        best = way;
                        bestBy = by;
                        bestAngle = angle;
                        bestWrist = wrist;
                        bestTop = top;
                    }
                    yield return true;
                }
                if (best == null) yield break;
                result.Ways[state] = best;
                Log($"[right hand] way to and off the magnifier {(state == 0 ? "in line" : "aside")}: turns between {best.From * 100f:0}% and {best.Turn * 100f:0}% of the way, {bestAngle:0} deg up over the last 6 cm, " +
                    $"fingers lift {best.Tilt:0} deg and open {best.Open:0} deg a joint; wrist at most {bestWrist * 1000f:0} mm over its spot, the hand's highest point {bestTop * 1000f:0} mm higher; " +
                    $"{(best.Excess <= 0f ? "touches nothing" : $"touches by {best.Excess * 1000f:0.0} mm too much ({bestBy})")}, {tried} tried{(housingExact ? "" : "; housing shape not readable, its box")}{(gunBody != null ? "" : "; the gun's shape is not known")}");
            }
            gunBody = null; // done with it: only the two ways are kept
            clearPlans.Add(result);
            if (clearPlans.Count > KeptPlans) clearPlans.RemoveAt(0);
            if (weight > 0f || phase != Phase.Reach) yield break; // the hand is under way: no jump, from the next move on
            clearWay[0] = result.Ways[0];
            clearWay[1] = result.Ways[1];
        }

        /// <summary>The whole move tried out, from the part back to where the hand lets go of the grip: how much deeper than
        /// allowed anything goes into the magnifier, the sight or the gun (0 or less = clean), what, and the slant it leaves
        /// at. Given up as soon as it costs as much as giveUpAt (WayCost).</summary>
        private static float TryRightWay(ClearWay way, int state, Vector3 gripPos, Quaternion gripRot, Vector3 origin, Vector3 up, Vector3 outward,
            float giveUpAt, out string by, out float angle, out float wrist, out float top, out float cost, out bool gaveUp)
        {
            by = null;
            angle = wrist = top = cost = 0f;
            gaveUp = true;
            Vector3 part = PartBone(state, out Quaternion partRot);
            Vector3 dir = (plan.Flip.Rotation(state) * plan.Anchor.TransformDirection(way.DirLocal)).normalized;
            float whole = BuildRightCurve(gripPos, part, dir, origin, up, outward);
            float restIn = 0f, restGun = 0f, restTop = 0f, excess = -1f, dragged = 0f, step;
            for (float back = 0f; back < whole - GunSkip; back += step)
            {
                step = back < 0.03f ? 0.005f : back < 0.3f ? 0.012f : 0.018f;
                List<HandRig.Capsule> hand = HandOnWay(way, gripRot, part, partRot, whole, back, out Vector3 pos);
                float off = Vector3.Distance(pos, part);
                if (off <= 0.065f && off > 0.02f) angle = Mathf.Atan2(Vector3.Dot(pos - part, up), Vector3.Dot(pos - part, outward)) * Mathf.Rad2Deg;
                if (back > 0f)
                {
                    wrist = Mathf.Max(wrist, Vector3.Dot(pos - part, up));
                    top = Mathf.Max(top, HandTop(hand, origin, up) - restTop);
                }
                float deep = InMagnifier(hand, state == 1, out string deepBy), gun = InGun(hand, out string gunBy);
                if (gunBody == null)
                {
                    gunBy = "beside the gun";
                    foreach (HandRig.Capsule c in hand)
                        for (int i = 0; i <= 2; i++)
                        {
                            Vector3 q = Vector3.Lerp(c.A, c.B, i * 0.5f) - origin;
                            float height = Vector3.Dot(q, up);
                            if (height > -0.02f && height < 0.045f) gun = Mathf.Max(gun, GunHalfWidth + c.R - Vector3.Dot(q, outward));
                        }
                }
                if (back <= 0f)
                {
                    restIn = deep;
                    restGun = gun;
                    restTop = HandTop(hand, origin, up);
                    continue;
                }
                // Near its spot a finger may stay as deep as the pose has it (and 2 mm more while it comes loose).
                float over = deep - (off < 0.025f ? Mathf.Max(TouchAllowed, restIn + 0.002f) : TouchAllowed);
                float overGun = gun - (off < 0.025f || gunBody == null ? Mathf.Max(TouchAllowed, restGun + 0.002f) : TouchAllowed);
                if (over > excess) { excess = over; by = $"{deepBy}, {off * 1000f:0} mm off"; }
                if (overGun > excess) { excess = overGun; by = $"{gunBy}, {off * 1000f:0} mm off"; }
                dragged += Mathf.Max(0f, Mathf.Max(over, overGun)) * step / 0.012f;
                cost = WayCost(top, excess) + dragged;
                if (cost >= giveUpAt) return excess;
            }
            gaveUp = false;
            return excess;
        }

        /// <summary>The hand copy put where it is back metres before the part on the curve just built (BuildRightCurve), in that way's shape.</summary>
        private static List<HandRig.Capsule> HandOnWay(ClearWay way, Quaternion gripRot, Vector3 part, Quaternion partRot, float whole, float back, out Vector3 pos)
        {
            pos = OnRightCurve(whole - back);
            Quaternion rot = RightTurn(gripRot, partRot, 1f - back / whole, whole - back, way);
            rig.LoadFingers(plan.Fingers);
            OpenFingers(way, Vector3.Distance(pos, part));
            // The share of the time at which the hand is there: RightHandAt goes Ease(e) of the way, this is that backwards.
            float form = ShapeAt(0.5f - Mathf.Sin(Mathf.Asin(Mathf.Clamp(1f - 2f * (1f - back / whole), -1f, 1f)) / 3f), RightShapeFrom);
            if (form < 1f) for (int i = 1; i < rig.CopyBones.Length; i++) rig.CopyBones[i].localRotation = Quaternion.Slerp(looseFingers[i], rig.CopyBones[i].localRotation, form);
            rig.RootFromIkBone(pos, rot, out Vector3 copyPos, out Quaternion copyRot);
            rig.Root.SetPositionAndRotation(copyPos, copyRot);
            return rig.BuildCapsules(0f, Vector3.zero, true, HandRig.Parts.Palm | HandRig.Parts.Fingers, null);
        }

        /// <summary>What a way costs, metres: how high the hand's highest point goes, plus how much too deep anything touches (TryRightWay adds for how long).</summary>
        private static float WayCost(float top, float excess) => Mathf.Max(0f, top) + DepthCost * Mathf.Max(0f, excess);

        /// <summary>The hand bone on the magnifier, in line (0) or aside (1).</summary>
        private static Vector3 PartBone(int state, out Quaternion rot)
        {
            Vector3 rootPos = plan.Anchor.TransformPoint(plan.RootPos);
            Quaternion rootRot = plan.Anchor.rotation * plan.RootRot;
            if (state == 1) plan.Flip.Pose(ref rootPos, ref rootRot, 1f);
            rig.IkBonePose(rootPos, rootRot, out Vector3 pos, out rot);
            return pos;
        }

        /// <summary>The hand's highest point above the barrel line.</summary>
        private static float HandTop(List<HandRig.Capsule> hand, Vector3 origin, Vector3 up)
        {
            float top = float.MinValue;
            foreach (HandRig.Capsule c in hand) top = Mathf.Max(top, Mathf.Max(Vector3.Dot(c.A - origin, up), Vector3.Dot(c.B - origin, up)));
            return top;
        }

        private static void OpenFingers(ClearWay way, float off)
        {
            // Leads the hand: the fingers move from the first moment, the hand only gathers way.
            float open = way.Open * Mathf.Sin(Mathf.PI * 0.5f * Mathf.Sqrt(Mathf.Clamp01(off / OpenOver)));
            OpenAll(open); // CurlAxis: AxisParent curled the middle and tip joints instead (up to 0.9.133: a claw)
        }

        /// <summary>The hand bone's angle at that share of the way (0 = grip, 1 = part; gone = metres from the grip): beside the gun as on
        /// the grip, then turning over to the part, the fingers lifted most just off it.</summary>
        private static Quaternion RightTurn(Quaternion grip, Quaternion part, float share, float gone, ClearWay way)
        {
            float from = way != null ? way.From : PlainTurnFrom, to = way != null ? way.Turn : PlainTurnDone;
            float turned = Ease((share - from) / (to - from));
            Quaternion rot = way != null && way.Pronate && rig.FingersFound ? Pronated(grip, part, turned) : Quaternion.Slerp(grip, part, turned);
            if (!rig.FingersFound) return rot;
            if (way == null) return rot;
            // Off the part it rises to way.Tilt; from there back to the grip it stays (at most SwingMost), one swing, no to and fro.
            float peel = Mathf.Pow(Mathf.Clamp01((1f - share) / 0.75f), 0.6f), tilt = way.Tilt * Mathf.Sin(Mathf.PI * peel);
            if (peel > 0.5f) tilt = Mathf.Max(tilt, Mathf.Min(way.Tilt, SwingMost));
            tilt *= AtOnce(gone / SwingOver);
            if (tilt <= 0.01f) return rot;
            rig.RootFromIkBone(Vector3.zero, rot, out _, out Quaternion root);
            return Quaternion.AngleAxis(tilt, Vector3.Cross(root * rig.ForwardLocal, root * -rig.NormalLocal).normalized) * rot;
        }

        /// <summary>The right hand's angle this frame (RightHandAt has set how far along the way it is).</summary>
        private static Quaternion RightHandTurn(Quaternion grip, Quaternion part) =>
            RightTurn(grip, part, rightWhole > 0.001f ? rightGone / rightWhole : 1f, rightGone, RightWay());

        /// <summary>How deep the hand copy, where it stands now, is in the magnifier or the sight itself.</summary>
        private static float InMagnifier(List<HandRig.Capsule> hand, bool aside, out string by)
        {
            by = null;
            Matrix4x4 toHousing = HousingFrame().inverse;
            Quaternion back = Quaternion.identity;
            Vector3 there = Vector3.zero, here = Vector3.zero;
            if (aside)
            {
                here = plan.Flip.Space.position; // any point: where the flip takes it, and its turn, give the way back
                there = plan.Flip.Point(here, 1f);
                back = Quaternion.Inverse(plan.Flip.Rotation(1f));
            }
            float worst = 0f;
            foreach (HandRig.Capsule c in hand)
            {
                Vector3 a = aside ? back * (c.A - there) + here : c.A, b = aside ? back * (c.B - there) + here : c.B;
                float deep = housing.Penetration(toHousing.MultiplyPoint3x4(a), toHousing.MultiplyPoint3x4(b), c.R);
                if (deep > worst) { worst = deep; by = c.Name; }
                deep = sightBody.Penetration(toHousing.MultiplyPoint3x4(c.A), toHousing.MultiplyPoint3x4(c.B), c.R);
                if (deep > worst) { worst = deep; by = c.Name + " into the sight itself"; }
            }
            return worst;
        }

        // The magnifier (in line) and the rest of the sight as points on their real surfaces, 3 mm apart, kept per sight.
        private static PointCloud housing, sightBody;
        private static Transform housingOf;
        private static bool housingExact;

        /// <summary>Metres, rigid with the sight (no scale in it).</summary>
        private static Matrix4x4 HousingFrame() => Matrix4x4.TRS(plan.Flip.Space.position, plan.Flip.Space.rotation, Vector3.one);

        /// <summary>Reads the magnifier and the sight into housing / sightBody, in small steps.</summary>
        private static IEnumerator<bool> ReadHousing()
        {
            Transform home = target.HomeHousing != null ? target.HomeHousing : target.Home;
            if (housingOf != null && housingOf == home) yield break;
            housingOf = null;
            housingExact = true;
            housing = new PointCloud();
            sightBody = new PointCloud();
            var body = new List<MeshFilter>();
            Transform homeMode = target.Home.parent, awayMode = target.Away != null ? target.Away.parent : null;
            if (target.BodyRoot != null)
                foreach (MeshFilter f in target.BodyRoot.GetComponentsInChildren<MeshFilter>(false))
                {
                    Renderer r = f.GetComponent<Renderer>();
                    if (r == null || !r.enabled || WeaponPoints.IsLowLodName(f.name) || f.GetComponent<CollimatorSight>() != null ||
                        (homeMode != null && f.transform.IsChildOf(homeMode) && !StaysPut(f, awayMode)) ||
                        (awayMode != null && f.transform.IsChildOf(awayMode) && !StaysPut(f, homeMode))) continue;
                    body.Add(f);
                }
            yield return true;
            MeshFilter shell = home.GetComponent<MeshFilter>() ?? home.GetComponentInChildren<MeshFilter>(true);
            ReadMesh(shell);
            yield return true;
            IEnumerator<bool> add = AddSurface(housing, shell);
            while (add.MoveNext()) yield return true;
            foreach (MeshFilter f in body)
            {
                if (f == null) continue;
                ReadMesh(f);
                yield return true;
                add = AddSurface(sightBody, f);
                while (add.MoveNext()) yield return true;
            }
            housing.Done();
            sightBody.Done();
            housingOf = home;
            Log($"[right hand] shape of {home.name}: {housing.Count} points, the sight around it {sightBody.Count} ({string.Join(", ", sightBody.PartNames)})");
        }

        private static void ReadMesh(MeshFilter f)
        {
            if (f == null || f.sharedMesh == null) return;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            MeshReader.Get(f.sharedMesh); // kept there
            clearReading += clock.Elapsed.TotalMilliseconds;
        }

        /// <summary>
        /// A part inside a mode's own object that does not move with the magnifier: the other mode has the same shape on the
        /// same spot (the Sandstorm sights carry the whole red dot sight in both modes; it was missing from what the hand
        /// keeps clear of up to 0.9.137).
        /// </summary>
        private static bool StaysPut(MeshFilter f, Transform otherMode)
        {
            if (otherMode == null || f.sharedMesh == null) return false;
            foreach (MeshFilter g in otherMode.GetComponentsInChildren<MeshFilter>(true))
                if (g.sharedMesh == f.sharedMesh && (g.transform.position - f.transform.position).sqrMagnitude < 1e-6f &&
                    Quaternion.Angle(g.transform.rotation, f.transform.rotation) < 0.5f) return true;
            return false;
        }

        private static IEnumerator<bool> AddSurface(PointCloud cloud, MeshFilter f)
        {
            if (f == null || f.sharedMesh == null) yield break;
            MeshGeometry g = MeshReader.Get(f.sharedMesh);
            if (g == null) yield break;
            if (g.FromBounds)
            {
                if (cloud != housing) yield break; // only its box is known: could be a big box round nothing
                housingExact = false;
            }
            cloud.BeginPart(f.name);
            IEnumerator<bool> add = cloud.AddSurface(g, HousingFrame().inverse * f.transform.localToWorldMatrix, 0.003f);
            var clock = new System.Diagnostics.Stopwatch();
            bool more = true;
            while (more)
            {
                clock.Restart();
                more = add.MoveNext();
                clearPoints += clock.Elapsed.TotalMilliseconds;
                yield return true;
            }
        }

        /// <summary>
        /// The fingers on the way (every right-hand move): all of them relax from the very start, then a loose hand that slowly
        /// makes the posed shape from about half way, done as it arrives. Going home they close on the grip the same way
        /// backwards, but the trigger finger stays loose until just before the trigger (F12, 5 mm; user 2026-12-22).
        /// </summary>
        private static void HoldRightFingers(float e, Vector3 part)
        {
            if (!LooseReady()) return;
            if (fingerTurning == FlipMover.WholeHand && !ThumbPushes) rig.LoadFingers(plan.Fingers); // else TargetPose's flick / the pushing thumb set them this frame
            if (e >= 1f) beenOnPart = true;
            ClearWay way = RightWay();
            float form = ShapeAt(e, way != null ? way.Shape : RightShapeFrom);
            if (!editing && way != null) OpenFingers(way, Vector3.Distance(bonePosition, part));
            float index = beenOnPart ? Ease(rightGone / Mathf.Max(0.0001f, Settings.TriggerFingerBack / 1000f)) : AtOnce(e / LooseBy);
            float others = AtOnce(e / (beenOnPart ? FingersGripFrom : LooseBy));
            MixFingers(form, others, index);
            WatchShape(e, form);
        }
    }
}
