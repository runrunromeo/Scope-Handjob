using System;
using System.Reflection;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;

namespace ScopeHandjob
{
    internal static class Patches
    {
        private static Harmony harmonyInstance;

        internal static void Install(Harmony harmony)
        {
            harmonyInstance = harmony;
            Patch(harmony, AccessTools.Method(typeof(ScopeZoomHandler), "GetZoomInput"),
                postfix: nameof(ZoomInputPostfix));
            Patch(harmony, AccessTools.Method(typeof(ScopeZoomHandler), "method_4"),
                postfix: nameof(ZoomStepPostfix));
            Patch(harmony, AccessTools.Method(typeof(ScopeZoomHandler), "method_11"),
                postfix: nameof(KnobRotatePostfix)); // the ring's own turn (Knob: Ring Turn Scale)
            Patch(harmony, AccessTools.Method(typeof(Player.FirearmController), "SetScopeMode", new[] { typeof(ScopeState[]) }),
                prefix: nameof(SetScopeModePrefix), postfix: nameof(SetScopeModePostfix));
            // After every other mod's prefix: a mod may move the change onto another sight (MMGA SkeetIR -> scope behind).
            harmony.Patch(AccessTools.Method(typeof(Player.FirearmController), "SetScopeMode", new[] { typeof(ScopeState[]) }),
                prefix: new HarmonyMethod(typeof(Patches), nameof(SetScopeModeLatePrefix)) { priority = Priority.Last });
            Patch(harmony, AccessTools.Method(typeof(SightModVisualControllers), "ForceChangeScopeState"),
                prefix: nameof(ForceChangeScopeStatePrefix));
            // Change-sight key: the hand flips a clip-on whose flip follows the selected aim point (MMGA SkeetIR). Optional.
            MethodBase aimChange = AccessTools.Method(typeof(Player.FirearmController), "ChangeAimingMode", Type.EmptyTypes);
            if (aimChange != null) harmony.Patch(aimChange, prefix: new HarmonyMethod(typeof(Patches), nameof(AimChangePrefix)),
                finalizer: new HarmonyMethod(typeof(Patches), nameof(AimChangeFinalizer)));
            else Plugin.Log.LogWarning(Plugin.LogTag + " FirearmController.ChangeAimingMode not found: clip-on flips (SkeetIR) without the hand");
            // Guard for mod sights with fewer Zooms than modes (Eukyre RMR HD). Optional: a missing method only loses it.
            MethodBase opticZoom = AccessTools.Method(typeof(SightComponent), "GetCurrentOpticZoom", Type.EmptyTypes);
            if (opticZoom != null) harmony.Patch(opticZoom, prefix: new HarmonyMethod(typeof(Patches), nameof(OpticZoomPrefix)));
            else Plugin.Log.LogWarning(Plugin.LogTag + " SightComponent.GetCurrentOpticZoom not found, short zoom list guard off");
            // Elbow smoothing: after every other AdjustElbows postfix (Stance Overhaul moves the elbow goal there too).
            MethodBase adjustElbows = AccessTools.Method(typeof(Player), "AdjustElbows", new[] { typeof(float) });
            if (adjustElbows == null) throw new MissingMethodException("game method not found for AdjustElbowsPostfix");
            harmony.Patch(adjustElbows, postfix: new HarmonyMethod(typeof(Patches), nameof(AdjustElbowsPostfix)) { priority = Priority.Last });
            ScopeScreens.Install(harmony); // thermal / night vision screens on when not aiming (optional: a missing method only loses it)
            // The hand target is set after every other IkProcess prefix: Stance Overhaul's HandIKPatch moves the gun to the
            // eye there while aiming, and a target set before that misses the moved gun. Without Priority.Last this only
            // worked because our GUID sorts after Stance Overhaul's (found 2026-11-26).
            MethodBase ikProcess = AccessTools.Method(typeof(Player), "IkProcess", new[] { typeof(float) });
            if (ikProcess == null) throw new MissingMethodException("game method not found for IkProcessPrefix");
            harmony.Patch(ikProcess, prefix: new HarmonyMethod(typeof(Patches), nameof(IkProcessPrefix)) { priority = Priority.Last },
                postfix: new HarmonyMethod(typeof(Patches), nameof(IkProcessPostfix))); // postfix: right hand
            // Right hand: the gun pulled into the shoulder (src/RightBrace.cs): after Stance Overhaul's prefix (400) has put the
            // gun in place, before any mod's hands (0); the sway stands still meanwhile.
            harmony.Patch(ikProcess, prefix: new HarmonyMethod(typeof(Patches), nameof(BracePrefix)) { priority = 1 });
            // Right hand off the grip: a trigger pull waits until it is back (src/RightFire.cs).
            MethodBase trigger = AccessTools.Method(typeof(Player.FirearmController), "SetTriggerPressed", new[] { typeof(bool) });
            if (trigger != null) harmony.Patch(trigger, prefix: new HarmonyMethod(typeof(Patches), nameof(TriggerPrefix)) { priority = Priority.First });
            else Plugin.Log.LogWarning(Plugin.LogTag + " FirearmController.SetTriggerPressed not found: shots do not wait for the right hand");
            // Right hand behind the sight: the aim key meanwhile is remembered, aiming goes on once the hand is on the grip.
            MethodBase toggleAim = AccessTools.Method(typeof(Player.FirearmController), "ToggleAim", Type.EmptyTypes);
            MethodBase setAim = AccessTools.Method(typeof(Player.FirearmController), "SetAim", new[] { typeof(bool) });
            if (toggleAim != null && setAim != null)
            {
                harmony.Patch(toggleAim, prefix: new HarmonyMethod(typeof(Patches), nameof(ToggleAimPrefix)) { priority = Priority.First });
                harmony.Patch(setAim, prefix: new HarmonyMethod(typeof(Patches), nameof(SetAimPrefix)) { priority = Priority.First });
            }
            else Plugin.Log.LogWarning(Plugin.LogTag + " FirearmController.ToggleAim / SetAim not found: aiming does not wait for the right hand");
            foreach (Type sway in new[] { typeof(EFT.Animations.BreathEffector), typeof(EFT.Animations.HandShakeEffector) })
            {
                MethodBase process = AccessTools.Method(sway, "Process", new[] { typeof(float) });
                if (process != null) harmony.Patch(process, prefix: new HarmonyMethod(typeof(Patches), nameof(SwayPrefix)) { priority = Priority.First });
                else Plugin.Log.LogWarning(Plugin.LogTag + " " + sway.Name + ".Process not found: that sway goes on while the right hand works");
            }
            // After the arms are solved: the right elbow's goal goes back to where the game had it (src/RightArm.cs).
            MethodBase ikApply = AccessTools.Method(typeof(Player), "IkApply", new[] { typeof(float) });
            if (ikApply != null) harmony.Patch(ikApply, postfix: new HarmonyMethod(typeof(Patches), nameof(IkApplyPostfix)));
            // The hand covers red dot / holo reticles: tested after the arm is solved (IkApply), and the game's last image
            // pass skips an aimed reticle the hand covers (both optional: missing = the reticle shows over the hand).
            MethodBase ikApplyCover = AccessTools.Method(typeof(Player), "IkApply", new[] { typeof(float) });
            if (ikApplyCover != null) harmony.Patch(ikApplyCover, postfix: new HarmonyMethod(typeof(Patches), nameof(IkApplyCoverPostfix)));
            HandDriver.InstallReticleCover(harmony);
            // Mounting lying down turns the body about the eye, not the hips (optional: a missing method only loses it).
            MethodBase mountSetData = AccessTools.Method(typeof(EFT.WeaponMounting.PlayerMountingPointData), "SetData");
            // Late: after a public 1.4.6 beside the dev build, which moves the target even when switched off. Without the step
            // hook a blocked body would cost the mount, so both or none.
            MethodBase mountStep = AccessTools.Method(typeof(EFT.WeaponMountingStates.IdleWeaponMountingState), "ManualAnimatorMoveUpdate");
            if (mountSetData != null && mountStep != null)
            {
                harmony.Patch(mountStep, prefix: new HarmonyMethod(typeof(Patches), nameof(MountStepPrefix)));
                harmony.Patch(mountSetData, prefix: new HarmonyMethod(typeof(Patches), nameof(MountSetDataPrefix)) { priority = Priority.VeryLow });
            }
            else Plugin.Log.LogWarning(Plugin.LogTag + " the game's mounting methods were not found, the body turns the game's way when mounting");
            // Reload / magazine check / chamber check wait while the hand is out (1.3.0; doors etc.: InstallInteractionHolds).
            MethodBase translate = AccessTools.Method(typeof(GamePlayerOwner), "TranslateCommand", new[] { typeof(EFT.InputSystem.ECommand) });
            if (translate != null) harmony.Patch(translate, prefix: new HarmonyMethod(typeof(Patches), nameof(TranslateCommandPrefix)));
            else Plugin.Log.LogWarning(Plugin.LogTag + " GamePlayerOwner.TranslateCommand not found: reload / check commands will not wait for the hand");
        }

