using System;
using System.Collections.Generic;
using System.Reflection;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// 1.5.0 (dev 0.9.123, user 2026-12-21): which Stance Overhaul stances the RIGHT hand may leave the grip in: idle,
    /// Active Aim, Left Shoulder, aiming down sights (and a pistol's own default pose, its idle). In any other stance (Low /
    /// High Ready, Short Stock, Patrol) the gun first goes to idle, then the change comes through again, and as soon as the
    /// gun starts to ease off the stance from before returns, while the hand still goes home (2027-01-01; before: once it was on the grip).
    /// While the hand is out no other stance may come in: one the player picks meanwhile (or one waiting behind aiming) is
    /// kept and put on afterwards instead. Active Aim / Left Shoulder picked meanwhile are fine and stay.
    /// Without Stance Overhaul there are no such stances: nothing to do here.
    /// </summary>
    internal static partial class StanceSupport
    {
        private enum RightState { None, Lowering, Held }

        private static readonly string[] WrongForRight = { "LowReady", "HighReady", "ShortStock", "PatrolStance", "Melee" };
        private const float RightGone = 0.01f;         // pose weight that counts as out of that stance
        private const float RightRestoreAfter = 0.15f; // s without the hand going out at all; once it was out: HandBackGap

        private static RightState rightState;
        private static Player.FirearmController rightOwner;
        private static object rightRestore;            // the IStance to put back
        private static Action rightReplay;
        private static float rightStartedAt, rightBusyAt;
        private static bool rightFiredHip;             // shot from the hip meanwhile
        private static bool rightWorked;               // the hand has been out since the gun is in idle

        private static bool rightBound;
        private static List<object> wrongTypes;
        private static FieldInfo beforeActiveAimField, fromLeanField, beforeLeanField;

        /// <summary>The gun is on its way to idle for the right hand: zoom / mode input is ignored meanwhile.</summary>
        internal static bool RightLowering => rightState == RightState.Lowering;

        /// <summary>No stance put away for a hand, nothing to put back.</summary>
        internal static bool Resting => state == State.None && rightState == RightState.None;

        private static bool BindRight()
        {
            if (!Bind()) return false;
            if (rightBound) return wrongTypes.Count > 0;
            rightBound = true;
            wrongTypes = new List<object>();
            foreach (string name in WrongForRight)
            {
                try { wrongTypes.Add(Enum.Parse(shortStockType.GetType(), name)); }
                catch (Exception) { HandDriver.Log("[right hand] Stance Overhaul has no stance " + name); }
            }
            Type input = chosenField.DeclaringType;
            beforeActiveAimField = input.GetField("_beforeActiveAim", Any);
            fromLeanField = input.GetField("_leftShoulderFromLean", Any);
            beforeLeanField = input.GetField("_beforeLeanLeftShoulder", Any);
            return wrongTypes.Count > 0;
        }

        private static object TypeOf(object stance) => stance?.GetType().GetProperty("StanceType", Any)?.GetValue(stance, null);

        private static bool IsWrong(object stance)
        {
            object type = TypeOf(stance);
            return type != null && wrongTypes.Contains(type);
        }

        /// <summary>How much of the wrong stances' poses is still on the gun (0..1).</summary>
        private static float WrongWeight(object controller)
        {
            object poses = stanceStateField.GetValue(controller);
            float most = 0f;
            if (poses != null)
                foreach (object type in wrongTypes) most = Mathf.Max(most, (float)poseWeight.Invoke(poses, new[] { type }));
            return most;
        }

        /// <summary>The gun is in (or still leaving) a stance the right hand may not be used in.</summary>
        internal static bool RightNeedsIdle(Player.FirearmController fc)
        {
            if (fc == null || rightState != RightState.None) return false; // already lowered for this hand
            try
            {
                if (!BindRight()) return false;
                object c = Controller;
                if (c == null) return false;
                return wrongTypes.Contains(currentTypeProperty.GetValue(c, null)) || WrongWeight(c) > RightGone;
            }
            catch (Exception error)
            {
                RightFailed(error);
                return false;
            }
        }

        /// <summary>To idle first; then runs once the gun is there (the change, through its own prefix again).</summary>
        internal static void BeginRight(Player.FirearmController fc, Action then)
        {
            object c = Controller;
            HandDriver.Log($"[right hand] stance {currentTypeProperty.GetValue(c, null)}: idle first, the scope change waits");
            rightRestore = null;
            rightOwner = fc;
            rightReplay = then;
            rightStartedAt = Time.time;
            rightState = RightState.Lowering;
            PutWrongAway(inputHandlerField.GetValue(c));
        }

        /// <summary>Aiming ends for the right hand: a wrong stance that waited behind the aiming is put away before it can come in.</summary>
        internal static void RightLeavesAim(Player.FirearmController fc)
        {
            if (fc == null || rightState != RightState.None) return;
            try
            {
                if (BindRight() && Controller != null) BeginRight(fc, null);
            }
            catch (Exception error)
            {
                RightFailed(error);
            }
        }

        /// <summary>Trigger pulled while the gun was still going to idle for a scope change: that change is forgotten.</summary>
        internal static bool CancelRightReplay()
        {
            if (rightState != RightState.Lowering) return false;
            rightReplay = null;
            rightState = RightState.Held; // the stance from before is put back (or dropped) as after any move
            rightBusyAt = Time.time;
            return true;
        }

        private static bool putAway; // the lock lets this one change through

        /// <summary>A wrong stance chosen now: taken off and kept for afterwards.</summary>
        private static void PutWrongAway(object handler)
        {
            object chosen = handler != null ? chosenField.GetValue(handler) : null;
            if (chosen == null || !IsWrong(chosen)) return;
            rightRestore = chosen;
            setChosen.Invoke(handler, new object[] { null });
            putAway = wrongTypes.Contains(currentTypeProperty.GetValue(Controller, null)); // it is on already (it came in while the hand went home, and now that hand goes again)
            try { reconcile.Invoke(handler, null); }
            finally { putAway = false; }
            HandDriver.Log($"[right hand] stance {TypeOf(chosen)} put away until the gun eases off");
        }

        /// <summary>Every frame (Tick).</summary>
        private static void TickRight()
        {
            try
            {
                if (rightState == RightState.None)
                {
                    // A move that began in a right stance or while aiming: from now on no wrong stance may come in.
                    if (!HandDriver.RightHandOut || HandDriver.GunEasesOff || !BindRight()) return;
                    rightRestore = null;
                    rightReplay = null;
                    rightState = RightState.Held;
                    rightOwner = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.MainPlayer?.HandsController as Player.FirearmController : null;
                    rightBusyAt = Time.time;
                }
                object c = Controller;
                Player main = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.MainPlayer : null;
                if (c == null || main == null || rightOwner == null || !GameObj.Same(main.HandsController, rightOwner))
                {
                    if (rightRestore != null) HandDriver.Log("[right hand] weapon changed: the stance from before is not coming back");
                    ClearRight();
                    return;
                }
                object handler = inputHandlerField.GetValue(c);
                PutWrongAway(handler);

                if (rightState == RightState.Lowering)
                {
                    float left = WrongWeight(c), took = Time.time - rightStartedAt;
                    if (left > RightGone && took < LowerTimeout) return;
                    HandDriver.Log($"[right hand] idle after {took:0.00} s" + (left > RightGone ? $" (gave up waiting, {left:0.00} of the stance left)" : "") + ", going on");
                    rightState = RightState.Held;
                    rightBusyAt = Time.time;
                    Action next = rightReplay;
                    rightReplay = null;
                    next?.Invoke();
                    return;
                }

                if (HandDriver.RightHandOut) rightWorked = true;
                if (HandDriver.RightHandBusy) rightBusyAt = Time.time;
                if (Time.time - rightBusyAt < (rightWorked ? HandBackGap : RightRestoreAfter)) return;
                PutBack(handler);
                ClearRight();
            }
            catch (Exception error)
            {
                RightFailed(error);
            }
        }

        /// <summary>Your gun fires now (TickRightFire, every frame it does).</summary>
        internal static void RightFired(bool aiming)
        {
            if (rightState != RightState.None && !aiming) rightFiredHip = true;
        }

        /// <summary>
        /// Stance Overhaul drops High / Low Ready and Patrol when you shoot from the hip (not while aiming), so such a stance
        /// does not come back either, unless Stance Overhaul Expansion's "Keep Stance While Hip Firing" is on.
        /// </summary>
        private static bool FiringDropped(object stance)
        {
            if (!rightFiredHip || !true.Equals(stance.GetType().GetProperty("BlocksFiring", Any)?.GetValue(stance, null))) return false;
            if (!expansionSought) FindExpansion();
            if (keepsStance != null && true.Equals(keepsStance.BoxedValue) && (expansionOn == null || true.Equals(expansionOn.BoxedValue))) return false;
            return true;
        }

        private static bool expansionSought;
        private static BepInEx.Configuration.ConfigEntryBase expansionOn, keepsStance;

        /// <summary>Once in a game: that mod's two settings, if it is installed.</summary>
        private static void FindExpansion()
        {
            expansionSought = true;
            BepInEx.Configuration.ConfigFile config = BepInEx.Unity.IL2CPP.IL2CPPChainloader.Instance.Plugins.TryGetValue("local.spt.stanceoverhaulexpansion", out BepInEx.PluginInfo info) &&
                    info.Instance is BepInEx.Unity.IL2CPP.BasePlugin more ? more.Config : null;
            if (config == null) return;
            foreach (BepInEx.Configuration.ConfigDefinition key in config.Keys)
            {
                if (key.Key == "Enable Expansion") expansionOn = config[key];
                else if (key.Key == "Keep Stance While Hip Firing") keepsStance = config[key];
            }
        }

        private static void PutBack(object handler)
        {
            if (rightRestore == null || handler == null) return;
            if (FiringDropped(rightRestore))
            {
                HandDriver.Log($"[right hand] you shot from the hip: stance {TypeOf(rightRestore)} dropped, as Stance Overhaul does");
                return;
            }
            object now = chosenField.GetValue(handler);
            if (now == null)
            {
                // While aiming Stance Overhaul keeps it waiting and brings it in after, as it does for its own stances.
                setChosen.Invoke(handler, new[] { rightRestore });
                reconcile.Invoke(handler, null);
                HandDriver.Log($"[right hand] stance {TypeOf(rightRestore)} back, {Time.time - rightBusyAt:0.00} s after the gun began to ease off");
                return;
            }
            // Active Aim held / a full left lean began meanwhile: the old stance is what they go back to when they end.
            if (Equals(TypeOf(now)?.ToString(), "ActiveAiming") && beforeActiveAimField != null)
            {
                if (beforeActiveAimField.GetValue(handler) == null) beforeActiveAimField.SetValue(handler, rightRestore);
                HandDriver.Log($"[right hand] Active Aim is on: {TypeOf(rightRestore)} comes back after it");
            }
            else if (fromLeanField != null && beforeLeanField != null && true.Equals(fromLeanField.GetValue(handler)))
            {
                if (beforeLeanField.GetValue(handler) == null) beforeLeanField.SetValue(handler, rightRestore);
                HandDriver.Log($"[right hand] leaning left: {TypeOf(rightRestore)} comes back after it");
            }
            else HandDriver.Log($"[right hand] the player chose {TypeOf(now)} meanwhile: {TypeOf(rightRestore)} not put back");
        }

        // ---------------------------------------------------------------- gun in the shoulder: no change of stance (src/StanceLock.cs)

        private static readonly ErrorGate keepErrors = new ErrorGate("keeping the Stance Overhaul stance");
        private static bool heldBack; // a change was kept back since the lock began

        /// <summary>The player asked for another stance (or to leave this one) since the lock began.</summary>
        internal static bool StanceAsked { get; private set; }

        /// <summary>Plugin.Start: Reconcile() is the only place where Stance Overhaul really changes the stance; what is chosen is noted before it. Null = no Stance Overhaul.</summary>
        internal static MethodInfo LockPoint => Bind() ? reconcile : null;

        /// <summary>Its prefix: false = not now.</summary>
        internal static bool MayChange(object handler)
        {
            if (keepErrors.Off || putAway || !HandDriver.GunLocked) return true;
            try
            {
                heldBack = true;
                object chosen = chosenField.GetValue(handler), now = currentTypeProperty.GetValue(Controller, null);
                string other = chosen != null ? (Equals(TypeOf(chosen), now) ? null : TypeOf(chosen)?.ToString()) :
                    now != null && Array.IndexOf(Leaving, now.ToString()) >= 0 ? "out of " + now : null;
                if (other != null && !StanceAsked) HandDriver.Log($"[stance lock] stance {other}: waits until the gun is free");
                if (other != null) StanceAsked = true;
                return false;
            }
            catch (Exception error)
            {
                keepErrors.Fault(error);
                return true;
            }
        }

        private static readonly string[] Leaving = { "ActiveAiming", "LeftShoulder" }; // the ones the right hand works in and a key ends

        /// <summary>The gun is free: what was chosen meanwhile comes in now. Returns a word for the log.</summary>
        internal static string LockEnded(bool sameGun)
        {
            bool asked = StanceAsked, held = heldBack;
            StanceAsked = heldBack = false;
            if (!held) return null;
            try
            {
                object handler = Handler;
                if (handler != null) reconcile.Invoke(handler, null);
            }
            catch (Exception error)
            {
                keepErrors.Fault(error);
            }
            return asked && sameGun ? "the other stance may come in" : null;
        }

        private static void ClearRight()
        {
            rightState = RightState.None;
            rightFiredHip = false;
            rightWorked = false;
            rightOwner = null;
            rightRestore = null;
            rightReplay = null;
        }

        private static void RightFailed(Exception error)
        {
            Plugin.Log.LogWarning(Plugin.LogTag + " [right hand] Stance Overhaul support stopped: " + error);
            ClearRight();
            rightBound = true;
            wrongTypes = new List<object>(); // off from now on
        }
    }
}
