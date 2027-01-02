using System;
using EFT;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// The aimed red dot's reticle and the hand moves that are not ours (user 2026-12-27: "上彈嗰陣 reticle 穿手指"): a reload, a magazine or
    /// chamber check, clearing a malfunction, working a bolt, a door, another mod's left hand. The arms cover it point by point, as in
    /// our own moves (src/ReticleDepth.cs), whichever hand or finger it is.
    /// The game itself ends the aim for most of them. It keeps it: a magazine reload at the top level of the gun's mastering
    /// (Idling.DisableAimingOnReload: CurrentMasteringLevel 2), a bolt.
    /// Asked only by the draw of an aimed red dot: not aiming one costs nothing. While the gun is simply held (or fired) the
    /// reticle is left to the game, so a thumb resting before a low sight takes nothing away.
    /// </summary>
    internal static partial class HandDriver
    {
        private static int gameHandFrame = -1; // the last picture with such a move in it; -1 = none going on
        private static readonly ErrorGate gameHandErrors = new ErrorGate("the game's hand moves covering reticles"); // its own: a fault here leaves our own moves' cover alone

        /// <summary>You, while the game (or another mod) has a hand off the gun; else null. Our own hand is at home.</summary>
        internal static Player GameHandOut()
        {
            if (gameHandErrors.Off) return null;
            try { return GameHandOutCore(); }
            catch (Exception e) { gameHandErrors.Fault(e); return null; }
        }

        private static Player GameHandOutCore()
        {
            if (phase != Phase.Idle || !Settings.Active || !TryGetMainController(out Player p, out Player.FirearmController fc)) return null;
            var doing = fc.CurrentOperation;
            if (!fc.IsInReloadOperation() && FreeOperation(doing) && !(doing is Player.FirearmController.BoltActionFireOperation) && !ForeignLeftHand(p, out _) &&
                (!fc.IsInInteractionStrictCheck() || PatrolPoseOnly(p))) return null;
            gameHandFrame = Time.frameCount;
            return p;
        }

        /// <summary>Every frame: such a move is over (two pictures without it), nothing of it is kept.</summary>
        private static void GameHandHome()
        {
            if (gameHandErrors.Off) { gameHandFrame = -1; return; }
            try { GameHandHomeCore(); }
            catch (Exception e) { gameHandErrors.Fault(e); }
        }

        private static void GameHandHomeCore()
        {
            if (gameHandFrame < 0 || Time.frameCount - gameHandFrame <= 1) return;
            gameHandFrame = -1;
            if (phase == Phase.Idle) ReticleDepth.Rest();
        }
    }
}