        /// <summary>
        /// Plugin.Start (1.3.0): doors (StartInteraction: open / close / breach / unlock), other world objects
        /// (ExecuteInteraction: switches...) and loot (Interact) wait while the hand is out. Hooked on EFT.Player and on every
        /// subclass that overrides them, so the outermost one waits: Fika's FikaPlayer sends its packet after base, so the
        /// whole call, packet included, waits and the other players stay in step.
        /// </summary>
        internal static void InstallInteractionHolds()
        {
            if (harmonyInstance == null) return;
            Type baseType = typeof(Player);
            var signatures = new (string Name, Type[] Args)[]
            {
                ("StartInteraction", new[] { typeof(EFT.Interactive.WorldInteractiveObject), typeof(EFT.Interactive.InteractionResult), typeof(Action) }),
                ("ExecuteInteraction", new[] { typeof(EFT.Interactive.WorldInteractiveObject), typeof(EFT.Interactive.InteractionResult) }),
                ("Interact", new[] { typeof(EFT.InventoryLogic.IItemOwner), typeof(Comfort.Common.Callback) }),
            };
            string gameAssembly = baseType.Assembly.GetName().Name;
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    if (asm.IsDynamic) continue;
                    if (asm != baseType.Assembly && !Array.Exists(asm.GetReferencedAssemblies(), n => n.Name == gameAssembly)) continue;
                    Type[] types;
                    try
                    {
                        types = asm.GetTypes();
                    }
                    catch (ReflectionTypeLoadException partial)
                    {
                        types = partial.Types;
                    }
                    foreach (Type t in types)
                    {
                        if (t == null || (t != baseType && !t.IsSubclassOf(baseType))) continue;
                        foreach ((string name, Type[] args) in signatures)
                        {
                            MethodInfo m = t.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
                                null, args, null);
                            if (m == null || m.IsAbstract) continue;
                            harmonyInstance.Patch(m, prefix: new HarmonyMethod(typeof(Patches), nameof(InteractionPrefix)));
                            if (t != baseType) Plugin.Log.LogInfo(Plugin.LogTag + " interactions wait for the hand also in " + t.FullName + "." + name + " (" + asm.GetName().Name + ")");
                        }
                    }
                }
                catch (Exception error)
                {
                    Plugin.Log.LogWarning(Plugin.LogTag + " could not look at " + asm.GetName().Name + " for interaction overrides: " + error.Message);
                }
            }
        }

        /// <summary>Plugin.Start: every mod is loaded (src/StanceLock.cs).</summary>
        internal static void InstallStanceLock()
        {
            try
            {
                MethodBase change = harmonyInstance != null ? StanceSupport.LockPoint : null;
                if (change != null) harmonyInstance.Patch(change, prefix: new HarmonyMethod(typeof(Patches), nameof(StanceChangePrefix)));
            }
            catch (Exception error)
            {
                Plugin.Log.LogWarning(Plugin.LogTag + " Stance Overhaul's stances do not wait for the gun in the shoulder: " + error.Message);
            }
        }

        private static bool StanceChangePrefix(object __instance) => StanceSupport.MayChange(__instance);

        private static bool InteractionPrefix(Player __instance, MethodBase __originalMethod, object[] __args) =>
            HandDriver.HoldInteraction(__instance, __originalMethod, __args);

        private static bool TranslateCommandPrefix(GamePlayerOwner __instance, EFT.InputSystem.ECommand command,
            ref EFT.InputSystem.InputNode.ETranslateResult __result)
        {
            if (HandDriver.HoldGameCommand(__instance, command)) return true;
            __result = EFT.InputSystem.InputNode.ETranslateResult.Block; // taken: given to the game again once the hand is back
            return false;
        }

        private static void Patch(Harmony harmony, MethodBase target, string prefix = null, string postfix = null)
        {
            if (target == null) throw new MissingMethodException("game method not found for " + (prefix ?? postfix));
            harmony.Patch(target,
                prefix: prefix == null ? null : new HarmonyMethod(typeof(Patches), prefix),
                postfix: postfix == null ? null : new HarmonyMethod(typeof(Patches), postfix));
        }

        private static void ZoomInputPostfix(ScopeZoomHandler __instance, ref float __result)
        {
            __result = HandDriver.FilterZoom(__instance, __result);
            HandDriver.PlaceKnobOnce(__instance);
        }

        /// <summary>Only steps in when the sight's Zooms list is too short for its mode; otherwise the game's own code runs.</summary>
        private static bool OpticZoomPrefix(SightComponent __instance, ref float __result)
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

        private static void KnobRotatePostfix(ScopeZoomHandler __instance)
        {
            HandDriver.AfterKnobRotate(__instance);
        }

        private static void ZoomStepPostfix(ScopeZoomHandler __instance)
        {
            HandDriver.AfterZoomStep(__instance);
        }

        private static bool SetScopeModePrefix(Player.FirearmController __instance, ScopeState[] scopeStates)
        {
            if (overrideDepth > 0) return true; // already decided in a subclass override (Fika) that is calling base now
            bool go = HandDriver.InterceptMode(__instance, scopeStates);
            if (go) HandDriver.BeginModeRequest(__instance, scopeStates); // which sights this change really switches
            return go;
        }

        private static bool SetScopeModeLatePrefix(Player.FirearmController __instance, ScopeState[] scopeStates)
        {
            return HandDriver.LateModeCheck(__instance, scopeStates);
        }

        private static void SetScopeModePostfix()
        {
            if (overrideDepth > 0) return; // the subclass override's finalizer ends the request
            HandDriver.EndModeRequest();
        }

        // ---------------------------------------------------------------- subclass overrides (Fika)

        // Fika's own-player controller overrides SetScopeMode: it sends the change to the other players, THEN calls base.
        // Holding the change only at base let the others see it at the key press (and kept it when we dropped the press).
        // So every override of SetScopeMode gets the same decision first; when it goes ahead, the base hook stands aside.
        private static int overrideDepth;
        private static readonly System.Collections.Generic.Stack<bool> overrideWent = new System.Collections.Generic.Stack<bool>();

        /// <summary>Plugin.Start (every mod loaded): hook SetScopeMode in every subclass that overrides it.</summary>
        internal static void InstallOverrides()
        {
            if (harmonyInstance == null) return;
            Type baseType = typeof(Player.FirearmController);
            string gameAssembly = baseType.Assembly.GetName().Name;
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    if (asm.IsDynamic) continue;
                    if (asm != baseType.Assembly && !Array.Exists(asm.GetReferencedAssemblies(), n => n.Name == gameAssembly)) continue;
                    Type[] types;
                    try
                    {
                        types = asm.GetTypes();
                    }
                    catch (ReflectionTypeLoadException partial)
                    {
                        types = partial.Types;
                    }
                    foreach (Type t in types)
                    {
                        if (t == null || t == baseType || !t.IsSubclassOf(baseType)) continue;
                        MethodInfo aim = t.GetMethod("ChangeAimingMode", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
                            null, Type.EmptyTypes, null);
                        if (aim != null && !aim.IsAbstract)
                        {
                            harmonyInstance.Patch(aim,
                                prefix: new HarmonyMethod(typeof(Patches), nameof(AimChangePrefix)),
                                finalizer: new HarmonyMethod(typeof(Patches), nameof(AimChangeFinalizer)));
                            Plugin.Log.LogInfo(Plugin.LogTag + " also hooked " + t.FullName + ".ChangeAimingMode (" + asm.GetName().Name + ")");
                        }
                        MethodInfo m = t.GetMethod("SetScopeMode", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
                            null, new[] { typeof(ScopeState[]) }, null);
                        if (m == null || m.IsAbstract) continue;
                        harmonyInstance.Patch(m,
                            prefix: new HarmonyMethod(typeof(Patches), nameof(OverridePrefix)),
                            finalizer: new HarmonyMethod(typeof(Patches), nameof(OverrideFinalizer)));
                        Plugin.Log.LogInfo(Plugin.LogTag + " also hooked " + t.FullName + ".SetScopeMode (" + asm.GetName().Name + ")");
                    }
                }
                catch (Exception error)
                {
                    Plugin.Log.LogWarning(Plugin.LogTag + " could not look at " + asm.GetName().Name + " for SetScopeMode overrides: " + error.Message);
                }
            }
        }

        // Change-sight key: decided once, in the outermost override (EFT's ClientFirearmController sends the packet after
        // calling base; Fika may override too); the inner calls down to base go through.
        private static int aimChangeDepth;
        private static readonly ErrorGate aimErrors = new ErrorGate("the change sight key"), zoomListErrors = new ErrorGate("the short zoom list guard");
        private static readonly System.Collections.Generic.Stack<bool> aimChangeWent = new System.Collections.Generic.Stack<bool>();

        private static bool AimChangePrefix(Player.FirearmController __instance)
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

        private static void AimChangeFinalizer()
        {
            if (aimChangeWent.Count == 0) return;
            if (aimChangeWent.Pop()) aimChangeDepth--;
        }

        private static bool OverridePrefix(Player.FirearmController __instance, ScopeState[] scopeStates)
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

        private static void OverrideFinalizer()
        {
            if (overrideWent.Count == 0) return;
            if (!overrideWent.Pop()) return;
            overrideDepth--;
            if (overrideDepth == 0) HandDriver.EndModeRequest();
        }

        /// <summary>Vanilla snaps every variable scope on the gun on any mode change: only the switched one may snap.</summary>
        private static bool ForceChangeScopeStatePrefix(SightModVisualControllers __instance)
        {
            return !HandDriver.SkipZoomSnap(__instance);
        }

        private static readonly ErrorGate elbowErrors = new ErrorGate("elbow smoothing"), armErrors = new ErrorGate("the arm step", true);

        private static void AdjustElbowsPostfix(Player __instance)
        {
            if (!elbowErrors.Off) try
            {
                HandDriver.AfterAdjustElbows(__instance);
                HandDriver.ElbowDownForEye(__instance); // mounted, shoulder near the eye: the elbow goes down
            }
            catch (Exception error)
            {
                elbowErrors.Fault(error); // elbow left to the game
            }
            HandDriver.LeftElbow(__instance); // elbow and shoulder give way for the wrist (src/LeftElbow.cs), catches its own errors
            HandDriver.RightElbow(__instance); // F12 slider (src/RightArm.cs), catches its own errors
        }

        private static void IkProcessPrefix(Player __instance, float distance2Camera)
        {
            if (armErrors.Off) return;
            try
            {
                HandDriver.UndoLeftShoulder(__instance);
                HandDriver.SteadyHandguard(__instance); // src/SteadyHand.cs, catches its own errors
                HandDriver.BeforeIk(__instance, distance2Camera);
                HandDriver.SwapStep(__instance, distance2Camera); // changed hands: the right one holds the gun (src/HandSwap.cs), catches its own errors
            }
            catch (Exception error)
            {
                HandDriver.LetHandGo(); // as on 5.0: a sight change that waited for the hand goes to the game now
                armErrors.Fault(error);
            }
        }

        private static void IkApplyCoverPostfix(Player __instance)
        {
            if (armErrors.Off) return;
            try
            {
                HandDriver.AfterArms(__instance); // the elbow's goal back (src/LeftElbow.cs)
                HandDriver.UpdateReticleCover(__instance); // catches its own errors (switches itself off)
            }
            catch (Exception error)
            {
                HandDriver.LetHandGo(); // as on 5.0: a sight change that waited for the hand goes to the game now
                armErrors.Fault(error);
            }
        }

        private static void MountSetDataPrefix(EFT.WeaponMounting.PlayerMountingPointData __instance, ref UnityEngine.Vector3 playerTargetPos,
            UnityEngine.Quaternion targetBodyRotation)
        {
            try { HandDriver.BeforeMountSetData(__instance, ref playerTargetPos, targetBodyRotation); }
            catch (Exception error) { HandDriver.MountFault(error); }
        }

        private static void MountStepPrefix(EFT.WeaponMountingStates.IdleWeaponMountingState __instance, float __0)
        {
            try { HandDriver.KeepMount(__instance.MovementContext, __0); }
            catch (Exception error) { HandDriver.MountFault(error); }
        }

        private static void BracePrefix(Player __instance)
        {
            HandDriver.Brace(__instance); // both catch their own errors
            HandDriver.SwapShakeStep(__instance);
        }

        private static bool SwayPrefix(object __instance) => !HandDriver.SwayStopped(__instance);

        private static bool TriggerPrefix(Player.FirearmController __instance, bool pressed) => HandDriver.InterceptTrigger(__instance, pressed);

        private static bool ToggleAimPrefix(Player.FirearmController __instance) => HandDriver.InterceptAim(__instance, true, false);

        private static bool SetAimPrefix(Player.FirearmController __instance, bool value) => HandDriver.InterceptAim(__instance, false, value);

        private static void IkProcessPostfix(Player __instance)
        {
            HandDriver.AfterIk(__instance);
        }

        private static void IkApplyPostfix(Player __instance)
        {
            try { HandDriver.AfterIkApply(__instance); }
            catch (Exception) { }
        }
    }
}
