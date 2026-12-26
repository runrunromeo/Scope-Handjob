using System;
using EFT;
using RootMotion.FinalIK;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// Left arm, gun not mounted: elbow and shoulder give way so the wrist need not bend so far (user 2026-12-24 for SPT 5.0,
    /// brought over to 4.1.6 on 2026-12-25). The game bends the left elbow towards a spot on the gun made for a hand on the
    /// handguard: far ahead and low. With the hand back at a sight that leaves the elbow under the gun and the wrist bent up to
    /// 90 deg. Stance Overhaul puts the elbow down / left / back of the shoulder (its ElbowIKPatch: the same line in the same
    /// frame as LeftArmFrame.Rest), and all poses were made with that. So at the part the elbow starts from there, with or
    /// without Stance Overhaul (with it nothing changes while the wrist is within the limits), and then (LeftPlan):
    /// - wrist bent too far towards the thumb / little finger (Specter DR, hand upright close to the face: the elbow is in
    ///   front of the hand, 83 deg): the shoulder is drawn back, then the elbow comes in towards the body;
    /// - else wrist bent too far (zoom rings, hand on top: palm down, 60 deg): the elbow goes out to the left, level with the
    ///   arm at most.
    /// - a dial on top of the sight, turned by the wrist alone (user 2026-12-25, Tasco ProPoint): the elbow keeps one place, out
    ///   to the left and well off the gun, all through the twist (LeftPlanWrist).
    /// The hand stays where it is: the elbow only moves on its circle about the line shoulder - wrist. Blended with the move.
    /// </summary>
    internal static partial class HandDriver
    {
        private const float LeftElbowTurnSpeed = 360f; // degrees a second round the circle, when the hand's place on the part turns
        private const float LeftBackSpeed = 0.6f;      // m a second, the shoulder
        private const float LeftElbowLevel = 90f;      // degrees from hanging straight down: level with the arm, no higher
        private const float LeftElbowIn = -20f;        // degrees: as far in towards the body as it goes
        private const float LeftInFull = 15f;          // degrees too much sideways bend for all of the way in, less for less: no jump as the lever goes over
        private const float LeftElbowTwistOut = 40f;   // degrees: a dial on top, the elbow is at least this far out in the middle of the twist
        private const float LeftBackWorth = 1f / 12f;  // degrees less bend for each mm the shoulder goes back, or it stays
        private const float LeftBackReach = 0.88f;     // share of the arm's length: the shoulder goes no farther from the part
        private static readonly Vector3 LeftHandForward = new Vector3(-1f, 0f, 0f); // hand bone: from the wrist to the knuckles, as the forearm runs into it
        private static readonly Vector3 LeftHandPalm = new Vector3(0f, -1f, 0f), LeftHandThumb = new Vector3(0f, 0f, 1f);

        private static Vector3 partHandPos;            // this frame's place of the hand on the part (Step)
        private static Quaternion partHandRot;
        private static int partHandFrame = -1;
        // Lever / button: where it turns, how far the whole throw is and how far it is now (degrees from the posed spot).
        // Full 0 = pressed, or pushed and back again: the arm keeps the place it has for the posed spot.
        private static bool throwKnown;
        private static Vector3 throwPivot, throwAxis;
        private static float throwFull, throwNow;
        private static bool throwWrist;                // a dial on top: only the wrist turns, the elbow stays
        private static bool leftElbowOut;              // leftElbowTurn and leftBack are this move's
        private static float leftElbowTurn;            // where the elbow is on its circle with the hand on the part (degrees)
        private static float leftBack, leftBackWant;   // how far the shoulder is drawn back with the hand on the part (m); not forward again before going home
        private static readonly ErrorGate leftElbowErrors = new ErrorGate("the left elbow");
        private static Transform leftGoal;             // moved for this one solve, put back after it
        private static Vector3 leftGoalLocal;
        private static IKSolverLimb leftGoalSolver;
        private static IKSolverLimb.BendModifier leftGoalModifier;
        private static Player leftCollarPlayer;
        private static Transform leftCollar;           // turned for this frame's picture; the animation sets it again
        private static Quaternion leftCollarOriginal, leftCollarSet;
        private static bool leftCollarTurned, leftCollarRefused;

        /// <summary>Step: where the hand belongs on the part this frame (twist and flip included).</summary>
        private static void NoteHandOnPart(Vector3 pos, Quaternion rot)
        {
            partHandPos = pos;
            partHandRot = rot;
            partHandFrame = Time.frameCount;
        }

        /// <summary>TargetPose: this lever / twist button turns the hand about this line, now of full degrees.</summary>
        private static void NoteThrow(Vector3 pivot, Vector3 axis, float full, float now)
        {
            throwPivot = pivot;
            throwAxis = axis;
            throwFull = full;
            throwNow = now;
        }

        /// <summary>Right before the arms are solved, after the elbow smoothing.</summary>
        internal static void LeftElbow(Player p)
        {
            RestoreLeftGoal();
            if (phase == Phase.Idle || p != player || side != HandSide.Left || Settings.LeftWristBend >= 89.5f || // 90 = the game's arm
                p.MovementContext == null || mountShare >= 1f || leftElbowErrors.Off) // mounted: LeanShoulder, ElbowDownForEye
            {
                leftElbowOut = false;
                return;
            }
            if (partHandFrame != Time.frameCount) return;
            try
            {
                LimbIK[] limbs = Limbs(p);
                IKSolverLimb s = limbs != null && limbs.Length > 0 && limbs[0] != null ? limbs[0].solver : null;
                Transform goal = s?.bendGoal;
                Transform frame = p.ProceduralWeaponAnimation?.HandsContainer?.TrackingTransform;
                Transform upperArm = s?.bone1?.transform;
                if (goal == null || frame == null || upperArm == null || s.bone2?.transform == null || s.bone3?.transform == null) return;
                Vector3 shoulder = upperArm.position, elbow = s.bone2.transform.position, wrist = s.bone3.transform.position;
                float upper = Vector3.Distance(shoulder, elbow), lower = Vector3.Distance(elbow, wrist);
                Quaternion turned = frame.rotation;
                Vector3 down = turned * Vector3.down, left = turned * Vector3.left, forward = turned * Vector3.forward;
                if (!leftElbowOut) leftCollarRefused = HangsOnGun(p, upperArm.parent);
                Transform collar = leftCollarRefused ? null : upperArm.parent;
                ShoulderBack back = ShoulderBack.Make(shoulder, collar != null ? (Vector3)collar.position : shoulder, forward);

                // Where the arm belongs with the hand on the part.
                if (!leftElbowOut) leftBackWant = 0f;
                float had = leftElbowOut ? leftBack : -1f, want;
                LeftArmFrame arm = new LeftArmFrame { Back = back, Upper = upper, Lower = lower, Down = down, Left = left, Forward = forward };
                if (throwKnown)
                {
                    HandAtEnds(out Vector3 posA, out Quaternion rotA, out Vector3 posB, out Quaternion rotB, out float share01);
                    if (throwWrist ? !LeftPlanWrist(arm, posA, rotA, posB, rotB, ref leftBackWant, out want)
                            : !LeftPlanOver(arm, posA, rotA, posB, rotB, share01, ref leftBackWant, out want)) return;
                    had = had < 0f ? leftBackWant : Mathf.MoveTowards(had, leftBackWant, LeftBackSpeed * Time.deltaTime);
                }
                else if (!LeftPlan(arm, partHandPos, partHandRot, Settings.LeftWristBend, Settings.LeftWristSide,
                             Settings.LeftShoulderBack, LeftBackSpeed * Time.deltaTime, ref leftBackWant, ref had, out want)) return;
                leftBack = had;
                if (!leftElbowOut) leftElbowTurn = want;
                leftElbowOut = true;
                leftElbowTurn += Mathf.Clamp(Mathf.DeltaAngle(leftElbowTurn, want), -LeftElbowTurnSpeed * Time.deltaTime, LeftElbowTurnSpeed * Time.deltaTime);

                // The shoulder, by its share of the move, as far as the arm still reaches the hand.
                float share = Ease(weight) * (1f - Ease(mountShare)), draw = leftBack * share; // just off the mount: takes over bit by bit
                if (collar != null && draw > 0.0002f)
                {
                    float limit = Mathf.Max((upper + lower) * 0.95f, Vector3.Distance(shoulder, bonePosition));
                    draw = back.Within(draw, bonePosition, limit);
                    leftCollar = collar;
                    leftCollarPlayer = p;
                    leftCollarOriginal = collar.localRotation;
                    collar.rotation = back.Turn(draw) * (Quaternion)collar.rotation;
                    leftCollarSet = collar.localRotation;
                    leftCollarTurned = true;
                    shoulder = upperArm.position;
                }

                // Where the game has the elbow now, with the hand on its way, and the share of the move in between.
                if (!ElbowCircle.Make(shoulder, bonePosition, upper, lower, down, left, out ElbowCircle now)) return;
                Vector3 toGoal = goal.position;
                toGoal -= shoulder;
                float game = now.TurnOf(toGoal, leftElbowTurn);
                float turn = game + Mathf.DeltaAngle(game, leftElbowTurn) * share;

                leftGoal = goal;
                leftGoalLocal = goal.localPosition;
                leftGoalSolver = s;
                leftGoalModifier = s.bendModifier;
                if (s.bendModifier != IKSolverLimb.BendModifier.Goal) s.bendModifier = IKSolverLimb.BendModifier.Goal;
                goal.position = now.Elbow(turn) + now.Towards(turn) * 0.5f; // well outside the arm, so the solver's plane is exact
            }
            catch (Exception error)
            {
                RestoreLeftGoal();
                leftElbowErrors.Fault(error); // left to the game
            }
        }

        /// <summary>Turning this collarbone would move the gun: leave it.</summary>
        private static bool HangsOnGun(Player p, Transform collar)
        {
            if (collar == null) return true;
            Transform weaponRoot = p.PlayerBones?.WeaponRoot?.Original, hands = p.HandsController?.HandsHierarchy?.Self;
            bool hangs = (weaponRoot != null && weaponRoot.IsChildOf(collar)) || (hands != null && hands.IsChildOf(collar));
            if (hangs) Log($"[left elbow] the gun hangs on {collar.name}: the shoulder stays");
            return hangs;
        }

        /// <summary>
        /// The left arm for a hand on a part: how far the shoulder is drawn back (kept: never less than earlier in the move;
        /// had: where it is now, -1 = start of the move, goes there at the given step) and the elbow's turn for that.
        /// </summary>
        private static bool LeftPlan(LeftArmFrame arm, Vector3 hand, Quaternion handRot, float whole, float sideways, float most, float step,
            ref float kept, ref float had, out float turn)
        {
            ShoulderBack back = arm.Back;
            float upper = arm.Upper, lower = arm.Lower;
            Vector3 down = arm.Down, left = arm.Left, rest = arm.Rest;
            WristAxes wrist = WristAxes.Of(handRot);
            float SideAt(float d) => ElbowCircle.Make(back.At(d), hand, upper, lower, down, left, out ElbowCircle c) ? c.Sideways(c.TurnOf(rest, 40f), wrist) : 180f;

            float now = SideAt(0f);
            if (now > sideways && now < 180f && most > 0.005f)
            {
                float far = back.Within(most, hand, Mathf.Max((upper + lower) * LeftBackReach, Vector3.Distance(back.At(0f), hand)));
                float then = SideAt(far);
                if (now - then >= far * 1000f * LeftBackWorth && far > 0.005f)
                {
                    float d = far;
                    if (then <= sideways)
                    {
                        float lo = 0f;
                        for (int i = 0; i < 10; i++)
                        {
                            float mid = (lo + d) * 0.5f;
                            if (SideAt(mid) > sideways) lo = mid; else d = mid;
                        }
                    }
                    kept = Mathf.Max(kept, d);
                }
            }
            kept = Mathf.Min(kept, most); // the slider turned down meanwhile
            had = had < 0f ? kept : Mathf.MoveTowards(had, kept, step);

            return LeftTurn(arm, had, hand, wrist, whole, sideways, out turn);
        }

        /// <summary>The elbow's turn for a hand on a part with the shoulder drawn back this far.</summary>
        private static bool LeftTurn(LeftArmFrame arm, float drawn, Vector3 hand, WristAxes wrist, float whole, float sideways, out float turn)
        {
            turn = 0f;
            if (!ElbowCircle.Make(arm.Back.At(drawn), hand, arm.Upper, arm.Lower, arm.Down, arm.Left, out ElbowCircle there)) return false;
            float from = there.TurnOf(arm.Rest, 40f), over = there.Sideways(from, wrist) - sideways;
            turn = there.Straighten(from, wrist.Forward, whole);
            // Out helps the whole bend but not the sideways one: the more there is of that, the less far out (0.9.158: it went
            // from all to nothing at the limit, the elbow jumped 10 - 20 deg in the middle of the Leapers UTG's twist).
            if (over > 0f) turn = turn > from ? Mathf.Lerp(turn, from, over / LeftInFull) : there.TuckIn(from, wrist, sideways);
            return true;
        }

        /// <summary>
        /// A lever or button: the arm's place at both ends of the throw, and in between by how far it is thrown, so the elbow
        /// goes over evenly with the hand and never out and back (0.9.158). kept: the shoulder, never less than earlier in the move.
        /// </summary>
        private static bool LeftPlanOver(LeftArmFrame arm, Vector3 posA, Quaternion rotA, Vector3 posB, Quaternion rotB, float share, ref float kept, out float turn)
        {
            turn = 0f;
            float whole = Settings.LeftWristBend, sideways = Settings.LeftWristSide, most = Settings.LeftShoulderBack;
            float keptA = 0f, keptB = 0f, hadA = -1f, hadB = -1f;
            if (!LeftPlan(arm, posA, rotA, whole, sideways, most, 0f, ref keptA, ref hadA, out float turnA)) return false;
            bool two = share > 0f || share < 0f || (posB - posA).sqrMagnitude > 1e-8f;
            if (two && !LeftPlan(arm, posB, rotB, whole, sideways, most, 0f, ref keptB, ref hadB, out _)) return false;
            kept = Mathf.Min(most, Mathf.Max(kept, two ? Mathf.Lerp(keptA, keptB, share) : keptA));
            if (!LeftTurn(arm, kept, posA, WristAxes.Of(rotA), whole, sideways, out turnA)) return false;
            turn = turnA;
            if (!two) return true;
            if (!LeftTurn(arm, kept, posB, WristAxes.Of(rotB), whole, sideways, out float turnB)) return false;
            turn = turnA + Mathf.DeltaAngle(turnA, turnB) * Mathf.Clamp01(share);
            return true;
        }

        /// <summary>
        /// A dial on top of the sight: the shoulder as far back as either end of the twist asks for, the elbow in one place all
        /// the while: where it hangs with the hand half way round, but out to the left at least LeftElbowTwistOut.
        /// (0.9.159 drew the elbow in against the gun at the start and swung it 30 cm out during the twist.)
        /// </summary>
        private static bool LeftPlanWrist(LeftArmFrame arm, Vector3 posA, Quaternion rotA, Vector3 posB, Quaternion rotB, ref float kept, out float turn)
        {
            turn = 0f;
            float whole = Settings.LeftWristBend, sideways = Settings.LeftWristSide, most = Settings.LeftShoulderBack;
            float keptA = 0f, keptB = 0f, hadA = -1f, hadB = -1f;
            if (!LeftPlan(arm, posA, rotA, whole, sideways, most, 0f, ref keptA, ref hadA, out _) ||
                !LeftPlan(arm, posB, rotB, whole, sideways, most, 0f, ref keptB, ref hadB, out _)) return false;
            float reach = (arm.Upper + arm.Lower) * 0.95f;
            kept = Mathf.Min(most, Mathf.Max(kept, Mathf.Max(keptA, keptB)));
            kept = Mathf.Min(arm.Back.Within(kept, posA, reach), arm.Back.Within(kept, posB, reach));
            Vector3 shoulder = arm.Back.At(kept);
            HandThrown(throwFull * 0.5f, out Vector3 half, out _);
            HandThrown(throwNow, out Vector3 here, out _);
            if (!ElbowCircle.Make(shoulder, half, arm.Upper, arm.Lower, arm.Down, arm.Left, out ElbowCircle middle) ||
                !ElbowCircle.Make(shoulder, here, arm.Upper, arm.Lower, arm.Down, arm.Left, out ElbowCircle now)) return false;
            float stays = Mathf.Max(LeftElbowTwistOut, middle.TurnOf(arm.Rest, LeftElbowTwistOut));
            turn = now.TurnOf(middle.Elbow(stays) - shoulder, stays);
            return true;
        }

        /// <summary>The hand on the lever / button, turned this many degrees from the posed spot.</summary>
        private static void HandThrown(float degrees, out Vector3 pos, out Quaternion rot)
        {
            Transform anchor = plan.Anchor;
            Vector3 root = anchor.TransformPoint(plan.RootPos);
            Quaternion over = Quaternion.AngleAxis(degrees, throwAxis);
            rig.IkBonePose(throwPivot + over * (root - throwPivot), over * (anchor.rotation * plan.RootRot), out pos, out rot);
        }

        /// <summary>The hand on the lever / button as posed (A) and at the far end of the throw (B), and how far over it is (0 - 1).</summary>
        private static void HandAtEnds(out Vector3 posA, out Quaternion rotA, out Vector3 posB, out Quaternion rotB, out float share)
        {
            Transform anchor = plan.Anchor;
            Vector3 root = anchor.TransformPoint(plan.RootPos);
            Quaternion turned = anchor.rotation * plan.RootRot;
            rig.IkBonePose(root, turned, out posA, out rotA);
            posB = posA;
            rotB = rotA;
            share = 0f;
            if (Mathf.Abs(throwFull) < 0.5f) return;
            Quaternion over = Quaternion.AngleAxis(throwFull, throwAxis);
            rig.IkBonePose(throwPivot + over * (root - throwPivot), over * turned, out posB, out rotB);
            share = Mathf.Clamp01(throwNow / throwFull);
        }

        /// <summary>Player.IkApply is done: this player's arms are solved.</summary>
        internal static void AfterArms(Player p)
        {
            if (leftGoal != null && (p == player || player == null)) RestoreLeftGoal();
        }

        /// <summary>After the arms are solved: the elbow's goal back where the game had it (it may start from there next frame).</summary>
        internal static void RestoreLeftGoal()
        {
            if (leftGoal != null)
            {
                leftGoal.localPosition = leftGoalLocal;
                if (leftGoalSolver != null) leftGoalSolver.bendModifier = leftGoalModifier;
            }
            leftGoal = null;
            leftGoalSolver = null;
        }

        /// <summary>Every frame before anything else: our collarbone turn off again, if the animation has not set the bone since.</summary>
        internal static void UndoLeftShoulder(Player p)
        {
            if (!leftCollarTurned || p != leftCollarPlayer) return; // other players are solved after ours in the same frame
            leftCollarTurned = false;
            if (leftCollar != null && (Quaternion)leftCollar.localRotation == leftCollarSet) leftCollar.localRotation = leftCollarOriginal;
            leftCollar = null;
            leftCollarPlayer = null;
        }

        private struct WristAxes
        {
            internal Vector3 Forward, Palm, Thumb;

            internal static WristAxes Of(Quaternion hand) =>
                new WristAxes { Forward = hand * LeftHandForward, Palm = hand * LeftHandPalm, Thumb = hand * LeftHandThumb };
        }

        /// <summary>The left arm this frame: shoulder, bone lengths, and the gun's down / left / forward.</summary>
        private struct LeftArmFrame
        {
            internal ShoulderBack Back;
            internal float Upper, Lower;
            internal Vector3 Down, Left, Forward;
            internal Vector3 Rest => Down * 0.6f + Left * 0.5f - Forward * 0.25f; // Stance Overhaul's elbow
        }

        /// <summary>The shoulder drawn back: it swings about the inner end of the collarbone.</summary>
        private struct ShoulderBack
        {
            private Vector3 pivot, bone, axis;
            private float length, along; // along: the bone's forward share of its length
            private bool can;

            internal static ShoulderBack Make(Vector3 shoulder, Vector3 pivot, Vector3 forward)
            {
                ShoulderBack b = new ShoulderBack { pivot = pivot, bone = shoulder - pivot };
                b.length = b.bone.magnitude;
                b.axis = Vector3.Cross(b.bone, forward);
                if (b.length < 0.02f || b.axis.sqrMagnitude < 1e-8f) return b;
                b.axis = b.axis.normalized;
                b.along = Mathf.Clamp(Vector3.Dot(b.bone, forward) / b.length, -1f, 1f);
                b.can = true;
                return b;
            }

            internal Quaternion Turn(float d)
            {
                if (!can || d <= 0f) return Quaternion.identity;
                float to = Mathf.Max(along - d / length, Mathf.Min(along, -0.95f));
                return Quaternion.AngleAxis((Mathf.Asin(to) - Mathf.Asin(along)) * Mathf.Rad2Deg, axis);
            }

            internal Vector3 At(float d) => pivot + Turn(d) * bone;

            /// <summary>So much of it that the hand is still within reach.</summary>
            internal float Within(float d, Vector3 hand, float reach)
            {
                if (!can) return 0f;
                if (Vector3.Distance(At(d), hand) <= reach) return d;
                float lo = 0f;
                for (int i = 0; i < 10; i++)
                {
                    float mid = (lo + d) * 0.5f;
                    if (Vector3.Distance(At(mid), hand) <= reach) lo = mid; else d = mid;
                }
                return lo;
            }
        }

        /// <summary>Shoulder and wrist fixed: the circle the elbow can be on. Turn 0 = hanging down, 90 = out to the left, level with the arm.</summary>
        private struct ElbowCircle
        {
            private Vector3 axis, centre, down, left;
            private float radius, lower, rest; // rest: from the centre to the wrist

            internal static bool Make(Vector3 shoulder, Vector3 wrist, float upper, float lower, Vector3 down, Vector3 left, out ElbowCircle c)
            {
                c = default;
                Vector3 to = wrist - shoulder;
                float d = to.magnitude;
                if (d < 0.02f || d >= upper + lower - 0.002f || d <= Mathf.Abs(upper - lower) + 0.002f) return false; // straight arm: no elbow to move
                Vector3 axis = to / d;
                Vector3 hang = Vector3.ProjectOnPlane(down, axis);
                float share = hang.magnitude;
                if (share < 0.15f) return false; // the arm points straight up or down: no "hanging"
                hang /= share;
                Vector3 out90 = Vector3.Cross(hang, axis);
                if (Vector3.Dot(out90, left) < 0f) out90 = -out90;
                float x = (upper * upper - lower * lower + d * d) / (2f * d);
                c.axis = axis;
                c.centre = shoulder + axis * x;
                c.down = hang;
                c.left = out90;
                c.radius = Mathf.Sqrt(Mathf.Max(0f, upper * upper - x * x));
                c.lower = lower;
                c.rest = d - x;
                return c.radius > 0.01f;
            }

            /// <summary>The turn that points this way (from the shoulder); almost along the arm = no telling, the other value.</summary>
            internal float TurnOf(Vector3 direction, float otherwise)
            {
                float a = Vector3.Dot(direction, down), b = Vector3.Dot(direction, left);
                return a * a + b * b < 0.04f * Vector3.Dot(direction, direction) ? otherwise : Mathf.Atan2(b, a) * Mathf.Rad2Deg;
            }

            internal Vector3 Towards(float turn) => down * Mathf.Cos(turn * Mathf.Deg2Rad) + left * Mathf.Sin(turn * Mathf.Deg2Rad);
            internal Vector3 Elbow(float turn) => centre + Towards(turn) * radius;

            /// <summary>How far the wrist is bent, any way: the forearm against the hand (degrees).</summary>
            internal float Bend(float turn, Vector3 hand) =>
                Mathf.Acos(Mathf.Clamp((rest * Vector3.Dot(hand, axis) - radius * Vector3.Dot(hand, Towards(turn))) / lower, -1f, 1f)) * Mathf.Rad2Deg;

            /// <summary>The part of that bend that goes towards the thumb or the little finger (degrees, never negative).</summary>
            internal float Sideways(float turn, WristAxes wrist)
            {
                Vector3 fore = (axis * rest - Towards(turn) * radius) / lower;
                float palm = Vector3.Dot(fore, wrist.Palm), thumb = Vector3.Dot(fore, wrist.Thumb), across = Mathf.Sqrt(palm * palm + thumb * thumb);
                if (across < 1e-5f) return 0f;
                return Mathf.Acos(Mathf.Clamp(Vector3.Dot(fore, wrist.Forward), -1f, 1f)) * Mathf.Rad2Deg * Mathf.Abs(thumb) / across;
            }

            /// <summary>
            /// From this turn out to the left until the wrist is bent no more than the limit, or as little as it can be, or
            /// the elbow is level. cos(bend) = (rest * along - radius * across * cos(turn - towards)) / lower.
            /// </summary>
            internal float Straighten(float from, Vector3 hand, float limit)
            {
                if (from >= LeftElbowLevel || Bend(from, hand) <= limit) return from;
                float a = Vector3.Dot(hand, down), b = Vector3.Dot(hand, left), across = Mathf.Sqrt(a * a + b * b);
                if (across * radius < 1e-4f) return from; // the same bend wherever the elbow is
                float way = Mathf.DeltaAngle(from, Mathf.Atan2(b, a) * Mathf.Rad2Deg + 180f); // to where it is bent least
                if (way <= 0f) return from; // that is inwards: TuckIn's
                float k = (rest * Vector3.Dot(hand, axis) - lower * Mathf.Cos(limit * Mathf.Deg2Rad)) / (radius * across);
                if (k > -1f) way -= Mathf.Acos(Mathf.Clamp(-k, -1f, 1f)) * Mathf.Rad2Deg;
                return Mathf.Clamp(from + Mathf.Max(0f, way), from, LeftElbowLevel);
            }

            /// <summary>From this turn in towards the body, to where the whole bend is least; only a share of that way for a small sideways excess.</summary>
            internal float TuckIn(float from, WristAxes wrist, float limit)
            {
                float a = Vector3.Dot(wrist.Forward, down), b = Vector3.Dot(wrist.Forward, left);
                if ((a * a + b * b) * radius * radius < 1e-8f) return from; // the same bend wherever the elbow is
                float way = Mathf.DeltaAngle(from, Mathf.Atan2(b, a) * Mathf.Rad2Deg + 180f), to = Mathf.Max(LeftElbowIn, from + way);
                if (way >= 0f || to >= from) return from; // outwards: Straighten's
                return Mathf.Lerp(from, to, (Sideways(from, wrist) - limit) / LeftInFull);
            }
        }
    }
}
