using System;
using EFT;
using EFT.Animations;
using HarmonyLib;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// 1.5.0 (dev 0.9.151, user 2026-12-23): a right hand that goes between the sight and the face (src/RightBehind.cs)
    /// cannot do that while aiming. So: aiming ends, the gun comes down to idle, then the usual move (pulled into the shoulder
    /// and hand off, its work, eased off and hand home), and once the hand is on the grip aiming goes on if the aim key is
    /// still held (or aiming was toggled on and not off again).
    ///
    /// Game facts (IL): the aim key gives Player.FirearmController.ToggleAim on the press and, set to hold, SetAim(false) on
    /// the release; ClientFirearmController.SetAim calls the base one. Both are watched while the hand is busy, so what the
    /// key says then is remembered (aimWanted) and no aiming starts in the middle of the move. How much of the aiming pose is
    /// left on the gun is ProceduralWeaponAnimation._aimingWeight (eased towards 0 once aiming is off).
    /// </summary>
    internal static partial class HandDriver
    {
        private enum AimAway { None, Leaving, Away }

        private const float AimGone = 0.08f;       // share of the aiming pose that counts as down
        private const float AimLeaveMost = 0.7f;   // s, the hand goes then whatever is left of it
        private const float AimBackWithout = 0.15f; // s without the hand going out at all: aim again

        private static AimAway aimAway;
        private static bool aimWanted, aimOwnCall, aimHandWent;
        private static readonly ErrorGate aimErrors = new ErrorGate("putting aiming away for the right hand");
        private static float aimLeftAt, aimBusyAt;
        private static Player.FirearmController aimGun;
        private static Action aimReplay;
        private static AccessTools.FieldRef<ProceduralWeaponAnimation, float> aimingWeight;
        private static bool aimingWeightSought;

        /// <summary>The gun is on its way down from aiming: zoom / mode input is ignored meanwhile, as in a stance change.</summary>
        internal static bool LeavingAim => aimAway == AimAway.Leaving;

        /// <summary>Aiming was put away for the right hand and goes on after it: to the player this still is aiming.</summary>
        private static bool AimPutAway(Player.FirearmController fc) => aimAway != AimAway.None && aimWanted && ReferenceEquals(fc, aimGun);

        /// <summary>Not worked while aiming: behind the sight, or the gun is tilted for it (0.9.154, user 2026-12-23: BRAVO5 and BOSS XE as the Specter DR).</summary>
        private static bool GunDownFor(ScopeTarget t) => !IsSwapSight(t) && (GoesBehind(t) || (IsTilted(t) && PoseStore.Find(t, HandSide.Right, out _) != null)); // changed hands: aiming stays

        /// <summary>A right-hand request while aiming through a sight worked from behind it: down first; replay brings the request back.</summary>
        private static bool RightLeavesAim(Player.FirearmController fc, ScopeTarget t, Action replay)
        {
            if (aimErrors.Off || aimAway != AimAway.None || !fc.IsAiming || !GunDownFor(t)) return false;
            StanceSupport.RightLeavesAim(fc); // a High Ready and the like waiting behind the aiming does not come in now
            aimGun = fc;
            aimAway = AimAway.Leaving;
            aimWanted = true;
            aimHandWent = false;
            aimReplay = replay;
            aimLeftAt = Time.time;
            OwnAim(fc, false);
            Log($"[right hand] {t.Name}: aiming, and {(IsTilted(t) ? "the gun is tilted for this sight" : "the hand goes between the sight and the face")}: gun down first");
            return true;
        }

        private static void OwnAim(Player.FirearmController fc, bool on)
        {
            aimOwnCall = true;
            try
            {
                if (on) fc.ToggleAim(); // as the key does
                else fc.SetAim(false);
            }
            finally { aimOwnCall = false; }
        }

        /// <summary>Prefix of ToggleAim (toggle) and SetAim(bool): false = kept until the right hand is back on the grip.</summary>
        internal static bool InterceptAim(Player.FirearmController fc, bool toggle, bool on)
        {
            if (aimOwnCall || aimErrors.Off || fc == null) return true;
            try
            {
                return KeepAim(fc, toggle, on);
            }
            catch (Exception error)
            {
                aimErrors.Fault(error);
                return true; // aiming as in the game
            }
        }

        private static bool KeepAim(Player.FirearmController fc, bool toggle, bool on)
        {
            if (gunLocked && aimAway == AimAway.None && ReferenceEquals(fc, lockGun) && GunLocked) return LockLetsAim(fc, toggle, on); // src/StanceLock.cs
            if (aimAway == AimAway.None)
            {
                // Not aiming when the hand went: aiming may not start in the middle of it either.
                if (!RightHandOut || side != HandSide.Right || !(rightBehind || rightTilts || GunDownFor(target)) || !ReferenceEquals(fc, controller) || fc.IsAiming || !(toggle || on)) return true;
                aimGun = fc;
                aimAway = AimAway.Away;
                aimWanted = false;
                aimHandWent = true;
                aimBusyAt = Time.time;
            }
            if (!ReferenceEquals(fc, aimGun)) return true;
            bool before = aimWanted;
            aimWanted = toggle ? !aimWanted : on;
            if (aimWanted != before) Log($"[right hand] aim key: {(aimWanted ? "aiming waits until the hand is on the grip" : "let go, no aiming after this move")}");
            return !toggle && !on; // "not aiming" is what it is already
        }

        /// <summary>Trigger pulled while the gun was still coming down: the scope change is forgotten, aiming goes on.</summary>
        private static bool CancelAimReplay()
        {
            if (aimAway != AimAway.Leaving) return false;
            aimReplay = null;
            aimAway = AimAway.Away;
            aimBusyAt = -1f;
            return true;
        }

        private static float AimLeft(Player p)
        {
            if (!aimingWeightSought)
            {
                aimingWeightSought = true;
                try { aimingWeight = AccessTools.FieldRefAccess<ProceduralWeaponAnimation, float>("_aimingWeight"); }
                catch (Exception error) { Log("[right hand] no _aimingWeight in this game version, a fixed time instead: " + error.Message); }
            }
            ProceduralWeaponAnimation pwa = p.ProceduralWeaponAnimation;
            return aimingWeight != null && pwa != null ? aimingWeight(pwa) : Time.time - aimLeftAt < 0.35f ? 1f : 0f;
        }

        /// <summary>Plugin.Update, before a kept shot goes.</summary>
        internal static void TickRightAim()
        {
            if (aimAway == AimAway.None) return;
            try
            {
                if (!TryGetMainController(out Player p, out Player.FirearmController fc) || !ReferenceEquals(fc, aimGun) || !Alive(p))
                {
                    Log("[right hand] the gun changed: no aiming after this move");
                    AimSettled();
                    return;
                }
                if (aimAway == AimAway.Leaving)
                {
                    if (StanceSupport.RightLowering) return; // a stance that waited behind the aiming is being put away
                    float left = AimLeft(p), took = Time.time - aimLeftAt;
                    if (left > AimGone && took < AimLeaveMost) return;
                    Log($"[right hand] gun down after {took:0.00} s ({left * 100f:0}% of the aiming pose left), going on");
                    aimAway = AimAway.Away;
                    aimBusyAt = Time.time;
                    Action next = aimReplay;
                    aimReplay = null;
                    next?.Invoke();
                    return;
                }
                if (phase != Phase.Idle && side == HandSide.Right) aimHandWent = true;
                if ((phase != Phase.Idle && !(phase == Phase.Return && weight <= 0.001f)) || waiting.Count > 0 || !Mathf.Approximately(replayZoom, 0f)) aimBusyAt = Time.time;
                if (Time.time - aimBusyAt < (aimHandWent ? 0.001f : AimBackWithout)) return;
                bool again = aimWanted && !fc.IsAiming && !p.IsSprintEnabled && !p.IsInventoryOpened;
                Log($"[right hand] on the grip again: {(again ? "aiming goes on" : aimWanted ? "aiming does not go on (sprinting or inventory)" : "the aim key was let go")}");
                AimSettled();
                if (again) OwnAim(fc, true);
            }
            catch (Exception error)
            {
                AimSettled();
                aimErrors.Fault(error);
            }
        }

        private static void AimSettled()
        {
            aimAway = AimAway.None;
            aimWanted = false;
            aimGun = null;
            aimReplay = null;
        }
    }
}
