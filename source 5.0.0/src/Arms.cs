using System;
using Comfort.Common;
using EFT;
using UnityEngine;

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
                LetHandGo();
                armErrors.Fault(error);
            }
        }

        private static void BeforeArmsNow()
        {
            int frame = Player._localSceneIkFrame;
            if (steps.Done(frame)) return; // a bot's call: our arms are solved already this frame
            Player p = phase != Phase.Idle ? player : elbowSmoothing ? elbowPlayer : null;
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
            BeforeIk(p, 0f); // our own player: no distance to the camera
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
        }
    }
}
