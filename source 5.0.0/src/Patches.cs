using System;
using System.Collections.Generic;
using System.Reflection;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using RenderStackStructure.Core;
using RenderStackStructure.ImageEffects.CrosshairEffectStructure;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using LootMenu = EFT.InteractionContextHelper.__c__DisplayClass14_0;

namespace ScopeHandjob
{
    /// <summary>
    /// Where the mod hooks into the game (SPT 5.0). SPT 5.0 only allows hooks through its ModulePatch class, so every hook is
    /// a small class here; the work is in HandDriver, as in the SPT 4.1.6 source. Game names that were numbers in 4.1.6:
    /// ScopeZoomHandler method_4 = UpdateFieldOfView, method_11 = SetSwitchRotation; ProceduralWeaponAnimation method_1 =
    /// UpdateOpticSights.
    /// The 5.0 game is compiled ahead of time: a small method can be built into its callers (a hook on it never runs) or
    /// share its code with others (a hook on it hits all of them). Checked for every hook here against the game's own call
    /// list (BepInEx/interop/MethodXrefScanCache.db). Different from 4.1.6 for that reason: Player.IkProcess -> the frame's
    /// arm batch; PlayerMountingPointData.SetData -> WeaponMountingComponent.TrySetPlayerMountingPointData;
    /// SightModVisualControllers.ForceChangeScopeState -> TryGetZoomHandler; Player.Interact -> its three callers.
    /// </summary>
    internal static class Patches
    {
        internal static void Install()
        {
            Need(new ZoomInputPatch());
            Need(new ZoomStepPatch());
            Need(new KnobRotatePatch()); // the ring's own turn (Knob: Ring Turn Scale)
            Need(new ScopeModePatch());
            Need(new ZoomSnapPatch());
            // Change-sight key: the hand flips a clip-on whose flip follows the selected aim point (MMGA SkeetIR).
            Try(new AimChangePatch(typeof(Player.FirearmController)), "clip-on flips (SkeetIR) without the hand");
            // Guard for mod sights with fewer Zooms than modes (Eukyre RMR HD).
            Try(new OpticZoomPatch(), "short zoom list guard off");
            Try(new ScopeScreensPatch(), "thermal / night vision screens stay vanilla");
            // The hand itself, its elbow, and the reticle it covers: once a frame, right before / after the arms are solved.
            Need(new ArmsPatch());
            Try(new ReticleDrawPatch(), "red dot reticles show through the hand");
            RightPatches.Install(); // the right hand (heavy guns)
            // Mounting lying down turns the body about the eye, not the hips.
            // Without the second hook a blocked body would cost the mount, so the first one goes in only with it.
            if (Try(new MountStepPatch(), "the body turns the game's way when mounting"))
                Try(new MountTargetPatch(), "the body turns the game's way when mounting");
            // Reload / magazine check / chamber check wait while the hand is out (1.3.0; doors etc.: InstallInteractionHolds).
            Try(new TranslateCommandPatch(), "reload / check commands will not wait for the hand");
        }

        /// <summary>A hook the mod cannot work without: an error stops the mod (Plugin.Load reports it).</summary>
        internal static void Need(ModulePatch patch) => patch.Enable();

        /// <summary>A hook only one feature needs: an error loses that feature only.</summary>
        internal static bool Try(ModulePatch patch, string lost)
        {
            try
            {
                patch.Enable();
                return true;
            }
            catch (Exception error)
            {
                Plugin.Log.LogWarning(Plugin.LogTag + " " + patch.GetType().Name + " not hooked, " + lost + ": " + error.Message);
                return false;
            }
        }

        // ---------------------------------------------------------------- once every mod has loaded

        // The game's own subclasses that override the hooked methods. Named here, because looking through all of the game's
        // classes for them takes seconds on IL2CPP; other mods' assemblies are still looked through (Fika).
        private static readonly Type[] GamePlayers = { typeof(Player), typeof(ClientPlayer) };
        private static readonly Type[] GameControllers = { typeof(ClientFirearmController) };

