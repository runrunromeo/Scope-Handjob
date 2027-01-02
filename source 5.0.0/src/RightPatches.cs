using System;
using System.Reflection;
using EFT;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace ScopeHandjob
{
    /// <summary>The hooks of the right hand (heavy guns): the gun in the shoulder, shots and aiming that wait for it, the sway.</summary>
    internal static class RightPatches
    {
        internal static void Install()
        {
            // The gun pulled into the shoulder; the right hand itself: src/Arms.cs.
            Patches.Need(new BracePatch());
            // Right hand off the grip: a trigger pull waits until it is back (src/RightFire.cs).
            Patches.Try(new TriggerPatch(), "shots do not wait for the right hand");
            // Right hand behind the sight: the aim key meanwhile is remembered, aiming goes on once the hand is on the grip.
            if (Patches.Try(new ToggleAimPatch(), "aiming does not wait for the right hand"))
                Patches.Try(new SetAimPatch(), "aiming does not wait for the right hand");
            foreach (Type sway in new[] { typeof(EFT.Animations.BreathEffector), typeof(EFT.Animations.HandShakeEffector) })
                Patches.Try(new SwayPatch(sway), sway.Name + " goes on while the right hand works");
        }

        /// <summary>
        /// 4.1.6: a Player.IkProcess prefix. 5.0 queues the player for the arm batch at that spot, after the gun got its place
        /// and before AdjustElbows puts the elbow goals on it, so the gun is pulled in here and everything after rides along.
        /// </summary>
        private sealed class BracePatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player), nameof(Player.EnqueueLocalSceneIkPlayer));

            // After a stance mod's prefix (400) has put the gun in place, before any mod's hands (0).
            [PatchPrefix, HarmonyPriority(1)]
            private static void Prefix(Player player)
            {
                HandDriver.Brace(player); // both catch their own errors
                HandDriver.SwapShakeStep(player);
            }
        }
        private sealed class TriggerPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player.FirearmController), "SetTriggerPressed", new[] { typeof(bool) });

            [PatchPrefix, HarmonyPriority(Priority.First)]
            private static bool Prefix(Player.FirearmController __instance, bool pressed) => HandDriver.InterceptTrigger(__instance, pressed);
        }

        private sealed class ToggleAimPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player.FirearmController), "ToggleAim", Type.EmptyTypes);

            [PatchPrefix, HarmonyPriority(Priority.First)]
            private static bool Prefix(Player.FirearmController __instance) => HandDriver.InterceptAim(__instance, true, false);
        }

        private sealed class SetAimPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player.FirearmController), "SetAim", new[] { typeof(bool) });

            [PatchPrefix, HarmonyPriority(Priority.First)]
            private static bool Prefix(Player.FirearmController __instance, bool value) => HandDriver.InterceptAim(__instance, false, value);
        }

        [IgnoreAutoPatch]
        private sealed class SwayPatch : ModulePatch
        {
            private readonly Type sway;

            internal SwayPatch(Type sway) => this.sway = sway;

            protected override MethodBase GetTargetMethod() => AccessTools.Method(sway, "Process", new[] { typeof(float) });

            [PatchPrefix, HarmonyPriority(Priority.First)]
            private static bool Prefix(Il2CppSystem.Object __instance) => !HandDriver.SwayStopped(__instance);
        }

        /// <summary>Plugin.Start: every mod is loaded (src/StanceLock.cs; Stance Overhaul is a 4.1.6 mod so far).</summary>
        internal static void InstallStanceLock()
        {
            MethodBase change = StanceSupport.LockPoint;
            if (change != null) Patches.Try(new StanceChangePatch(change), "Stance Overhaul's stances do not wait for the gun in the shoulder");
        }

        [IgnoreAutoPatch]
        private sealed class StanceChangePatch : ModulePatch
        {
            private readonly MethodBase change;

            internal StanceChangePatch(MethodBase change) => this.change = change;

            protected override MethodBase GetTargetMethod() => change;

            [PatchPrefix]
            private static bool Prefix(object __instance) => StanceSupport.MayChange(__instance);
        }
    }
}
