using System;
using System.Reflection;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// Stance Overhaul (Realism, spt-stance-overhaul.dll) support, by reflection so the mod also runs without it.
    /// Short Stock while not aiming: a magnification change first lowers the gun to idle (the stance's own
    /// animation), then the change happens (with the hand), then Short Stock comes back. Zoom input while the
    /// stance animation plays is ignored and not replayed. With the toggle off, magnification simply cannot be
    /// changed in that stance.
    /// Uses the same calls Stance Overhaul's own input handler uses: SetChosen(stance) + Reconcile().
    /// </summary>
    internal static partial class StanceSupport
    {
        private enum State { None, Lowering, Lowered }

        private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        private const float LowerTimeout = 3f;
        private const float StanceBackAfter = 0.3f; // s after the last zoom input when no hand went out (scrolling goes on)
        private const float HandBackGap = 0.02f;    // s after the hand is back: at once, only bridging a frame between two moves

        private static bool bound, available;
        private static FieldInfo controllerField, inputHandlerField, stanceStateField, chosenField;
        private static PropertyInfo shortStockProperty, currentTypeProperty, patrolProperty;
        private static MethodInfo setChosen, reconcile, poseWeight;
        private static object shortStockType, patrolType;

        // Why the stance was changed: Short Stock lowered to idle, or Patrol stance for a gun pushed back by a wall
        // (WallGuard; afterwards the stance chosen before comes back).
        private enum Purpose { ShortStock, Wall }
        private static Purpose purpose;
        private static object wallChosen, wallRestore;
        private static bool wallRoomTrusted;
        private static float loweredAt;

        private static State state;
        private static float startedAt, lastActivity;
        private static bool handWorked; // the hand has been out since the gun was lowered (0.9.137: then no pause at its end)
        private static Action replay;
        private static Player.FirearmController owner;

        /// <summary>The gun is being lowered out of Short Stock: zoom input is ignored.</summary>
        internal static bool Lowering => state == State.Lowering || RightLowering || HandDriver.LeavingAim;

        private static bool Bind()
        {
            if (bound) return available;
            bound = true;
            try
            {
                Type plugin = null;
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    plugin = assembly.GetType("StanceOverhaul.Plugin", false);
                    if (plugin == null) continue;
                    Type controller = assembly.GetType("StanceOverhaul.Controllers.StanceController", true);
                    Type input = assembly.GetType("StanceOverhaul.SubSystem.StanceInput.StanceInputHandler", true);
                    Type stanceState = assembly.GetType("StanceOverhaul.State.StanceState", true);
                    Type stance = assembly.GetType("StanceOverhaul.Stances.IStance", true);
                    Type stanceType = assembly.GetType("StanceOverhaul.Enums.EStanceType", true);
                    controllerField = plugin.GetField("StanceControllerInstance", Any);
                    inputHandlerField = controller.GetField("_inputHandler", Any);
                    stanceStateField = controller.GetField("_stanceState", Any);
                    shortStockProperty = controller.GetProperty("ShortStock", Any);
                    currentTypeProperty = controller.GetProperty("CurrentStanceType", Any);
                    chosenField = input.GetField("_chosen", Any);
                    setChosen = input.GetMethod("SetChosen", Any, null, new[] { stance }, null);
                    reconcile = input.GetMethod("Reconcile", Any, null, Type.EmptyTypes, null);
                    poseWeight = stanceState.GetMethod("GetPoseWeight", Any, null, new[] { stanceType }, null);
                    shortStockType = Enum.Parse(stanceType, "ShortStock");
                    patrolProperty = controller.GetProperty("PatrolStance", Any); // optional: wall support only
                    try { patrolType = Enum.Parse(stanceType, "PatrolStance"); } catch (Exception) { patrolType = null; }
                    break;
                }
                if (plugin == null)
                {
                    HandDriver.Log("Stance Overhaul not installed: stance support off");
                    return available = false;
                }
                available = controllerField != null && inputHandlerField != null && stanceStateField != null && shortStockProperty != null &&
                            currentTypeProperty != null && chosenField != null && setChosen != null && reconcile != null && poseWeight != null;
                if (!available) Plugin.Log.LogWarning(Plugin.LogTag + " Stance Overhaul found but its stance controls changed: stance support off");
                else HandDriver.Log("Stance Overhaul found: Short Stock support on");
            }
            catch (Exception error)
            {
                Plugin.Log.LogWarning(Plugin.LogTag + " Stance Overhaul support off: " + error.Message);
                available = false;
            }
            return available;
        }

        private static object Controller => controllerField.GetValue(null);

        private static object Handler
        {
            get
            {
                object c = Controller;
                return c != null ? inputHandlerField.GetValue(c) : null;
            }
        }

        /// <summary>Short Stock is the stance (active or coming in) and the player is not aiming.</summary>
        internal static bool InShortStockHip(Player.FirearmController fc)
        {
            if (fc == null || fc.IsAiming || !Bind()) return false;
            try
            {
                object c = Controller;
                if (c == null) return false;
                object type = currentTypeProperty.GetValue(c, null);
                return type != null && type.Equals(shortStockType);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Short Stock is the stance (active or coming in), aiming or not.</summary>
        internal static bool InShortStock(Player.FirearmController fc)
        {
            if (fc == null || !Bind()) return false;
            try
            {
                object c = Controller;
                object type = c != null ? currentTypeProperty.GetValue(c, null) : null;
                return type != null && type.Equals(shortStockType);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Patrol stance is in (or coming in) because of a wall: the hand may stay on the scope.</summary>
        internal static bool WallHolding => state != State.None && purpose == Purpose.Wall;

        /// <summary>A wall's Patrol stance ends now: the stance chosen before comes back (the gun against the body).</summary>
        internal static void EndWallNow()
        {
            if (!WallHolding) return;
            try
            {
                object handler = Handler;
                if (handler != null && ReferenceEquals(chosenField.GetValue(handler), wallChosen))
                {
                    setChosen.Invoke(handler, new[] { wallRestore });
                    reconcile.Invoke(handler, null);
                    HandDriver.Log("wall: the stance from before is back (gun against the body)");
                }
            }
            catch (Exception error)
            {
                Plugin.Log.LogWarning(Plugin.LogTag + " Stance Overhaul support: stance not put back: " + error.Message);
            }
            state = State.None;
            replay = null;
            owner = null;
            wallChosen = wallRestore = null;
        }

        /// <summary>Stance Overhaul is here and has a Patrol stance (wall support).</summary>
        // Right hand: Patrol is not one of its stances, so by a wall it is refused as without Stance Overhaul.
        internal static bool CanPatrol => Settings.HandToUse != HandSide.Right && Bind() && patrolProperty != null && patrolType != null && state == State.None;

        /// <summary>
        /// Gun pushed back by a wall (WallGuard): Patrol stance, where Stance Overhaul clears the push; once it is in,
        /// then runs (the change, through the wall check again); after the change the stance chosen before comes back.
        /// </summary>
        internal static void BeginPatrol(Player.FirearmController fc, Action then)
        {
            object controller = Controller;
            object handler = Handler;
            object patrol = controller != null ? patrolProperty.GetValue(controller, null) : null;
            if (handler == null || patrol == null)
            {
                then?.Invoke();
                return;
            }
            wallRestore = chosenField.GetValue(handler);
            wallChosen = patrol;
            // The eye-line estimate is trusted for "room again" only if it, too, sees no room now (else it would end
            // Patrol at once and the wall would bring it back: back and forth).
            WallGuard.KeepLine(HandDriver.HandsOwnerOf(fc), fc); // the gun is still raised: copy the game's wall line
            wallRoomTrusted = !WallGuard.RoomAgain(HandDriver.HandsOwnerOf(fc), fc, out float estimate);
            if (!wallRoomTrusted) HandDriver.Log($"wall: the measure sees room ({estimate * 1000f:0} mm): Patrol ends only once the hand has let go");
            setChosen.Invoke(handler, new[] { patrol });
            reconcile.Invoke(handler, null);
            purpose = Purpose.Wall;
            state = State.Lowering;
            startedAt = Time.time;
            replay = then;
            owner = fc;
            HandDriver.Log("wall: Patrol stance before the scope / sight change");
        }

        /// <summary>Lower the gun to idle; once Stance Overhaul's animation is done, replay runs (the zoom change).</summary>
        internal static void BeginLowering(Player.FirearmController fc, Action then)
        {
            object handler = Handler;
            if (handler == null)
            {
                then?.Invoke();
                return;
            }
            setChosen.Invoke(handler, new object[] { null });
            reconcile.Invoke(handler, null);
            purpose = Purpose.ShortStock;
            state = State.Lowering;
            startedAt = Time.time;
            replay = then;
            owner = fc;
            HandDriver.Log("Short Stock: lowering to idle before the magnification change");
        }

        /// <summary>The gun is lowered out of Short Stock for a zoom change: the hand lets go right after the scroll.</summary>
        internal static bool Lowered => state == State.Lowered || state == State.Lowering;

        /// <summary>Any zoom activity (input, the hand moving) keeps Short Stock away a little longer.</summary>
        internal static void Touch()
        {
            if (state == State.Lowered) lastActivity = Time.time;
        }

        /// <summary>Plugin.Update: wait for the stance animation, then bring Short Stock back after the zoom change.</summary>
        internal static void Tick()
        {
            TickRight();
            if (state == State.None) return;
            try
            {
                object controller = Controller;
                Player main = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.MainPlayer : null;
                if (controller == null || main == null || owner == null || !ReferenceEquals(main.HandsController, owner))
                {
                    Cancel("weapon changed");
                    return;
                }
                object handler = inputHandlerField.GetValue(controller);
                if (state == State.Lowering)
                {
                    object stanceState = stanceStateField.GetValue(controller);
                    if (purpose == Purpose.Wall)
                    {
                        // Wait for Patrol stance to be in (the wall push is cleared there).
                        float patrolWeight = stanceState != null ? (float)poseWeight.Invoke(stanceState, new[] { patrolType }) : 1f;
                        if (patrolWeight < 0.95f && Time.time - startedAt < LowerTimeout) return;
                    }
                    else
                    {
                        float weight = stanceState != null ? (float)poseWeight.Invoke(stanceState, new[] { shortStockType }) : 0f;
                        if (weight > 0.001f && Time.time - startedAt < LowerTimeout) return;
                    }
                    state = State.Lowered;
                    handWorked = false;
                    lastActivity = loweredAt = Time.time;
                    Action next = replay;
                    replay = null;
                    HandDriver.Log(purpose == Purpose.Wall ? "wall: Patrol stance in, changing the scope / sight" : "Short Stock: lowered, changing magnification");
                    next?.Invoke();
                    return;
                }

                // Lowered: the player picking a stance themself ends our job.
                object chosenNow = handler != null ? chosenField.GetValue(handler) : null;
                if (handler == null || (purpose == Purpose.Wall ? !ReferenceEquals(chosenNow, wallChosen) : chosenNow != null))
                {
                    Cancel("player chose a stance");
                    return;
                }
                // Wall: room again (eye-line estimate, Patrol clears the game's own depth) ends it even with the hand still out.
                bool room = purpose == Purpose.Wall && wallRoomTrusted && Time.time - loweredAt > 0.5f && WallGuard.RoomAgain(main, owner, out _);
                if (purpose == Purpose.Wall && !room) WallGuard.LogPatrol(main, owner); // Debug Log timeline
                if (HandDriver.Busy) handWorked = true;
                if (HandDriver.Busy && !room) lastActivity = Time.time;
                if (Time.time - lastActivity < (handWorked ? HandBackGap : StanceBackAfter) && !room) return; // the hand itself lets go right after the scroll here (Busy above)
                if (purpose == Purpose.Wall)
                {
                    if (room) HandDriver.Log("wall: room again: " + WallGuard.Describe(main, owner));
                    // The stance from before comes back (none chosen = Stance Overhaul's default).
                    setChosen.Invoke(handler, new[] { wallRestore });
                    reconcile.Invoke(handler, null);
                    HandDriver.Log($"wall: the stance from before is back {Time.time - lastActivity:0.00} s after the scope / sight change");
                    state = State.None;
                    owner = null;
                    wallChosen = wallRestore = null;
                    return;
                }
                object shortStock = shortStockProperty.GetValue(controller, null);
                if (shortStock != null)
                {
                    // While aiming Stance Overhaul keeps it waiting and brings it back after, as it does for its own stances.
                    setChosen.Invoke(handler, new[] { shortStock });
                    reconcile.Invoke(handler, null);
                    HandDriver.Log($"Short Stock: back {Time.time - lastActivity:0.00} s after the magnification change");
                }
                state = State.None;
                owner = null;
            }
            catch (Exception error)
            {
                Plugin.Log.LogWarning(Plugin.LogTag + " Stance Overhaul support stopped: " + error.Message);
                Cancel(null);
                available = false;
            }
        }

        private static void Cancel(string why)
        {
            if (why != null && state != State.None)
                HandDriver.Log((purpose == Purpose.Wall ? "wall: the stance from before is not coming back (" : "Short Stock: not coming back (") + why + ")");
            state = State.None;
            replay = null;
            owner = null;
            wallChosen = wallRestore = null;
        }
    }
}
