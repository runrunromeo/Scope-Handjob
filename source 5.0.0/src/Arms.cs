using System;
using Comfort.Common;
using EFT;
using UnityEngine;
using RootMotion.FinalIK;

namespace ScopeHandjob
{
    /// <summary>
    /// SPT 5.0 only: where the hand gets its place each frame. The game queues every player whose arms it wants solved
    /// (Player.VisualPass -> EnqueueLocalSceneIkPlayer) and solves what is queued in ExecuteLocalSceneIkBatch: it reads the
    /// hand markers, our target (LeftHandInteractionTarget, ThirdIkWeight), the arm weights and the elbow goals there, then
    /// moves the bones and the fingers, then squashes the picture for the FOV setting. By then the gun and the camera are
    /// where they will be drawn. The three 4.1.6 steps keep their order: the hand, the elbow (smoothing, then down for the
    /// eye), then the solved arm.
    /// NOT once a frame: the game calls it at the end of EVERY player's own LateUpdate (it counts players begun and done,
    /// and those are equal after each one), so once for you and once more for every bot. Up to 1.4.6 the hand took a step at
    /// each of those calls that came after yours: 10 bots = 11 times too fast (a player's report, 2026-12-26; alone in the
    /// hideout nothing shows). Now only the call that solves your own arms counts: the first one after they were queued.
    /// </summary>
    internal static partial class HandDriver
    {
        private static readonly ErrorGate elbowErrors = new ErrorGate("elbow smoothing"), armErrors = new ErrorGate("the arm step", true);
        private static FrameGate steps, looks; // one hand step / one look at the solved arm a frame, whatever the number of bots

        /// <summary>Right before the arms are solved.</summary>
        internal static void BeforeArms()
        {
            if (armErrors.Off) return;
            try
            {
                BeforeArmsNow();
            }
            catch (Exception error)
            {
                LetRightArmGo();
                LetHandGo();
                armErrors.Fault(error);
            }
        }

        private static void BeforeArmsNow()
        {
            int frame = Player._localSceneIkFrame;
            LetRightArmGo(); // only if the game's own arm step broke off before AfterArms
            if (steps.Done(frame)) return; // a bot's call: our arms are solved already this frame
            Player p = phase != Phase.Idle ? player : SwapAway ? swapPlayer : elbowSmoothing ? elbowPlayer : steady ? steadyPlayer : null;
            if (p == null)
            {
                UndoLeftShoulder();
                return; // idle
            }
            if (!steps.Take(frame, p._localSceneIkQueuedFrame)) // not queued (yet) this frame: a bot whose turn comes before ours
            {
                return;
            }
            UndoLeftShoulder();
            SteadyHandguard(p); // src/SteadyHand.cs, catches its own errors
            BeforeIk(p, 0f); // our own player: no distance to the camera
            SwapStep(p, 0f); // changed hands: the right one holds the gun (src/HandSwap.cs), catches its own errors
            AimRightArm(p);
            if (!elbowErrors.Off) try
            {
                AfterAdjustElbows(p);
                ElbowDownForEye(p); // mounted, shoulder near the eye: the elbow goes down
            }
            catch (Exception error)
            {
                elbowSmoothing = false;
                elbowErrors.Fault(error); // elbow left to the game
            }
            LeftElbow(p); // elbow and shoulder give way for the wrist (src/LeftElbow.cs), catches its own errors
            RightElbow(p); // src/RightArm.cs, catches its own errors
        }

        /// <summary>Right after: the hand bones are where they will be drawn.</summary>
        internal static void AfterArms()
        {
            if (armErrors.Off) return;
            try
            {
                AfterArmsNow();
            }
            catch (Exception error)
            {
                LetHandGo();
                armErrors.Fault(error);
            }
        }

        private static void AfterArmsNow()
        {
            LetRightArmGo();
            int frame = Player._localSceneIkFrame;
            Player main = null;
            if (!looks.Done(frame)) main = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.MainPlayer : null;
            if (main == null || !looks.Take(frame, main._localSceneIkQueuedFrame)) // a bot's call
            {
                RestoreLeftGoal();
                return;
            }
            RestoreLeftGoal();
            UpdateReticleCover(main); // catches its own errors (switches itself off)
            AfterIkApply(main); // the right elbow's goal back
        }

        private static Player rightHeldOn;            // whose right hand has our marker now
        private static Transform rightMarkerHeld, rightTargetHeld;

        /// <summary>
        /// Right hand (4.1.6: Player.IkProcess postfix, which wrote the solver's goal). The 5.0 batch takes the hand's place straight
        /// from the player's own hand marker and grip target, not from the solver (up to 0.9.182 we set FinalIK's solver.target: the
        /// whole move ran, but the drawn hand stayed on the grip, 200 mm off; found 2026-12-31, the first time the right hand was
        /// looked at on 5.0). So for this one solve both of them are ours, and the game's own are back right after it.
        /// </summary>
        private static void AimRightArm(Player p)
        {
            bool swap = SwapAway && p == swapPlayer;
            if (!swap && (phase == Phase.Idle || phase == Phase.Planning || p != player || side != HandSide.Right || rig?.IkTarget == null)) return;
            Vector3 pos = swap ? swapPos : bonePosition;
            Quaternion rot = swap ? swapRot : boneRotation;
            var limbs = p._limbs;
            var markers = p._markers;
            if (limbs == null || limbs.Length < 2 || limbs[1] == null || markers == null || markers.Length < 2) return;
            IKSolverLimb solver = limbs[1].solver;
            if (Mathf.Abs(solver.IKPositionWeight) <= float.Epsilon) return; // EFT skipped this hand
            solver.SetIKPosition(pos); // the elbow is worked out from it (src/RightArm.cs)
            solver.SetIKRotation(rot);
            Transform ours = (swap ? swapRig : rig).IkTarget.transform;
            ours.SetPositionAndRotation(pos, rot);
            rightHeldOn = p;
            rightMarkerHeld = markers[1];
            markers[1] = ours;
            var targets = p._ikTargets; // near the grip the game draws the hand from the marker to this one (BasePose)
            rightTargetHeld = targets != null && targets.Length > 1 ? targets[1] : null;
            if (rightTargetHeld != null) targets[1] = ours;
        }

        private static void LetRightArmGo()
        {
            if (ReferenceEquals(rightHeldOn, null)) return;
            Player p = rightHeldOn;
            rightHeldOn = null;
            p._markers[1] = rightMarkerHeld;
            if (rightTargetHeld != null) p._ikTargets[1] = rightTargetHeld;
            rightMarkerHeld = rightTargetHeld = null;
        }
    }
}
