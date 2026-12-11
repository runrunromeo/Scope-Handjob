using System;
using System.Collections.Generic;
using EFT;
using EFT.Animations;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// Flip clip-ons that follow the change-sight key, not the mode key (2026-12-09, user: an HHS-1 style hand for MMGA's
    /// SkeetIR). With MakeMagnifierGreatAgain the SkeetIR is in front (thermal) while its aim point is selected and folded
    /// aside otherwise, so Switch Between Sights flips it. The press is held, the hand swings the SkeetIR like the HHS-1
    /// magnifier, and the press goes through at the same moment the mode key's change would. Every other sight keeps the
    /// vanilla change-sight key (2026-11-17 decision: no hand on CycleScopes in general).
    /// </summary>
    internal static partial class HandDriver
    {
        // Clip-ons whose flip follows the selected aim point: JSOC SkeetIR (as MMGA rebuilds it).
        private static readonly string[] AimFlipClipOns = { "6a668154ed607881737e22c4" };
        // pendingStates value for a held change-sight press (ApplyHeldMode sends it on with ChangeAimingMode).
        private static readonly ScopeState[] AimMarker = new ScopeState[0];
        private static bool aimFlipMove; // the current hand move is for the change-sight key

        /// <summary>FirearmController.ChangeAimingMode() prefix: false = held until the hand reaches the clip-on.</summary>
        internal static bool InterceptAimChange(Player.FirearmController fc)
        {
            if (Replaying || fc == null || !Settings.Active) return true;
            Player p = HandsOwner(fc);
            if (p == null || !p.IsYourPlayer) return true;
            SightModVisualControllers vc = AimFlipClipOn(fc, p);
            if (vc == null) return true;
            DropStale();
            ScopeTarget t = ScopeTargets.ForMode(vc);
            if (t == null || t.Kind != PartKind.Magnifier)
            {
                Log($"change sight flips {vc.name}: no flip part found, vanilla");
                return true;
            }
            if (!HasHandFor(t))
            {
                Log($"change sight flips {vc.name}: no pose for {t.Name}, vanilla");
                return true;
            }
            if (PressTooSoon())
            {
                Log("change sight pressed again within 0.25 s: ignored");
                return false;
            }
            if (StanceSupport.Lowering) return false;
            if (GateWall(fc, () =>
                {
                    Player owner = HandsOwner(fc);
                    if (owner != null && ReferenceEquals(owner.HandsController, fc)) fc.ChangeAimingMode(); // through this prefix again
                }, Settings.ModeKeyOnlyAiming.Value) != WallGate.Go) return false;
            if (phase != Phase.Idle)
            {
                Log($"change sight while the hand is busy ({phase}): ignored, press again");
                return false;
            }
            if (!Alive(p)) return true;
            if (!HandTurnNow(p, fc, out string why))
            {
                Log($"change sight flips {vc.name}: no hand now, {why}; vanilla");
                return true;
            }
            if (!Begin(p, fc, t)) return true;
            TookHand("change sight");
            aimFlipMove = true;
            keyMove = true; // gun shake: hand leaves the handguard, flips, comes back
            pendingStates = waitForHand ? AimMarker : null;
            modeDone = !waitForHand;
            Log($"change sight on {vc.name}: {t.Kind} {t.Name}{(t.Reverse ? " (back in line)" : " (aside)")}, hand reaching");
            return !waitForHand;
        }

        /// <summary>The flip clip-on this change-sight press would flip, or null (none on the gun, or this press leaves it).</summary>
        private static SightModVisualControllers AimFlipClipOn(Player.FirearmController fc, Player p)
        {
            EFT.Firearms firearms = FirearmsOf(fc);
            ProceduralWeaponAnimation pwa = p.ProceduralWeaponAnimation;
            List<ProceduralWeaponAnimation.SightNBone> aims = pwa != null ? pwa.ScopeAimTransforms : null;
            if (firearms == null || aims == null || aims.Count < 2 || fc.Item == null) return null;
            SightModVisualControllers vc = ScopeTargets.Find(firearms, v => v.SightMod != null && v.SightMod.Item != null
                && Array.IndexOf(AimFlipClipOns, v.SightMod.Item.TemplateId.ToString()) >= 0);
            if (vc != null)
            {
                EFT.InventoryLogic.Item item = vc.SightMod.Item;
                int current = fc.Item.AimIndex.Value;
                int next = current + 1 >= aims.Count ? 0 : current + 1; // as ChangeAimingMode (mounted canted skips aside)
                int own = -1;
                for (int i = 0; i < aims.Count && own < 0; i++)
                    if (aims[i] != null && aims[i].Mod != null && aims[i].Mod.Item != null && aims[i].Mod.Item.Id == item.Id) own = i;
                if (own < 0)
                {
                    if (aims.Count != 2) return null; // cannot tell which press flips it
                    return vc;
                }
                return (current == own) != (next == own) ? vc : null;
            }
            return null;
        }

        /// <summary>ApplyHeldMode for a held change-sight press. True = it was one (handled).</summary>
        private static bool ApplyHeldAimChange(ScopeState[] states)
        {
            if (!ReferenceEquals(states, AimMarker)) return false;
            Replaying = true;
            try
            {
                controller.ChangeAimingMode();
                Log("held change sight applied");
                PressShake(player);
            }
            finally
            {
                Replaying = false;
            }
            return true;
        }
    }
}