        /// <summary>Own subclasses of a game class, from the game (given) and from every other mod.</summary>
        private static IEnumerable<Type> Subclasses(Type baseType, Type[] fromGame)
        {
            foreach (Type t in fromGame) yield return t;
            string gameAssembly = baseType.Assembly.GetName().Name;
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (asm.IsDynamic || asm == baseType.Assembly || asm == typeof(Patches).Assembly) continue;
                Type[] types;
                try
                {
                    if (!Array.Exists(asm.GetReferencedAssemblies(), n => n.Name == gameAssembly)) continue;
                    types = asm.GetTypes();
                }
                catch (ReflectionTypeLoadException partial)
                {
                    types = partial.Types;
                }
                catch (Exception error)
                {
                    Plugin.Log.LogWarning(Plugin.LogTag + " could not look at " + asm.GetName().Name + " for overrides: " + error.Message);
                    continue;
                }
                foreach (Type t in types)
                    if (t != null && t.IsSubclassOf(baseType)) yield return t;
            }
        }

        private const BindingFlags Own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        /// <summary>The class's own version of a method (null: it uses its base's).</summary>
        private static MethodInfo OwnMethod(Type t, string name, params Type[] args)
        {
            MethodInfo m = t.GetMethod(name, Own, null, args, null);
            return m == null || m.IsAbstract ? null : m;
        }

        /// <summary>
        /// Doors (StartInteraction: open / close / breach / unlock), other world objects (ExecuteInteraction: switches...) and
        /// loot (Interact) wait while the hand is out. Hooked on EFT.Player and on every subclass that overrides them, so the
        /// outermost one waits: Fika's player sends its packet after base, so the whole call, packet included, waits and the
        /// other players stay in step.
        /// </summary>
        internal static void InstallInteractionHolds()
        {
            foreach (Type t in Subclasses(typeof(Player), GamePlayers))
            {
                MethodInfo[] targets =
                {
                    OwnMethod(t, "StartInteraction", typeof(EFT.Interactive.WorldInteractiveObject), typeof(EFT.Interactive.InteractionResult),
                        typeof(Il2CppSystem.Action), typeof(bool)),
                    OwnMethod(t, "ExecuteInteraction", typeof(EFT.Interactive.WorldInteractiveObject), typeof(EFT.Interactive.InteractionResult)),
                    // Never EFT.Player's own: 21 other methods share its code. The local player's loot: the callers below.
                    t == typeof(Player) ? null : OwnMethod(t, "Interact", typeof(IItemOwner), typeof(Comfort.Common.Callback)),
                };
                for (int i = 0; i < targets.Length; i++)
                {
                    MethodInfo m = targets[i];
                    if (m == null)
                    {
                        if (t == typeof(Player) && i < 2) Plugin.Log.LogWarning(Plugin.LogTag + " a door / switch / loot method of the game was not found: that one will not wait for the hand");
                        continue;
                    }
                    ModulePatch hold = i == 0 ? new DoorPatch(m) : i == 1 ? new WorldObjectPatch(m) : new LootOwnerPatch(m);
                    if (Try(hold, t.FullName + "." + m.Name + " will not wait for the hand") && t != typeof(Player))
                        Plugin.Log.LogInfo(Plugin.LogTag + " interactions wait for the hand also in " + t.FullName + "." + m.Name);
                }
            }
            Try(new ContainerPatch(), "opening a container will not wait for the hand");
            Try(new LootPatch(nameof(LootMenu._GetAvailableInteractionState_b__8)), "searching loot will not wait for the hand");
            Try(new LootPatch(nameof(LootMenu._GetAvailableInteractionState_b__11)), "searching loot will not wait for the hand");
        }

        /// <summary>SetScopeMode / ChangeAimingMode in every subclass that overrides them.</summary>
        internal static void InstallOverrides()
        {
            foreach (Type t in Subclasses(typeof(Player.FirearmController), GameControllers))
            {
                if (OwnMethod(t, "ChangeAimingMode") != null && Try(new AimChangePatch(t), "its clip-on flips go without the hand"))
                    Plugin.Log.LogInfo(Plugin.LogTag + " also hooked " + t.FullName + ".ChangeAimingMode");
                MethodInfo mode = OwnMethod(t, "SetScopeMode", typeof(Il2CppReferenceArray<ScopeState>));
                if (mode != null && Try(new ScopeModeOverridePatch(mode), "other players see its mode changes at the key press"))
                    Plugin.Log.LogInfo(Plugin.LogTag + " also hooked " + t.FullName + ".SetScopeMode");
            }
        }

        // ---------------------------------------------------------------- the hooks

