using System;
using EFT;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// 1.5.0 (dev 0.9.124, user 2026-12-21: "hand back first, then fire"): the RIGHT hand pulls the trigger, so with it
    /// off the grip a trigger pull waits: the hand goes back at once (quickly), and the shot goes the moment it is there.
    /// Trigger still held then: normal fire, until it is let go. A tap that was let go meanwhile: one short pull.
    /// The scope change the hand was out for: already made = kept, not yet made = dropped.
    /// Hand still on the grip (the gun just being pulled in, or still going to idle): the shot goes at once.
    /// Either way a trigger pull cancels every scope command given before it that is not done yet (user, 0.9.125): after
    /// shooting the hand does not go to the scope again by itself, only for a new command. One given WHILE shooting waits
    /// (2 s at most): the gun firing or its bolt being worked needs the right hand.
    /// Every trigger pull (key, Stance Overhaul's queued shot) comes through Player.FirearmController.SetTriggerPressed.
    /// </summary>
    internal static partial class HandDriver
    {
        private const float TapPull = 0.06f;      // s, how long a kept tap holds the trigger
        private const float FireGiveUp = 1.5f;    // s, the hand did not make it back: the pull is forgotten
        private const float StanceAfterFire = 1f; // s after the last shot before the old stance comes back

        private static bool fireWaiting, fireReleased, fireOwnCall;
        private static readonly ErrorGate fireErrors = new ErrorGate("keeping the shot for the right hand");
        private static float fireAskedAt, fireReleaseAt = -1f, lastShootingAt = -10f;
        private static Player.FirearmController fireGun;

        /// <summary>The right hand has left the grip.</summary>
        private static bool RightOffGrip => (side == HandSide.Right && phase != Phase.Idle && phase != Phase.Planning && !editing && weight > 0.001f) || (SwapAway && !editing);

        /// <summary>The trigger is down, or the gun is firing / its bolt being worked.</summary>
        private static bool Shooting(Player.FirearmController gun) =>
            gun != null && (gun.IsTriggerPressed || gun.CurrentOperation is Player.FirearmController.FireOperationBase);

        private static bool fireCancelsMove; // trigger pulled with the hand still on the grip: this move ends before it left

        /// <summary>The trigger was pulled: scope commands not done yet are forgotten (the move itself ends in ShouldStop).</summary>
        private static void CancelScopeCommands(Player.FirearmController gun)
        {
            string what = "";
            if (ReferenceEquals(gun, controller) && (side == HandSide.Right || swapMove) && phase == Phase.Reach && !RightOffGrip && !editing)
            {
                fireCancelsMove = true;
                what += ", the move that was about to start";
            }
            for (int i = waiting.Count - 1; i >= 0; i--)
            {
                HandQueue.Leave(waiting[i].Ticket);
                waiting.RemoveAt(i);
                what += ", one that waited for the hand";
            }
            if (!Mathf.Approximately(replayZoom, 0f))
            {
                replayZoom = 0f;
                replayHandler = null;
                what += ", a scroll";
            }
            if (CancelAimReplay()) what += ", one waiting for the gun to come down from aiming";
            if (StanceSupport.CancelRightReplay()) what += ", one waiting for the gun to be idle";
            if (what.Length > 0) Log("[right hand] trigger pulled: scope commands cancelled (" + what.Substring(2) + ")");
        }

        /// <summary>A shot waits, or shooting ended less than a second ago: the old stance stays away.</summary>
        internal static bool RightStillShooting => fireWaiting || Time.time - lastShootingAt < StanceAfterFire;

        /// <summary>FirearmController.SetTriggerPressed prefix: false = kept for later.</summary>
        internal static bool InterceptTrigger(Player.FirearmController gun, bool pressed)
        {
            if (fireOwnCall || fireErrors.Off || gun == null) return true;
            try
            {
                if (!pressed)
                {
                    if (!fireWaiting || !ReferenceEquals(gun, fireGun)) return true;
                    fireReleased = true; // let go before the hand was back: still one shot when it is
                    return false;
                }
                if (fireReleaseAt >= 0f && ReferenceEquals(gun, fireGun))
                {
                    fireReleaseAt = -1f; // a new pull right after a kept tap: that one ends now
                    Pull(gun, false);
                }
                if (Settings.HandToUse != HandSide.Right || Settings.Posing || !TryGetMainController(out _, out Player.FirearmController mine) ||
                    !ReferenceEquals(gun, mine)) return true;
                if (!LeftAlone) CancelScopeCommands(gun);
                if (!ReferenceEquals(gun, controller) || !RightOffGrip) return true;
                if (!fireWaiting)
                {
                    fireAskedAt = Time.time;
                    Log($"[right hand] trigger pulled with the hand off the grip ({phase}, {(SwapAway ? swapShare : weight) * 100f:0}% out): it goes back first" +
                        (pendingStates != null ? ", the scope change not made yet is dropped" : ""));
                }
                fireWaiting = true;
                fireReleased = false;
                fireGun = gun;
                return false;
            }
            catch (Exception error)
            {
                fireWaiting = false;
                fireErrors.Fault(error); // the shot goes
                return true;
            }
        }

        private static void Pull(Player.FirearmController gun, bool pressed)
        {
            fireOwnCall = true;
            try { gun.SetTriggerPressed(pressed); }
            finally { fireOwnCall = false; }
        }

        /// <summary>Plugin.Update: the kept shot once the hand is on the grip, and the end of a kept tap.</summary>
        internal static void TickRightFire()
        {
            if (Settings.HandToUse == HandSide.Right && TryGetMainController(out _, out Player.FirearmController now) && Shooting(now))
            {
                lastShootingAt = Time.time;
                StanceSupport.RightFired(now.IsAiming);
            }
            if (!fireWaiting && fireReleaseAt < 0f) return;
            try
            {
                bool there = TryGetMainController(out Player p, out Player.FirearmController gun) && ReferenceEquals(gun, fireGun) && Alive(p);
                if (fireReleaseAt >= 0f && (!there || Time.time >= fireReleaseAt))
                {
                    fireReleaseAt = -1f;
                    if (there) Pull(gun, false);
                }
                if (!fireWaiting || (there && RightOffGrip && Time.time - fireAskedAt < FireGiveUp)) return;
                fireWaiting = false;
                float took = Time.time - fireAskedAt;
                string drop = !there ? "the gun changed" : p.IsSprintEnabled ? "sprinting" : RightOffGrip ? "the hand did not get back" :
                    p.IsInventoryOpened && fireReleased ? "inventory open" : null;
                if (drop != null)
                {
                    Log($"[right hand] the kept shot is dropped after {took:0.00} s: {drop}");
                    return;
                }
                Log($"[right hand] back on the grip after {took:0.00} s: the shot goes ({(fireReleased ? "a tap" : "trigger still held")})");
                Pull(gun, true);
                if (fireReleased) fireReleaseAt = Time.time + TapPull;
            }
            catch (Exception error)
            {
                fireWaiting = false;
                fireReleaseAt = -1f;
                fireErrors.Fault(error);
            }
        }
    }
}
