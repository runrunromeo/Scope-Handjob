using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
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
            Player p = fc._player;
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
                    Player owner = fc._player;
                    if (owner != null && GameObj.Same(owner.HandsController, fc)) fc.ChangeAimingMode(); // through this prefix again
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
            if (RightStanceFirst(fc, t, () =>
                {
                    ownCalls++; // not a new key press
                    try { fc.ChangeAimingMode(); } // through this prefix again
                    finally { ownCalls--; }
                })) return false;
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
            EFT.Firearms firearms = fc.Firearms;
            ProceduralWeaponAnimation pwa = p.ProceduralWeaponAnimation;
            Il2CppSystem.Collections.Generic.List<ProceduralWeaponAnimation.SightNBone> aims = pwa != null ? pwa.ScopeAimTransforms : null;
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
                bool byRecord = own < 0;
                if (byRecord) own = MmgaSkeetAim(pwa, aims);
                if (own < 0)
                {
                    // Two aim points: every press flips it. More (a 1x on top too): cannot tell which press flips it.
                    if (aims.Count != 2)
                    {
                        Log($"change sight: {vc.name}'s own aim point not found among {aims.Count}: vanilla");
                        return null;
                    }
                    return vc;
                }
                return (current == own) != (next == own) ? vc : null;
            }
            return null;
        }

        // MakeMagnifierGreatAgain (0.7.1, read from its DLL) makes the SkeetIR a front clip-on for the scope in its slot and
        // copies that scope's aim point into the SkeetIR's own aim slot (CopyAimPoint: sight, bone, prefab), so no aim point
        // names the SkeetIR any more. It keeps which slot it is in SkeetIrSightSelectionPatch.FrontClipOnStates (a magnified
        // scope behind) or FixedOneXStates (a 1x behind): key = the ProceduralWeaponAnimation's instance id, value.SkeetAim =
        // that slot. Thermal in line = that slot selected (IsSelectedAim). Two aim points: every press flips it, so the old
        // rule worked; a third aim point (a 1x on top of the mount, player report 2026-12-14) needs the slot itself.
        private const string MmgaAssembly = "MakeMagnifierGreatAgain";
        private const string MmgaSelectionPatch = "MakeMagnifierGreatAgain.SkeetIrSightSelectionPatch";
        private static readonly string[] MmgaStateTables = { "FrontClipOnStates", "FixedOneXStates" };
        private static FieldInfo[] mmgaTables;
        private static bool mmgaLooked, mmgaFailLogged;

        /// <summary>Index of the SkeetIR's own aim slot as MMGA keeps it, or -1 (MMGA absent / other version / not set up).</summary>
        private static int MmgaSkeetAim(ProceduralWeaponAnimation pwa, Il2CppSystem.Collections.Generic.List<ProceduralWeaponAnimation.SightNBone> aims)
        {
            try
            {
                if (!mmgaLooked)
                {
                    mmgaLooked = true;
                    Type patch = null;
                    foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                        if (asm.GetName().Name == MmgaAssembly) patch = asm.GetType(MmgaSelectionPatch, false);
                    if (patch != null)
                    {
                        var found = new List<FieldInfo>();
                        foreach (string name in MmgaStateTables)
                        {
                            FieldInfo f = patch.GetField(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                            if (f != null && typeof(IDictionary).IsAssignableFrom(f.FieldType)) found.Add(f);
                        }
                        mmgaTables = found.ToArray();
                    }
                    Log(patch == null ? "MMGA not loaded: no SkeetIR aim record to read"
                        : $"MMGA SkeetIR aim record: {mmgaTables.Length} of {MmgaStateTables.Length} tables found");
                }
                if (mmgaTables == null || pwa == null) return -1;
                int key = pwa.GetInstanceID();
                foreach (FieldInfo table in mmgaTables)
                {
                    if (!(table.GetValue(null) is IDictionary states) || !states.Contains(key)) continue;
                    object state = states[key];
                    FieldInfo field = state?.GetType().GetField("SkeetAim", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (!(field?.GetValue(state) is ProceduralWeaponAnimation.SightNBone skeet)) continue;
                    for (int i = 0; i < aims.Count; i++)
                        if (GameObj.Same(aims[i], skeet)) return i;
                }
            }
            catch (Exception error)
            {
                if (!mmgaFailLogged) Plugin.Log.LogWarning(Plugin.LogTag + " could not read MMGA's SkeetIR aim record: " + error.Message);
                mmgaFailLogged = true;
            }
            return -1;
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
