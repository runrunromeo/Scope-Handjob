using System;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// SPT 5.0 only: where the hand gets its place each frame. The game queues every player whose arms it wants solved
    /// (Player.VisualPass -> EnqueueLocalSceneIkPlayer) and solves them together at the end of the frame's last
    /// Player.LateUpdate (EndLocalSceneIkLateUpdate -> ExecuteLocalSceneIkBatch): it reads the hand markers, our target
    /// (LeftHandInteractionTarget, ThirdIkWeight), the arm weights and the elbow goals there, then moves the bones and the
    /// fingers, then squashes the picture for the FOV setting. By then the gun and the camera are where they will be drawn.
    /// The three 4.1.6 steps keep their order: the hand, the elbow (smoothing, then down for the eye), then the solved arm.
    /// </summary>
    internal static partial class HandDriver
    {
        private static bool elbowErrorLogged;

        /// <summary>Right before the arms are solved.</summary>
        internal static void BeforeArms()
        {
            UndoLeftShoulder();
            Player p = phase != Phase.Idle ? player : elbowSmoothing ? elbowPlayer : null;
            if (p == null) return; // idle
            if (p._localSceneIkQueuedFrame != Player._localSceneIkFrame) // no arms for us this frame
            {
                return;
            }
            BeforeIk(p, 0f); // our own player: no distance to the camera
            try
            {
                AfterAdjustElbows(p);
                ElbowDownForEye(p); // mounted, shoulder near the eye: the elbow goes down
            }
            catch (Exception error)
            {
                if (!elbowErrorLogged) Plugin.Log.LogError(Plugin.LogTag + " elbow smoothing failed, elbow left to the game: " + error.Message);
                elbowErrorLogged = true;
            }
            LeftElbow(p); // elbow and shoulder give way for the wrist (src/LeftElbow.cs), catches its own errors
        }

        /// <summary>Right after: the hand bones are where they will be drawn.</summary>
        internal static void AfterArms()
        {
            Player main = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.MainPlayer : null;
            RestoreLeftGoal();
            UpdateReticleCover(main); // catches its own errors (switches itself off)
        }
    }
}