        private sealed class ZoomInputPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ScopeZoomHandler), nameof(ScopeZoomHandler.GetZoomInput));

            [PatchPostfix]
            private static void Postfix(ScopeZoomHandler __instance, ref float __result)
            {
                __result = HandDriver.FilterZoom(__instance, __result);
                HandDriver.PlaceKnobOnce(__instance);
            }
        }

        private sealed class ZoomStepPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ScopeZoomHandler), nameof(ScopeZoomHandler.UpdateFieldOfView));

            [PatchPostfix]
            private static void Postfix(ScopeZoomHandler __instance) => HandDriver.AfterZoomStep(__instance);
        }

        private sealed class KnobRotatePatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ScopeZoomHandler), nameof(ScopeZoomHandler.SetSwitchRotation));

            [PatchPostfix]
            private static void Postfix(ScopeZoomHandler __instance) => HandDriver.AfterKnobRotate(__instance);
        }

        private sealed class ScopeModePatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() =>
                AccessTools.Method(typeof(Player.FirearmController), "SetScopeMode", new[] { typeof(Il2CppReferenceArray<ScopeState>) });

            [PatchPrefix]
            private static bool Prefix(Player.FirearmController __instance, Il2CppReferenceArray<ScopeState> scopeStates)
            {
                if (overrideDepth > 0) return true; // already decided in a subclass override (Fika) that is calling base now
                bool go = HandDriver.InterceptMode(__instance, scopeStates);
                if (go) HandDriver.BeginModeRequest(__instance, scopeStates); // which sights this change really switches
                return go;
            }

            // After every other mod's prefix: a mod may move the change onto another sight (MMGA SkeetIR -> scope behind).
            [PatchPrefix, HarmonyPriority(Priority.Last)]
            private static bool LatePrefix(Player.FirearmController __instance, Il2CppReferenceArray<ScopeState> scopeStates)
            {
                return HandDriver.LateModeCheck(__instance, scopeStates);
            }

            [PatchPostfix]
            private static void Postfix()
            {
                if (overrideDepth > 0) return; // the subclass override's finalizer ends the request
                HandDriver.EndModeRequest();
            }
        }

        // Subclass overrides of SetScopeMode: the game's network controller and Fika's send the change to the other players,
        // THEN call base. Holding the change only at base let the others see it at the key press (and kept it when we dropped
        // the press). So every override gets the same decision first; when it goes ahead, the base hook stands aside.
        private static int overrideDepth;
        private static readonly Stack<bool> overrideWent = new Stack<bool>();

        [IgnoreAutoPatch]
        private sealed class ScopeModeOverridePatch : ModulePatch
        {
            private readonly MethodBase target;

            internal ScopeModeOverridePatch(MethodBase target) => this.target = target;

            protected override MethodBase GetTargetMethod() => target;

            [PatchPrefix]
            private static bool Prefix(Player.FirearmController __instance, Il2CppReferenceArray<ScopeState> scopeStates)
            {
                bool go = false;
                try
                {
                    go = HandDriver.InterceptMode(__instance, scopeStates);
                    if (go)
                    {
                        overrideDepth++;
                        HandDriver.BeginModeRequest(__instance, scopeStates);
                    }
                }
                finally
                {
                    overrideWent.Push(go); // the finalizer always runs, even if this prefix throws
                }
                return go; // false = the override (and its network send) does not run now; the replay goes through later
            }

            [PatchFinalizer]
            private static void Finalizer()
            {
                if (overrideWent.Count == 0) return;
                if (!overrideWent.Pop()) return;
                overrideDepth--;
                if (overrideDepth == 0) HandDriver.EndModeRequest();
            }
        }

        // Change-sight key: decided once, in the outermost override (EFT's ClientFirearmController sends the packet after
        // calling base; Fika may override too); the inner calls down to base go through.
        private static int aimChangeDepth;
        private static readonly ErrorGate aimErrors = new ErrorGate("the change sight key"), zoomListErrors = new ErrorGate("the short zoom list guard");
        private static readonly Stack<bool> aimChangeWent = new Stack<bool>();

        [IgnoreAutoPatch]
        private sealed class AimChangePatch : ModulePatch
        {
            private readonly Type controller;

            internal AimChangePatch(Type controller) => this.controller = controller;

            protected override MethodBase GetTargetMethod() => OwnMethod(controller, "ChangeAimingMode");

            [PatchPrefix]
            private static bool Prefix(Player.FirearmController __instance)
            {
                bool go = true;
                try
                {
                    if (aimChangeDepth == 0) go = HandDriver.InterceptAimChange(__instance);
                    if (go) aimChangeDepth++;
                }
                catch (Exception error)
                {
                    go = true;
                    aimChangeDepth++;
                    aimErrors.Fault(error); // the game's own change
                }
                finally
                {
                    aimChangeWent.Push(go);
                }
                return go;
            }

            [PatchFinalizer]
            private static void Finalizer()
            {
                if (aimChangeWent.Count == 0) return;
                if (aimChangeWent.Pop()) aimChangeDepth--;
            }
        }

        /// <summary>
        /// Vanilla snaps every variable scope on the gun on any mode change: only the switched one may snap. The snap itself
        /// (ForceChangeScopeState) is built into Firearms.UpdateScopesMode here; that asks TryGetZoomHandler for each sight's
        /// zoom ring first, and "none" makes it leave that sight alone. Only while a mode change runs (SkipZoomSnap).
        /// </summary>
        private sealed class ZoomSnapPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() =>
                AccessTools.Method(typeof(SightModVisualControllers), nameof(SightModVisualControllers.TryGetZoomHandler));

            [PatchPrefix]
            private static bool Prefix(SightModVisualControllers __instance, ref bool __result)
            {
                if (!HandDriver.SkipZoomSnap(__instance)) return true;
                __result = false;
                return false;
            }
        }
        /// <summary>Only steps in when the sight's Zooms list is too short for its mode; otherwise the game's own code runs.</summary>
        private sealed class OpticZoomPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(SightComponent), nameof(SightComponent.GetCurrentOpticZoom), Type.EmptyTypes);

            [PatchPrefix]
            private static bool Prefix(SightComponent __instance, ref float __result)
            {
                if (zoomListErrors.Off) return true;
                try
                {
                    if (!ScopeTargets.ShortZoomList(__instance, out float zoom)) return true;
                    __result = zoom;
                    return false;
                }
                catch (Exception error)
                {
                    zoomListErrors.Fault(error);
                    return true;
                }
            }
        }

        /// <summary>
        /// 4.1.6 solved each player's arms inside its own VisualPass (IkProcess, AdjustElbows, IkApply). 5.0 only queues the
        /// players there and solves what is queued at the end of every player's LateUpdate, still before the picture is squashed
        /// for the FOV setting. So this runs once for you and once more for every bot: src/Arms.cs lets one a frame through.
        /// </summary>
        private sealed class ArmsPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player), nameof(Player.ExecuteLocalSceneIkBatch));

            // After every other mod's prefix: a stance mod may move the gun there, and a target set before that misses it.
            [PatchPrefix, HarmonyPriority(Priority.Last)]
            private static void Prefix() => HandDriver.BeforeArms();

            [PatchPostfix]
            private static void Postfix() => HandDriver.AfterArms();
        }

        /// <summary>
        /// The game draws the reticle of the red dot in use over the finished picture, hand included. While our hand moves it is
        /// drawn only where the arm is not in front of it (src/ReticleDepth.cs).
        /// Own code (not shared), called by CrosshairEffect.Render; the picture is copied before it, so nothing else is lost, and a
        /// mod that adds to it afterwards (a postfix) still runs.
        /// </summary>
        private sealed class ReticleDrawPatch : ModulePatch
        {
            private static readonly ErrorGate errors = new ErrorGate("keeping a covered reticle away");

            protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(CrosshairEffect), nameof(CrosshairEffect.DrawCollimatorCrosshair));

            [PatchPrefix]
            private static bool Prefix(CrosshairEffect __instance, ImageEffectContext context, Renderer renderer)
            {
                if (errors.Off) return true;
                try
                {
                    return HandDriver.DrawReticle(context, __instance._propertyBlock, renderer);
                }
                catch (Exception error)
                {
                    errors.Fault(error);
                    return true;
                }
            }
        }

        private sealed class MountTargetPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(EFT.WeaponMounting.WeaponMountingComponent),
                nameof(EFT.WeaponMounting.WeaponMountingComponent.TrySetPlayerMountingPointData));

            // Late: after a public 1.4.6 beside the dev build, which moves the target even when switched off.
            [PatchPostfix, HarmonyPriority(Priority.VeryLow)]
            private static void Postfix(EFT.WeaponMounting.WeaponMountingComponent __instance, bool __result)
            {
                if (!__result) return; // no mount
                try { HandDriver.TurnMountAboutEye(__instance._movementContext); }
                catch (Exception error) { HandDriver.MountFault(error); }
            }
        }

        private sealed class MountStepPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(EFT.WeaponMountingStates.IdleWeaponMountingState),
                nameof(EFT.WeaponMountingStates.IdleWeaponMountingState.ManualAnimatorMoveUpdate));

            [PatchPrefix]
            private static void Prefix(EFT.WeaponMountingStates.IdleWeaponMountingState __instance, float __0)
            {
                try { HandDriver.KeepMount(__instance.MovementContext, __0); }
                catch (Exception error) { HandDriver.MountFault(error); }
            }
        }

        private sealed class TranslateCommandPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() =>
                AccessTools.Method(typeof(GamePlayerOwner), nameof(GamePlayerOwner.TranslateCommand), new[] { typeof(EFT.InputSystem.ECommand) });

            [PatchPrefix]
            private static bool Prefix(GamePlayerOwner __instance, EFT.InputSystem.ECommand command, ref EFT.InputSystem.InputNode.ETranslateResult __result)
            {
                if (HandDriver.HoldGameCommand(__instance, command)) return true;
                __result = EFT.InputSystem.InputNode.ETranslateResult.Block; // taken: given to the game again once the hand is back
                return false;
            }
        }

        // Parameters by place (__0...): the overrides name them differently.
        [IgnoreAutoPatch]
        private sealed class DoorPatch : ModulePatch
        {
            private readonly MethodBase target;

            internal DoorPatch(MethodBase target) => this.target = target;

            protected override MethodBase GetTargetMethod() => target;

            [PatchPrefix]
            private static bool Prefix(Player __instance, MethodBase __originalMethod, EFT.Interactive.WorldInteractiveObject __0,
                EFT.Interactive.InteractionResult __1, Il2CppSystem.Action __2, bool __3) =>
                HandDriver.HoldInteraction(__instance, __originalMethod, __0, __1, __2, __3);
        }

        [IgnoreAutoPatch]
        private sealed class WorldObjectPatch : ModulePatch
        {
            private readonly MethodBase target;

            internal WorldObjectPatch(MethodBase target) => this.target = target;

            protected override MethodBase GetTargetMethod() => target;

            [PatchPrefix]
            private static bool Prefix(Player __instance, MethodBase __originalMethod, EFT.Interactive.WorldInteractiveObject __0,
                EFT.Interactive.InteractionResult __1) => HandDriver.HoldInteraction(__instance, __originalMethod, __0, __1);
        }

        [IgnoreAutoPatch]
        private sealed class LootOwnerPatch : ModulePatch
        {
            private readonly MethodBase target;

            internal LootOwnerPatch(MethodBase target) => this.target = target;

            protected override MethodBase GetTargetMethod() => target;

            [PatchPrefix]
            private static bool Prefix(Player __instance, MethodBase __originalMethod, IItemOwner __0, Comfort.Common.Callback __1) =>
                HandDriver.HoldInteraction(__instance, __originalMethod, __0, __1);
        }
        /// <summary>Opening a container (crates, jackets, safes...): waits while the hand is out.</summary>
        private sealed class ContainerPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() =>
                AccessTools.Method(typeof(InteractionContextHelper), nameof(InteractionContextHelper.OnContainerOpen));

            [PatchPrefix]
            private static bool Prefix(GamePlayerOwner owner, Il2CppSystem.Action callback, EFT.Interactive.LootableContainer lootableContainer, float initialDistance) =>
                HandDriver.HoldLoot(owner, "container", () => InteractionContextHelper.OnContainerOpen(owner, callback, lootableContainer, initialDistance));
        }

        /// <summary>Searching a body / a bag on the ground (the two menu entries that call Player.Interact): the same.</summary>
        [IgnoreAutoPatch]
        private sealed class LootPatch : ModulePatch
        {
            private readonly string entry;

            internal LootPatch(string entry) => this.entry = entry;

            protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LootMenu), entry);

            [PatchPrefix]
            private static bool Prefix(LootMenu __instance, MethodBase __originalMethod) =>
                HandDriver.HoldLoot(__instance.owner, "loot", () => __originalMethod.Invoke(__instance, null));
        }

        /// <summary>The game's pass that switches scope pictures on and off (aim / pose / mode / weapon changes).</summary>
        private sealed class ScopeScreensPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() =>
                AccessTools.Method(typeof(EFT.Animations.ProceduralWeaponAnimation), nameof(EFT.Animations.ProceduralWeaponAnimation.UpdateOpticSights));

            [PatchPrefix]
            private static void Prefix(EFT.Animations.ProceduralWeaponAnimation __instance) => ScopeScreens.Before(__instance);

            [PatchPostfix]
            private static void Postfix(EFT.Animations.ProceduralWeaponAnimation __instance) => ScopeScreens.After(__instance);
        }
    }
}
