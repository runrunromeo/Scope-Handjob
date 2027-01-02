using System;
using System.Reflection;
using EFT;
using HarmonyLib;

namespace ScopeHandjob
{
    /// <summary>
    /// A 1x sight in the slot of MakeMagnifierGreatAgain's SkeetIR (user 2027-01-01: the lens cover of the Aimpoint CS could not
    /// be opened there). MMGA 0.7.1 takes such a sight for one with nothing to switch and drops every mode change of it
    /// ("Consumed Change Zoom for fixed 1x Skeet-IR child"), with or without this mod: a lens cover stays shut, a red dot keeps
    /// its reticle, and the hand worked it for nothing. So:
    /// - a mode change that really moves a sight other than the SkeetIR on is let through (MMGA has already kept the SkeetIR itself
    ///   out of it by then). Does a later MMGA let it through itself, this does nothing;
    /// - SkeetIR in line and selected: the game asks nobody or the SkeetIR to move on. Is there a lens cover behind it, the press is for that
    ///   cover (with a magnified scope behind MMGA hands the press on itself).
    /// MMGA is looked up once (Plugin.Start); not installed = nothing of this runs. 4.1.6 only: there is no MMGA for 5.0.
    /// </summary>
    internal static partial class HandDriver
    {
        private const string MmgaZoomPatch = "MakeMagnifierGreatAgain.SkeetIrChildZoomForwardPatch";
        private static readonly ErrorGate behindErrors = new ErrorGate("a sight behind the SkeetIR");
        private static bool behindInstalled;

        /// <summary>Plugin.Start: every plugin is loaded.</summary>
        internal static void InstallSkeetBehind(Harmony harmony)
        {
            try
            {
                Type patch = null;
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                    if (asm.GetName().Name == MmgaAssembly) patch = asm.GetType(MmgaZoomPatch, false);
                MethodInfo prefix = patch?.GetMethod("Prefix", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                ParameterInfo[] takes = prefix?.GetParameters();
                if (takes == null || takes.Length != 3 || prefix.ReturnType != typeof(bool) || takes[0].ParameterType != typeof(Player.FirearmController) ||
                    takes[2].ParameterType != typeof(object[])) return; // no MMGA, or one that does it another way
                harmony.Patch(prefix, postfix: new HarmonyMethod(typeof(HandDriver), nameof(SkeetZoomPostfix)));
                behindInstalled = true;
                Log("MMGA found: a 1x sight behind the SkeetIR may switch");
            }
            catch (Exception error)
            {
                Plugin.Log.LogWarning(Plugin.LogTag + " could not look after the sight behind MMGA's SkeetIR: " + error.Message);
            }
        }

        /// <summary>After MMGA's own look at a mode change; __result false = it dropped it.</summary>
        private static void SkeetZoomPostfix(Player.FirearmController __0, object[] __2, ref bool __result)
        {
            if (__result || behindErrors.Off || !Settings.Active) return;
            try
            {
                if (__0 == null || __2 == null || __2.Length == 0 || !(__2[0] is ScopeState[] states)) return;
                Player p = HandsOwner(__0);
                if (p == null || !p.IsYourPlayer) return;
                EFT.Firearms firearms = FirearmsOf(__0);
                if (firearms == null) return;
                foreach (ScopeState state in states)
                {
                    SightModVisualControllers vc = ScopeTargets.ForSight(firearms, state.Id);
                    int[] selected = vc?.SightMod?.ScopesSelectedModes;
                    int index = state.ScopeIndexInsideSight;
                    if (selected == null || index < 0 || index >= selected.Length || selected[index] == state.ScopeMode || IsAimFlipClipOn(vc)) continue;
                    __result = true;
                    Log($"{vc.name} behind the SkeetIR: MMGA dropped its mode change, it goes through");
                    return;
                }
            }
            catch (Exception error)
            {
                behindErrors.Fault(error);
            }
        }

        private static bool IsAimFlipClipOn(SightModVisualControllers vc) =>
            vc?.SightMod?.Item != null && Array.IndexOf(AimFlipClipOns, vc.SightMod.Item.TemplateId.ToString()) >= 0;

        /// <summary>Mode key with the SkeetIR in line and selected: the press for the lens cover of the 1x sight in its slot, or null = not such a press.</summary>
        private static ScopeState[] CoverBehindSkeet(Player.FirearmController fc, ScopeState[] states)
        {
            if (!behindInstalled || behindErrors.Off || ownCalls > 0 || fc.Item == null) return null;
            var pwa = HandsOwner(fc)?.ProceduralWeaponAnimation;
            var aims = pwa != null ? pwa.ScopeAimTransforms : null;
            EFT.Firearms firearms = FirearmsOf(fc);
            if (aims == null || firearms == null) return null;
            SightModVisualControllers skeet = ScopeTargets.Find(firearms, IsAimFlipClipOn);
            if (skeet == null) return null;
            int aim = fc.Item.AimIndex.Value;
            if (aim < 0 || aim >= aims.Count || aims[aim] == null) return null;
            if (aims[aim].Mod?.Item?.Id != skeet.SightMod.Item.Id && MmgaSkeetAim(pwa, aims) != aim) return null;
            for (int i = 0; i < states.Length; i++)
            {
                SightModVisualControllers vc = ScopeTargets.ForSight(firearms, states[i].Id);
                int[] selected = vc?.SightMod?.ScopesSelectedModes;
                int index = states[i].ScopeIndexInsideSight;
                if (selected == null || index < 0 || index >= selected.Length || vc == skeet || vc.transform.parent == null ||
                    vc.transform.parent.GetComponentInParent<SightModVisualControllers>() != skeet) continue; // in the SkeetIR's own slot, not a red dot on top of that sight
                if (vc.SightMod.HasCurrentZoomGreaterThenOne()) return null; // MMGA hands it on itself
                ScopeTarget t = ScopeTargets.ForMode(vc);
                if (t == null || !t.IsCover) return null;
                var copy = (ScopeState[])states.Clone();
                for (int j = 0; j < copy.Length; j++) copy[j].ScopeMode = Math.Max(0, SelectedMode(firearms, copy[j])); // everything else stays as it is
                copy[i].ScopeMode = selected[index] + 1; // what the game asks of a selected sight
                Log($"mode key with the SkeetIR in line: for the lens cover of {vc.name} behind it");
                return copy;
            }
            return null;
        }
    }
}
