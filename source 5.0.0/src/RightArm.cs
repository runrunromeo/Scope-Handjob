using System;
using EFT;
using RootMotion.FinalIK;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// 1.5.0 (dev 0.9.122, user 2026-12-21, while posing right-hand poses): two sliders for the RIGHT arm while the
    /// right hand works the scope and the gun is NOT mounted. Shoulder forward / back: the collarbone turns, as the mounted
    /// left arm's shoulder lean does. Elbow left / right: the arm's bend goal is turned about the shoulder - wrist line, so
    /// the hand stays exactly where it is. Both blend in and out with the hand's move.
    ///
    /// Game facts (IL): each frame VisualPass runs PlayerBones.SetShoulders (collarbones back to the animation), then
    /// IkProcess (our prefix: shoulder), AdjustElbows (our postfix: elbow goal), IkApply (solves the arm; our postfix puts
    /// the goal back). AdjustElbows lerps the right goal from where it was left, so a goal left moved could feed back into
    /// the next frame: hence the putting back. Stance Overhaul's elbow patch only touches the left arm.
    /// Forward / right are measured in the frame the game itself uses for its elbow push (0.65 x aim pitch, aim yaw), not
    /// the camera (free look) and not the gun (high / low ready point it up or down).
    /// </summary>
    internal static partial class HandDriver
    {
        private const float RightLeanMaxAngle = 55f; // deg, the collarbone's turn (as the left arm's farthest)
        private const float RightReachMax = 0.97f;   // share of the arm: shoulder back stops here, so the hand stays on the part

        private static Transform rightCollar;
        private static Quaternion rightCollarOriginal, rightCollarSet;
        private static bool rightCollarTurned, rightCollarRefused;
        private static readonly ErrorGate rightElbowErrors = new ErrorGate("the right elbow");

        private static Transform rightGoal;       // moved this frame, put back after IkApply
        private static Vector3 rightGoalLocal;
        private static IKSolverLimb rightGoalSolver;
        private static IKSolverLimb.BendModifier rightGoalModifier;

        // 0.9.151 (user 2026-12-23): sights worked at their lower left have an elbow slider of their own, the others keep theirs.
        private static float elbowBehind; // 0 = the usual slider, 1 = the one for a hand behind the sight (posing: eases over as the hand is turned)
        private static float RightElbowSlider => Mathf.Lerp(Settings.RightElbowSideways, Settings.RightElbowBehind, Ease(elbowBehind));

        private static bool RightArmFree(Player p) => p != null && p == player && phase != Phase.Idle && side == HandSide.Right &&
            p.MovementContext != null && !p.MovementContext.IsInMountedState;

        private static Quaternion ArmFrame(Player p) => Quaternion.Euler(0.65f * p.MovementContext.Pitch, p.MovementContext.Yaw, 0f);

        private static IKSolverLimb RightSolver(Player p)
        {
            var limbs = p._limbs;
            IKSolverLimb s = limbs != null && limbs.Length > 1 && limbs[1] != null ? limbs[1].solver : null;
            return s?.bone1?.transform != null && s.bone2?.transform != null && s.bone3?.transform != null ? s : null;
        }

        /// <summary>Step (IkProcess prefix), right hand: the shoulder goes forward / back by the slider, blended with the move.</summary>
        private static void RightShoulder(Player p, float blend)
        {
            UndoRightShoulder(); // the game normally set the bone again this frame; if not, take our last turn off first
            if (!RightArmFree(p)) return;
            MoveRightShoulder(p, RightSolver(p), Settings.RightShoulderForward / 1000f * blend, bonePosition);
        }

        /// <summary>want = m forward (- = back), hand = where the hand bone goes this frame.</summary>
        private static void MoveRightShoulder(Player p, IKSolverLimb s, float want, Vector3 hand)
        {
            if (Mathf.Abs(want) < 0.0002f) return;
            Transform upper = s?.bone1.transform, collar = upper != null ? upper.parent : null;
            if (collar == null || rightCollarRefused) return;
            Transform weaponRoot = p.PlayerBones?.WeaponRoot?.Original, hands = p.HandsController?.HandsHierarchy?.Self;
            if ((weaponRoot != null && weaponRoot.IsChildOf(collar)) || (hands != null && hands.IsChildOf(collar)))
            {
                rightCollarRefused = true;
                Log($"[right arm] the gun hangs on {collar.name}: turning it would move the gun, shoulder slider not used");
                return;
            }

            Vector3 shoulder = upper.position, pivot = collar.position, bone = shoulder - pivot;
            float length = bone.magnitude;
            Vector3 forward = ArmFrame(p) * Vector3.forward;
            Vector3 axis = Vector3.Cross(bone, forward);
            if (length < 0.02f || axis.sqrMagnitude < 1e-8f) return;
            axis.Normalize();
            float along = Vector3.Dot(bone, forward) / length;
            float to = Mathf.Clamp(along + want / length, -0.95f, 0.95f);
            float angle = (Mathf.Asin(to) - Mathf.Asin(Mathf.Clamp(along, -1f, 1f))) * Mathf.Rad2Deg;
            angle = Mathf.Clamp(angle, -RightLeanMaxAngle, RightLeanMaxAngle);

            // Shoulder away from the hand: only as far as the arm still reaches the part.
            float arm = Vector3.Distance(shoulder, s.bone2.transform.position) + Vector3.Distance(s.bone2.transform.position, s.bone3.transform.position);
            float limit = Mathf.Max(arm * RightReachMax, Vector3.Distance(shoulder, hand));
            if (Vector3.Distance(pivot + Quaternion.AngleAxis(angle, axis) * bone, hand) > limit)
            {
                float lo = 0f, hi = 1f;
                for (int i = 0; i < 10; i++)
                {
                    float mid = (lo + hi) * 0.5f;
                    if (Vector3.Distance(pivot + Quaternion.AngleAxis(angle * mid, axis) * bone, hand) <= limit) lo = mid; else hi = mid;
                }
                angle *= lo;
            }

            rightCollar = collar;
            rightCollarOriginal = collar.localRotation;
            collar.rotation = Quaternion.AngleAxis(angle, axis) * collar.rotation;
            rightCollarSet = collar.localRotation;
            rightCollarTurned = true;
        }

        private static void UndoRightShoulder()
        {
            if (rightCollarTurned && rightCollar != null && (Quaternion)rightCollar.localRotation == rightCollarSet) rightCollar.localRotation = rightCollarOriginal;
            rightCollarTurned = false;
        }

        /// <summary>
        /// Player.AdjustElbows postfix, right hand: the elbow goes left / right by the slider. With the shoulder and the wrist
        /// fixed the elbow can only move on a circle about the line between them; the spot on it whose sideways place is the
        /// natural one + the slider is taken, on the same (lower) half. Level with that line is as far out as it goes.
        /// </summary>
        internal static void RightElbow(Player p)
        {
            RestoreRightGoal();
            if (rightElbowErrors.Off || !RightArmFree(p)) return;
            try
            {
                float want = RightElbowSlider / 1000f * Ease(weight);
                IKSolverLimb s = RightSolver(p);
                Transform goal = s?.bendGoal;
                if (goal == null) return;
                Vector3 goalAt = goal.position;
                if (!ElbowStaysUp(p, ref goalAt) && Mathf.Abs(want) < 0.0002f) return; // gun tilted for the hand (src/RightBrace.cs): the elbow does not tilt along
                Vector3 shoulder = s.bone1.transform.position, toWrist = s.IKPosition - shoulder;
                float d = toWrist.magnitude;
                float l1 = Vector3.Distance(shoulder, s.bone2.transform.position), l2 = Vector3.Distance(s.bone2.transform.position, s.bone3.transform.position);
                if (d < 0.02f || d >= l1 + l2 - 0.002f) return; // straight arm: no elbow to move
                Vector3 axis = toWrist / d;
                float x = (l1 * l1 - l2 * l2 + d * d) / (2f * d);
                float radius = Mathf.Sqrt(Mathf.Max(0f, l1 * l1 - x * x));
                Vector3 toGoal = goalAt - shoulder;
                float goalAlong = Vector3.Dot(toGoal, axis);
                Vector3 goalOff = toGoal - axis * goalAlong;
                float goalOut = goalOff.magnitude;
                if (radius < 0.01f || goalOut < 1e-4f) return;
                Vector3 natural = goalOff / goalOut;

                Quaternion frame = ArmFrame(p);
                Vector3 right = frame * Vector3.right;
                Vector3 across = Vector3.ProjectOnPlane(right, axis);
                float share = across.magnitude; // how much of a step on the circle's plane counts as sideways
                if (share < 0.15f) return;      // arm pointing straight sideways: the elbow cannot go left / right
                across /= share;
                Vector3 other = Vector3.Cross(axis, across);
                float half = Vector3.Dot(natural, other);
                if (Mathf.Abs(half) < 0.02f) half = Vector3.Dot(frame * Vector3.down, other); // level now: take the lower half
                if (half < 0f) other = -other;
                float asked = Vector3.Dot(natural, across) + want / (radius * share);
                float cos = Mathf.Clamp(asked, -1f, 1f);
                Vector3 turned = across * cos + other * Mathf.Sqrt(Mathf.Max(0f, 1f - cos * cos));

                rightGoal = goal;
                rightGoalLocal = goal.localPosition;
                rightGoalSolver = s;
                rightGoalModifier = s.bendModifier;
                if (s.bendModifier != IKSolverLimb.BendModifier.Goal) s.bendModifier = IKSolverLimb.BendModifier.Goal;
                goal.position = shoulder + axis * goalAlong + turned * goalOut;
            }
            catch (Exception error)
            {
                RestoreRightGoal();
                rightElbowErrors.Fault(error); // the elbow is left to the game
            }
        }

        /// <summary>After IkApply: the elbow's goal back where the game had it.</summary>
        internal static void RestoreRightGoal()
        {
            if (rightGoal != null)
            {
                rightGoal.localPosition = rightGoalLocal;
                if (rightGoalSolver != null) rightGoalSolver.bendModifier = rightGoalModifier;
            }
            rightGoal = null;
            rightGoalSolver = null;
        }
    }
}
