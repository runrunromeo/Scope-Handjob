using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.CameraControl;
using HarmonyLib;
using RootMotion.FinalIK;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// Moves the main player's hand to the scope, holds magnification changes until it arrives,
    /// then brings the hand back. The grip (where the palm goes, how the fingers close on the part) comes from
    /// the pose saved for that scope part (PoseBuilder). The left hand uses EFT's own left-hand interaction
    /// target (doors use it too). Fingers are posed through EFT's HandPoser with a bone copy (HandRig).
    /// </summary>
    internal static partial class HandDriver
    {
        private enum Phase { Idle, Planning, Reach, Hold, Act, Return } // Planning: only the pose-making build's grip search

        private static readonly AccessTools.FieldRef<Player, Transform[]> Markers =
            AccessTools.FieldRefAccess<Player, Transform[]>("_markers");
        private static readonly AccessTools.FieldRef<Player, Transform[]> IkTargets =
            AccessTools.FieldRefAccess<Player, Transform[]>("_ikTargets");
        private static readonly AccessTools.FieldRef<Player, Transform[]> GripReferences =
            AccessTools.FieldRefAccess<Player, Transform[]>("_gripReferences");
        private static readonly AccessTools.FieldRef<Player, LimbIK[]> Limbs =
            AccessTools.FieldRefAccess<Player, LimbIK[]>("_limbs");
        private static readonly AccessTools.FieldRef<Player, GripPose> LeftTarget =
            AccessTools.FieldRefAccess<Player, GripPose>("LeftHandInteractionTarget");
        private static readonly AccessTools.FieldRef<Player, Player.BetterValueBlender> ThirdIkWeight =
            AccessTools.FieldRefAccess<Player, Player.BetterValueBlender>("ThirdIkWeight");
        private static readonly AccessTools.FieldRef<Player.ItemHandsController, Player> HandsOwner =
            AccessTools.FieldRefAccess<Player.ItemHandsController, Player>("_player");
        private static readonly AccessTools.FieldRef<Player.FirearmController, EFT.Firearms> FirearmsOf =
            AccessTools.FieldRefAccess<Player.FirearmController, EFT.Firearms>("Firearms");

        internal static Player HandsOwnerOf(Player.ItemHandsController hands) => hands != null ? HandsOwner(hands) : null;

        private enum WallGate { Go, Refuse, Wait }
        private static bool wallRetry; // the change is coming back after Patrol stance: still unable to aim = refused

        /// <summary>
        /// Gun pushed back by a wall (F12 Gun Against Wall Blocks Sight Use; see WallGuard): Go, Refuse, or Wait (Stance
        /// Overhaul's Patrol stance is coming in; replay then brings the change back, through this check again).
        /// The hand already out (not Idle): only "against the body" refuses.
        /// </summary>
        private static float wallLogAt = -10f;
        private static WallGuard.State wallLogState;

        /// <summary>A refusal line at most once a second for the same state (a scroll sends many ticks).</summary>
        private static void WallLog(WallGuard.State state, string text)
        {
            if (state == wallLogState && Time.time - wallLogAt < 1f) return;
            wallLogState = state;
            wallLogAt = Time.time;
            Log(text);
        }

        /// <param name="onlyWhileAiming">This input's "Only While Aiming" setting is on (wheel or mode key).</param>
        private static WallGate GateWall(Player.FirearmController fc, Action replay, bool onlyWhileAiming)
        {
            if (fc != null && MountFirst(fc)) // a heavy gun, F12 Mounted Only (src/HeavyGun.cs)
            {
                wallRetry = false;
                WallLog(WallGuard.State.Clear, "heavy gun not mounted, Heavy Guns Animation = Mounted Only: scope / sight use refused");
                Notices.MountRefused();
                return WallGate.Refuse;
            }
            if (!Settings.WallBlocksSights.Value || fc == null) return WallGate.Go;
            WallGuard.State state = WallGuard.Check(fc, out string detail);
            if (state == WallGuard.State.Clear)
            {
                wallRetry = false;
                return WallGate.Go;
            }
            if (state == WallGuard.State.AgainstBody)
            {
                wallRetry = false;
                WallLog(state, "gun against the body (wall): scope / sight use refused" + detail);
                Notices.WallRefused(); return WallGate.Refuse;
            }
            // Only While Aiming (user 2026-12-06, "A"): too close to aim = not aiming, so no Patrol stance for it (its change
            // would be dropped by that same setting once out of aim): refused, and a hand on the scope goes back.
            if (onlyWhileAiming)
            {
                wallRetry = false;
                WallLog(state, "gun too close to the wall to aim, Only While Aiming on: scope / sight use refused" + detail);
                Notices.WallRefused(); return WallGate.Refuse;
            }
            if (phase != Phase.Idle)
            {
                // The hand already out (user 2026-12-06): Patrol stance holds it there (Stance Overhaul), or WallSendsHome
                // takes it back to the handguard and nothing more goes through.
                if (StanceSupport.WallHolding || (StanceSupport.CanPatrol && !StanceSupport.InShortStock(fc))) return WallGate.Go;
                WallLog(state, "gun too close to the wall to aim, hand going back: scope / sight use refused" + detail);
                Notices.WallRefused(); return WallGate.Refuse;
            }
            if (wallRetry)
            {
                wallRetry = false;
                WallLog(state, "gun still too close to the wall to aim after Patrol stance: refused" + detail);
                Notices.WallRefused(); return WallGate.Refuse;
            }
            if (!StanceSupport.CanPatrol)
            {
                WallLog(state, "gun too close to the wall to aim: scope / sight use refused" + detail);
                Notices.WallRefused(); return WallGate.Refuse;
            }
            if (StanceSupport.InShortStock(fc))
            {
                WallLog(state, "gun too close to the wall to aim, already in Short Stock: refused" + detail);
                Notices.WallRefused(); return WallGate.Refuse;
            }
            Log("gun too close to the wall to aim: Patrol stance first" + detail);
            StanceSupport.BeginPatrol(fc, () =>
            {
                wallRetry = true;
                replay();
            });
            return WallGate.Wait;
        }

        /// <summary>
        /// ShouldStop, the hand out (user 2026-12-06): the gun pushed back by a wall so far it cannot aim. Without Stance
        /// Overhaul (or in Short Stock), or the gun against the body: the hand goes straight back to the handguard (and
        /// GateWall refuses scope use). With Stance Overhaul: the hand stays, Patrol stance comes in, and the stance from
        /// before comes back once the hand has let go or there is room again (StanceSupport.Tick).
        /// </summary>
        private static bool WallSendsHome(Player p)
        {
            if (!Settings.WallBlocksSights.Value || controller == null || phase == Phase.Return) return false;
            if (StanceSupport.WallHolding)
            {
                // User 2026-12-06: held in Patrol, the room shrinks until the gun would be against the body: the hand lets
                // go and the stance from before comes back, so the game's own against-the-body pose plays.
                if (!WallGuard.AgainstBodyByEye(p, controller, out float depth)) return false;
                Log($"in Patrol for the wall, the gun would now be against the body (Patrol measure {depth * 1000f:0} mm): " +
                    "the hand goes back, the stance from before comes back");
                StanceSupport.EndWallNow();
                Notices.WallRefused();
                return true;
            }
            WallGuard.State state = WallGuard.Check(controller, out string detail);
            if (state == WallGuard.State.Clear) return false;
            // Only While Aiming for this move's input (mode key or wheel): no Patrol, the hand goes back (user 2026-12-06, "A").
            bool onlyAiming = keyMove ? Settings.ModeKeyOnlyAiming.Value : Settings.WheelOnlyAiming.Value;
            if (state == WallGuard.State.NoAds && !onlyAiming && StanceSupport.CanPatrol && !StanceSupport.InShortStock(controller))
            {
                WallGuard.RoomAgain(p, controller, out float estimate);
                Log($"gun pushed too far to aim with the hand on the scope: Patrol stance until the hand lets go or there is room " +
                    $"again{detail}; Patrol measure {estimate * 1000f:0} mm");
                StanceSupport.BeginPatrol(controller, null);
                return false;
            }
            Log((state == WallGuard.State.AgainstBody ? "gun against the body (wall)" : "gun too close to the wall to aim") +
                ": the hand goes back to the handguard" + (onlyAiming && state == WallGuard.State.NoAds ? " (Only While Aiming on)" : "") + detail);
            Notices.WallRefused();
            return true;
        }

        /// <summary>True while this mod replays a held mode change, so the patch lets it through.</summary>
        internal static bool Replaying;

        // Stance Overhaul pistol Patrol stance holds the left hand off the gun with its own target (user 2026-11-25: the
        // hand should reach from there). We borrow it for the move: the path starts and ends at that hand, then it gets
        // the target back. Doors and other users of the left hand are still left alone.
        private const string StancePatrolHand = "ProceduralLeftHandTarget";
        private static GripPose borrowedHand;

        private static bool Borrowable(GripPose g) => g != null && g.name == StancePatrolHand;

        private static Phase phase = Phase.Idle;
        private static Player player;
        private static Player.FirearmController controller;
        private static ScopeTarget target;
        private static HandSide side;
        private static HandRig rig;
        private static GripPlan plan;
        private static PoseFrame poseFrame;    // the part's own directions in this move
        private static bool editing => false; // the pose editor is only in the pose-making build
        private static bool leverReverse;      // lever is at the other position than the one its pose was made on
        // Lever / dial with 3+ positions (Walther MRS, BOSS Xe): the position it is at (Levers index), where the hand's
        // turn about the lever's pivot starts this press (degrees from the pose) and how far it pushes (signed: the way the
        // lever really goes this press, at most Lever Twist and never past the lever's own step). The hand does NOT follow
        // the lever all the way: it pushes from the posed spot and comes back to it, so it cannot drift into the scope.
        private static int leverAt;
        private static float leverStart, leverPeak;

        private static bool SteppedLever => plan != null && plan.LeverPush && plan.LeverAngles != null && plan.LeverAngles.Length >= 3;

        /// <summary>Lever with 3+ positions: this press goes from position `at` to the next one (wrapping to the first);
        /// the hand starts at `from` degrees.</summary>
        private static void AimLever(int at, float from)
        {
            int n = plan.LeverAngles.Length;
            leverAt = ((at % n) + n) % n;
            leverStart = from;
            // The short way round: the lever just jumps between positions, so the nearer way is the one it seems to go
            // (BOSS Xe dial: last press 109 / 0 / -140 / -104 -> back to 109 is -147, not +213 the other way).
            float step = Mathf.DeltaAngle(plan.LeverAngles[leverAt], plan.LeverAngles[(leverAt + 1) % n]);
            leverPeak = Mathf.Sign(step) * Mathf.Min(Mathf.Abs(plan.LeverAngle), Mathf.Abs(step));
        }

        /// <summary>Stepped lever: the hand's turn at press progress p, out to the peak at 0.5 (the mode changes there), then
        /// back to the posed spot, so every press is a separate push like a button tap.</summary>
        private static float SteppedLeverAngle(float p)
        {
            p = Mathf.Clamp01(p);
            return p < 0.5f
                ? Mathf.Lerp(leverStart, leverPeak, Ease(p / 0.5f))
                : Mathf.Lerp(leverPeak, 0f, Ease((p - 0.5f) / 0.5f));
        }

        /// <summary>
        /// Button twist that springs back (SUSAT, user 2026-11-25): each press the hand pushes out ButtonTwist degrees and
        /// comes back to the posed spot, like a Walther MRS lever press. One way from the first mode, the other way from the
        /// next (leverReverse). Uses the stepped lever's out-and-back curve (leverStart / leverPeak).
        /// </summary>
        private static bool SpringTwist => plan != null && plan.Twists && plan.TwistBack && target != null && target.Kind == PartKind.Button;

        private static void AimTwist(float from)
        {
            leverStart = from;
            leverPeak = leverReverse ? -plan.ButtonTwist : plan.ButtonTwist;
        }

        private static void SetupLeverSteps(ScopeTarget t)
        {
            if (plan != null && plan.ThumbSwipe && t.Kind == PartKind.Button)
            {
                SetupThumbPush(); // the thumb alone, across the sight (src/ThumbLever.cs)
                if (ThumbPushes) return;
            }
            if (SpringTwist)
            {
                AimTwist(0f);
                return;
            }
            if (plan == null || plan.LeverAngles == null || plan.LeverAngles.Length < 3 || t.Kind != PartKind.Lever) return;
            AimLever(Mathf.Clamp(t.ModeIndex, 0, plan.LeverAngles.Length - 1), 0f);
            SetupThumbPush(); // small notches side by side (Walther MRS): the thumb pushes the lever itself (src/ThumbLever.cs)
        }

        // Stance Overhaul: the scroll that asked for a change, replayed once the gun is out of Short Stock
        private static ScopeZoomHandler replayHandler;
        private static float replayZoom;
        private static float weight;          // 0 = normal grip, 1 = on the scope
        private static float lastStepTime;
        private static bool gunTookHand;      // the game's own left-hand action began mid-move: quick return, no more presses
        private const float QuickReturnTime = 0.15f;
        private static float holdTimer;
        private static float actProgress;     // lever / magnifier: 0..1
        private static bool waitForHand;
        // Going home (1.2.1, a player report 2026-11-28: the hand cut through the gun coming back from a turned knob or a
        // thrown lever / flipped magnifier; the way there was fine). The hand's turn on the part is eased back to the one it
        // arrived at while it lifts off, so the rest of the way is the path it came in on. unwind: 0 = as turned, 1 = back.
        private static bool unwindArmed, captureUnwind;
        private static float unwindAngle, unwind;

        // Variable zoom
        private static ScopeZoomHandler zoomHandler;
        private static float pendingZoom;
        private static bool releaseZoom;
        private static bool knobGrabbed;
        private static Quaternion knobGrabLocal;
        private static float knobTwist;

        // Mode change
        private static ScopeState[] pendingStates;
        private static bool modeDone;
        private static bool lensDarkens;      // this lever press changes magnification: the scope picture darkens / blurs (LensDarken)

        // Thumb-only / index-only flip (a thumb flicking a cover open, an index finger beckoning it shut): which finger,
        // and how far along the flip its tip is carried this frame (relative to the posed spot), applied after the hand is placed
        private static FlipMover fingerTurning;
        private static float fingerFlip;
        private const float IndexCurlMin = -10f, IndexCurlMax = 45f; // HandRig.IndexBeckon a: Tip Bend - a, Base Up / Down - 2a

        // Flip magnifier visual swing
        private static bool swinging;
        private static Transform[] swingPieces;
        private static Vector3[] swingLocalPos, swingSpacePos;
        private static Quaternion[] swingLocalRot, swingSpaceRot;
        private static float swingStart;

        // Result for this frame
        private static Vector3 bonePosition;
        private static Quaternion boneRotation;

        // ---------------------------------------------------------------- requests

        /// <summary>ScopeZoomHandler.GetZoomInput postfix: returns the zoom input the game should use.</summary>
        internal static float FilterZoom(ScopeZoomHandler handler, float raw)
        {
            if (!Settings.Active) return raw;
            try
            {
                return FilterZoomCore(handler, raw);
            }
            catch (Exception error)
            {
                LetHandGo();
                zoomErrors.Fault(error);
                return raw; // the game's own zoom
            }
            finally
            {
                DropStartTicket(); // a waiting scroll whose turn came but did not start a move gives up its place
            }
        }

        private static float FilterZoomCore(ScopeZoomHandler handler, float raw)
        {
            DropStale();

            // Stance Overhaul Short Stock (not aiming): lower the gun first, the input waits for that.
            if (replayHandler == handler && phase == Phase.Idle && !Mathf.Approximately(replayZoom, 0f))
            {
                raw += replayZoom; // the scroll that asked for the change, now that the gun is lowered
                replayZoom = 0f;
                replayHandler = null;
            }
            // A scroll kept while the hand was busy (HandTurns): its turn has come.
            raw += TakeWaitingZoom(handler);
            // Option: the wheel only zooms while aiming (another mod may use the wheel from the hip).
            if (Settings.WheelOnlyAiming.Value && !Mathf.Approximately(raw, 0f) && !AimingNow()) return 0f;
            // Somebody else's scope (a bot's): not our business, and it must never wait for the hand.
            if (!Mathf.Approximately(raw, 0f) && NotOnYourGun(handler))
            {
                return raw;
            }
            if (!Mathf.Approximately(raw, 0f))
            {
                // Aiming through another sight (e.g. a backup red dot): zoom input is not for this scope.
                if (AimingThroughOtherSight(handler)) return 0f;
                // Hand not on the knob and the knob already at its end this way: nothing to turn, no hand.
                bool handOff = phase == Phase.Idle || (phase == Phase.Return && zoomHandler == handler);
                if (handOff && KnobAtEnd(handler, raw)) return raw;
            }
            if (StanceSupport.Lowering) return 0f; // stance animation playing: input ignored, not kept
            // Gun pushed back by a wall: refused, or Patrol stance first (Stance Overhaul).
            if (!Mathf.Approximately(raw, 0f) && TryGetMainController(out _, out Player.FirearmController wallGun))
            {
                float amount = raw;
                WallGate gate = GateWall(wallGun, () =>
                {
                    replayHandler = handler;
                    replayZoom = amount;
                }, Settings.WheelOnlyAiming.Value);
                if (gate != WallGate.Go) return 0f;
            }
            if (!Mathf.Approximately(raw, 0f) && phase == Phase.Idle && TryGetMainController(out _, out Player.FirearmController shortStockGun) &&
                !RightHandlesShortStock &&
                StanceSupport.InShortStockHip(shortStockGun))
            {
                if (!Settings.LowerShortStock.Value) return 0f; // toggle off: no magnification change in Short Stock
                float amount = raw;
                StanceSupport.BeginLowering(shortStockGun, () =>
                {
                    replayHandler = handler;
                    replayZoom = amount;
                });
                return 0f;
            }
            if (!Mathf.Approximately(raw, 0f)) StanceSupport.Touch();

            bool active = phase != Phase.Idle && zoomHandler == handler;

            if (!active)
            {
                if (Mathf.Approximately(raw, 0f)) return raw;
                if (!TryGetMainController(out Player p, out Player.FirearmController fc)) return raw;
                // The hand busy with another move: this scroll waits for it, never zooms without the hand.
                if (phase != Phase.Idle) return Settings.WaitForHand.Value ? WaitZoom(fc, handler, raw, $"busy with another move ({phase})") : raw;
                EFT.Firearms firearms = FirearmsOf(fc);
                SightModVisualControllers owner = ScopeTargets.OwnerOf(firearms, handler);
                if (owner == null || !Alive(p)) return raw;
                ScopeTarget t = ScopeTargets.ForKnob(handler, owner);
                if (t == null || !HasHandFor(t)) return raw; // no hand for this knob at all: the vanilla zoom
                if (!HandTurnNow(p, fc, out string why)) return Settings.WaitForHand.Value ? WaitZoom(fc, handler, raw, why) : raw;
                float scroll = raw;
                if (RightStanceFirst(fc, t, () => { replayHandler = handler; replayZoom = scroll; rightScrollAt = Time.time; })) return 0f;
                if (!Begin(p, fc, t)) return raw;
                TookHand("mouse wheel");
                wheelMove = true; // gun shake at the hand's four moments
                zoomHandler = handler;
                Log($"zoom input {raw:0.###} on {t.Name}: hand reaching");
            }
            else if (phase == Phase.Return && !Mathf.Approximately(raw, 0f))
            {
                // Someone waits for the hand: this scroll waits behind them instead of turning the hand back.
                if (!NobodyBehind() && Settings.WaitForHand.Value)
                    return TryGetMainController(out _, out Player.FirearmController gun) ? WaitZoom(gun, handler, raw, "others wait for the hand") : 0f;
                phase = Phase.Reach; // more scrolling while the hand leaves: go back, from where it is
                knobGrabbed = false;
                if (!strokes) knobTwist = 0f; // strokes: keep the twist the hand has, so it does not jump
            }
            // A scroll for the knob the hand is on (or going to): Hardcore Mode off, it starts holding the ring.
            if (!Mathf.Approximately(raw, 0f) && phase != Phase.Idle) OnScrollDuringMove(handler);

            if (phase == Phase.Reach)
            {
                if (!waitForHand || strokes) return raw; // strokes: the game keeps the target, the knob waits (AfterZoomStep)
                pendingZoom += raw;
                return 0f;
            }

            if (phase == Phase.Hold)
            {
                if (releaseZoom)
                {
                    raw += pendingZoom;
                    pendingZoom = 0f;
                    releaseZoom = false;
                }
                if (!Mathf.Approximately(raw, 0f)) holdTimer = 0f;
            }
            return raw;
        }

        /// <summary>
        /// The game lets the variable scope of EVERY gun in somebody's hands read your mouse wheel while they are not aiming,
        /// bots included (Firearms.UpdateModsVisualControllers / SetAiming). Such a scroll used to queue for the hand, so in a
        /// raid the hand let go of your ring again and again while you scrolled (player report 2026-12-27, 1.2.0 - 1.4.7).
        /// </summary>
        private static bool NotOnYourGun(ScopeZoomHandler handler) =>
            TryGetMainController(out _, out Player.FirearmController fc) && ScopeTargets.OwnerOf(FirearmsOf(fc), handler) == null;

        /// <summary>FirearmController.SetScopeMode prefix: false = held until the hand reaches the scope.</summary>
        internal static bool InterceptMode(Player.FirearmController fc, ScopeState[] states)
        {
            if (Replaying || !Settings.Active || states == null || states.Length == 0) return true;
            try
            {
                return InterceptModeCore(fc, states);
            }
            catch (Exception error)
            {
                LetHandGo();
                modeErrors.Fault(error);
                return true; // the game's own change
            }
        }

        private static bool InterceptModeCore(Player.FirearmController fc, ScopeState[] states)
        {
            Player p = HandsOwner(fc);
            if (p == null || !p.IsYourPlayer) return true;
            DropStale();

            // Option: the key only works while aiming. The mod's own replays (a press made while aiming) still go through.
            if (Settings.ModeKeyOnlyAiming.Value && ownCalls == 0 && !fc.IsAiming
                && !AimPutAway(fc)
                )
            {
                Log("mode key while not aiming: ignored (Zoom / Mode Key Only While Aiming)");
                return false;
            }

            // At most 4 presses a second: a faster press is dropped, so the hand can do every press that counts.
            if (PressTooSoon())
            {
                Log("mode key pressed again within 0.25 s: ignored");
                return false;
            }

            // The game counts sights by item data and can end up at another one than you aim through (WTT-Armory's Aimpoint CS).
            // From here on the request is for your sight; it goes through this prefix again, network copy included.
            ScopeState[] aimed = OntoAimedSight(fc, states);
            if (aimed != null) states = aimed;

            // The selected aim point belongs to no listed sight (MMGA's SkeetIR clip-on in front of a scope): the game asks
            // nobody to move on, yet still snaps every variable scope. That press is for the variable scope behind.
            ScopeState[] orphan = OrphanPress(fc, states) ?? CoverBehindSkeet(fc, states); // (a lens cover behind the SkeetIR: src/SkeetBehind.cs)
            if (orphan != null)
            {
                OwnSetScopeMode(fc, orphan);
                return false;
            }

            // From the hip the key is for the main sight: a canted sight selected for aiming, or a backup red dot while a
            // scope magnifies, hands the change to that one instead (through this prefix again, with the hand).
            if (!fc.IsAiming
                && !AimPutAway(fc)
                )
            {
                ScopeState[] redirected = RedirectFromHip(fc, states);
                if (redirected != null)
                {
                    if (redirected.Length == 0)
                    {
                        Log("mode key from the hip with a canted sight selected: no main sight to switch, ignored");
                        return false;
                    }
                    OwnSetScopeMode(fc, redirected);
                    return false;
                }
            }

            if (aimed != null)
            {
                OwnSetScopeMode(fc, aimed);
                return false;
            }

            // Nothing to switch (a one-mode sight): no press at all, not even the vanilla press animation.
            if (Settings.IgnoreEmptyModeKey.Value && !ChangesAnything(fc, states))
            {
                Log("mode key: this sight has nothing to switch, ignored");
                return false;
            }

            // Stance Overhaul Short Stock (not aiming): lower the gun first, then the mode change goes through again.
            if (StanceSupport.Lowering) return false; // stance animation playing: ignored, not kept
            // Gun pushed back by a wall: refused, or Patrol stance first (Stance Overhaul), then through this prefix again.
            ScopeState[] wallCopy = (ScopeState[])states.Clone();
            if (GateWall(fc, () =>
                {
                    Player owner = HandsOwner(fc);
                    if (owner != null && ReferenceEquals(owner.HandsController, fc)) OwnSetScopeMode(fc, wallCopy);
                }, Settings.ModeKeyOnlyAiming.Value) != WallGate.Go) return false;
            if (phase == Phase.Idle && StanceSupport.InShortStockHip(fc) && ChangesAnyZoom(fc, states)
                && !RightHandlesShortStock
                )
            {
                // Toggle off: no magnification change in Short Stock; a palette / reticle change goes through without the hand.
                if (!Settings.LowerShortStock.Value) return !ChangesAnyMagnification(fc, states);
                ScopeState[] copy = (ScopeState[])states.Clone();
                StanceSupport.BeginLowering(fc, () =>
                {
                    Player owner = HandsOwner(fc);
                    if (owner != null && ReferenceEquals(owner.HandsController, fc)) OwnSetScopeMode(fc, copy); // through this prefix again
                });
                return false;
            }
            StanceSupport.Touch();

            // Player's pose on this knob, hand on it or on its way: the jump becomes one quick twist.
            if (strokes && controller == fc && target != null && target.Kind == PartKind.Knob)
                return NobodyBehind() ? ModeKeyDuringStrokes(states) : WaitMode(fc, states, "others wait for the hand");

            // Mode key on the variable scope the hand already holds: act now (unless someone waits for the hand first).
            if (phase == Phase.Hold && target != null && target.Kind == PartKind.Knob && controller == fc)
            {
                if (!NobodyBehind()) return WaitMode(fc, states, "others wait for the hand");
                holdTimer = 0f;
                return true;
            }
            if (phase != Phase.Idle)
            {
                // Pressed again while the hand works a lever / button / magnifier on this gun: the hand does it next.
                if (controller == fc && target != null && target.Kind != PartKind.Knob && waitForHand && !aimFlipMove && NobodyBehind()) return QueuePress(fc, states);
                // Busy with another move (or someone waits for the hand first): this press waits its turn.
                if (Settings.WaitForHand.Value) return WaitMode(fc, states, $"busy with another move ({phase})");
                Log($"mode key while the hand is busy with another move ({phase}): vanilla (Wait For Hand off)");
                return true;
            }

            EFT.Firearms firearms = FirearmsOf(fc);
            foreach (ScopeState state in states)
            {
                SightModVisualControllers vc = ScopeTargets.ForSight(firearms, state.Id);
                if (vc == null || vc.SightMod == null) continue;
                ScopeZoomHandler zoom = ScopeTargets.ZoomOf(vc);
                if (!HandForMode(vc, state)) continue;
                if (!Alive(p)) return true;
                ScopeTarget t = ScopeTargets.ForMode(vc);
                if (t == null)
                {
                    Log($"mode change on {vc.name}: no knob / lever / magnifier found, vanilla");
                    return true;
                }
                if (!HasHandFor(t))
                {
                    Log($"mode change on {vc.name}: no pose for {t.Name}, vanilla");
                    return true;
                }
                if (!HandTurnNow(p, fc, out string why))
                {
                    // The hand is busy (another Handjob mod, a door, a reload...): wait for it, never switch without it.
                    if (Settings.WaitForHand.Value) return WaitMode(fc, states, why);
                    Log($"mode change on {vc.name}: no hand now, {why}; vanilla (Wait For Hand off)");
                    return true;
                }
                ScopeState[] rightCopy = (ScopeState[])states.Clone();
                if (RightStanceFirst(fc, t, () => OwnSetScopeMode(fc, rightCopy))) return false; // through this prefix again
                if (!Begin(p, fc, t)) return true;
                TookHand("mode key");

                zoomHandler = t.Kind == PartKind.Knob ? zoom : null;
                keyMove = true; // gun shake: hand leaves the handguard, presses, comes back
                if (strokes)
                {
                    Log($"mode change on {vc.name}: quick twist on {t.Name}");
                    return ModeKeyDuringStrokes(states);
                }
                pendingStates = waitForHand ? (ScopeState[])states.Clone() : null;
                modeDone = !waitForHand;
                Log($"mode change on {vc.name}: {t.Kind} {t.Name}, hand reaching");
                return !waitForHand;
            }
            return true; // reticle-only mode change, or nothing we know
        }

        /// <summary>Does any of these mode changes alter a magnification (not just a reticle)?</summary>
        private static bool ChangesAnyZoom(Player.FirearmController fc, ScopeState[] states)
        {
            EFT.Firearms firearms = FirearmsOf(fc);
            foreach (ScopeState state in states)
            {
                SightModVisualControllers vc = ScopeTargets.ForSight(firearms, state.Id);
                if (vc == null || vc.SightMod == null) continue;
                if (HandForMode(vc, state)) return true;
            }
            return false;
        }

        private static bool ChangesAnyMagnification(Player.FirearmController fc, ScopeState[] states)
        {
            EFT.Firearms firearms = FirearmsOf(fc);
            foreach (ScopeState state in states)
            {
                SightModVisualControllers vc = ScopeTargets.ForSight(firearms, state.Id);
                if (vc != null && vc.SightMod != null && ScopeTargets.ChangesZoom(vc.SightMod, state, ScopeTargets.ZoomOf(vc))) return true;
            }
            return false;
        }

        /// <summary>
        /// Does this mode change get the hand? Magnification changes always; other mode changes (thermal palette on
        /// the REAP-IR, reticle) only when that scope has a saved pose (dev build: also while the pose editor is on).
        /// </summary>
        private static bool HandForMode(SightModVisualControllers vc, ScopeState state)
        {
            ScopeZoomHandler zoom = ScopeTargets.ZoomOf(vc);
            if (ScopeTargets.ChangesZoom(vc.SightMod, state, zoom)) return true;
            if (zoom != null || !ScopeTargets.ChangesVisibleMode(vc, state)) return false;
            ScopeTarget t = ScopeTargets.ForMode(vc);
            return t != null && PoseStore.Find(t, HandFor(t), out _) != null;
        }

        /// <summary>Your player is aiming down sights (no player / gun: counts as aiming, so nothing is blocked).</summary>
        private static bool AimingNow()
        {
            return !TryGetMainController(out _, out Player.FirearmController fc) || fc.IsAiming;
        }

        /// <summary>Aiming, but through a different sight than this knob's scope (e.g. a backup red dot).</summary>
        private static bool AimingThroughOtherSight(ScopeZoomHandler handler)
        {
            if (!TryGetMainController(out Player p, out Player.FirearmController fc) || !fc.IsAiming) return false;
            EFT.InventoryLogic.SightComponent aimed = p.ProceduralWeaponAnimation?.CurrentAimingMod;
            SightModVisualControllers owner = ScopeTargets.OwnerOf(FirearmsOf(fc), handler);
            if (aimed?.Item == null || owner?.SightMod?.Item == null) return false;
            return aimed.Item.Id != owner.SightMod.Item.Id;
        }

        /// <summary>The knob is already at its end in the direction this input turns it: nothing to turn.</summary>
        private static bool KnobAtEnd(ScopeZoomHandler handler, float raw)
        {
            float sensitivity = 1f;
            try
            {
                EFT.InventoryLogic.IAdjustableOpticData data = ZoomOptic(handler);
                if (data != null && !Mathf.Approximately(data.ZoomSensitivity, 0f)) sensitivity = data.ZoomSensitivity;
            }
            catch (Exception)
            {
                // keep 1
            }
            // The game: positive input * sensitivity lowers its zoom target towards MaxFov (method_7 / method_4).
            float edge = raw * sensitivity > 0f ? handler.MaxFov : handler.MinFov;
            float tolerance = Mathf.Abs(handler.MinFov - handler.MaxFov) * 0.001f + 1e-4f;
            return Mathf.Abs(ZoomFov(handler) - edge) <= tolerance && Mathf.Abs(ZoomTarget(handler) - edge) <= tolerance;
        }

        /// <summary>The hand is doing something (for Stance Overhaul support: Short Stock waits for it).</summary>
        internal static bool Busy => phase != Phase.Idle || SwapAway;

        // ---------------------------------------------------------------- per frame (Player.IkProcess)

        private static readonly ErrorGate stepErrors = new ErrorGate("the hand's move", true), zoomErrors = new ErrorGate("the zoom input", true),
            modeErrors = new ErrorGate("a sight's mode change"), mountErrors = new ErrorGate("mounting the gun");

        internal static void BeforeIk(Player p, float distance2Camera)
        {
            if (phase == Phase.Idle || p != player) return;
            lastStepTime = Time.time;
            try
            {
                Step(p, distance2Camera);
            }
            catch (Exception error)
            {
                LetHandGo();
                stepErrors.Fault(error);
            }
        }

        /// <summary>Right hand (dev build, experimental): overrides limb 1 of the player's FinalIK after EFT sets it.</summary>
        internal static void AfterIk(Player p)
        {
            AimSwapArm(p); // src/HandSwap.cs
            if (phase == Phase.Idle || phase == Phase.Planning || p != player || side != HandSide.Right) return;
            LimbIK[] limbs = Limbs(p);
            if (limbs == null || limbs.Length < 2 || limbs[1] == null) return;
            IKSolverLimb solver = limbs[1].solver;
            if (Mathf.Abs(solver.IKPositionWeight) <= float.Epsilon) return; // EFT skipped this hand
            solver.SetIKPosition(bonePosition);
            solver.SetIKRotation(boneRotation);
        }

        private static void Step(Player p, float distance2Camera)
        {
            Phase before = phase;
            if (ShouldStop(p, out bool lostHand))
            {
                if (lostHand || target == null || !target.Alive || plan == null || plan.Anchor == null) { LetGoOfKnob(); Stop(); return; }
                if (phase != Phase.Return) Log("interrupted: hand going back, held change dropped");
                EndSwing();
                if (side == HandSide.Right && rightClear && phase == Phase.Act && modeDone) actProgress = 1f; // the magnifier jumped to its end: the hand leaves from there
                if (strokes)
                {
                    // A quick twist cut short stops where the knob is now: no hand, no more turning (user 2026-11-26).
                    if (fastTwist && target.Zoom != null) SetKnob(target.Zoom, ZoomFov(target.Zoom));
                    fastTwist = fastPending = regrip = fastAfterRegrip = false;
                    lift = 0f;
                    if (target.Zoom != null) frozenFov = ZoomFov(target.Zoom);
                }
                pendingStates = null;
                pendingZoom = 0f;
                ClearQueuedPresses();
                GripInterrupted();
                phase = Phase.Return;
            }

            float dt = Time.deltaTime;
            switch (phase)
            {
                case Phase.Reach:
                    StepRightClear(); // its way round the gun is worked out meanwhile, a little every frame (src/RightGun.cs)
                    if (BraceComing) break; // right hand: F12, how long it waits while the gun is pulled in (0 = not at all, src/RightBrace.cs)
                    if (SwapHoldsLeft) break; // left hand: on the handguard until the right one has it (src/HandSwap.cs)
                    weight = Mathf.MoveTowards(weight, 1f, dt / Mathf.Max(0.01f, AtOnePace(p, distance2Camera, side == HandSide.Right ? RightReachSeconds : Settings.ReachTime.Value)));
                    ReadShellAhead(); // a magnifier's meshes, one a frame (src/FlipSwitch.cs)
                    if (weight >= 1f) Arrive();
                    break;
                case Phase.Hold:
                    holdTimer += dt;
                    if (strokes) StepStrokes(dt);
                    if (KnobHold()) break; // on a zoom ring: when to let go (timer, aim, release key, someone waiting)
                    if (holdTimer >= Settings.HoldSeconds || HandOverNow()) phase = Phase.Return; // someone waits: go now
                    break;
                case Phase.Act:
                    actProgress = Mathf.MoveTowards(actProgress, 1f, dt * Speed() / PressDuration());
                    if (target.Kind == PartKind.Magnifier)
                    {
                        if (actProgress >= 1f)
                        {
                            EndSwing();
                            if (!modeDone) ApplyHeldMode();
                        }
                        else
                        {
                            Swing(MagnifierAt(actProgress));
                            ShellFlipSwitch();
                        }
                    }
                    else if (!modeDone && HalfPressed()) ApplyHeldMode();
                    PushLever(); // the lever turns under the pushing thumb (src/ThumbLever.cs)
                    // A kept press: the next one starts as soon as the finger is off the button / the lever is (nearly) over.
                    if (modeDone && queuedPresses > 0 && actProgress >= NextPressAt() && StartQueuedPressInPlace()) break;
                    if (actProgress >= 1f) phase = Phase.Return;
                    break;
                case Phase.Return:
                    // The game took the hand (reload, mag check): back within 0.15 s so its magazine does not float.
                    // (Dev build: those commands wait for the hand instead, so this is only for actions started otherwise.)
                    float returnTime = gunTookHand ? Mathf.Min(Settings.ReturnTime.Value, QuickReturnTime) : Settings.ReturnTime.Value;
                    StepRightClear();
                    if (side == HandSide.Right && !gunTookHand) returnTime = RightReturnSeconds(p); // its own pace (src/RightPath.cs)
                    if (fireWaiting) returnTime = Mathf.Min(returnTime, Settings.FireReturnTime); // right hand: a shot waits for it
                    weight = Mathf.MoveTowards(weight, 0f, dt / Mathf.Max(0.01f, AtOnePace(p, distance2Camera, returnTime))); // one speed in line and aside (src/FlipPace.cs)
                    if (weight <= 0f)
                    {
                        if (fireCancelsMove) LetGoOfKnob(); // cancelled before the hand left: the ring must not go on alone
                        BackOnGripShake(p);
                        Player.FirearmController again = controller;
                        ScopeState[] next = TakeQueuedPress(); // magnifier pressed again meanwhile: flip it once more
                        int left = queuedPresses;
                        ScopeState[] template = queuedTemplate;
                        int[] steps = queuedSteps;
                        Stop();
                        ReplayQueuedPressAfterStop(again, next, left, template, steps);
                        return;
                    }
                    break;
            }
            // The hand just left the knob (hold over, someone waiting, interrupted): the knob stops right here.
            if (phase == Phase.Return && before != Phase.Return) LetGoOfKnob();
            // Lever scopes: the lens group inside turns, the picture goes dark / blurred, most at half way (mode change).
            LensDarken.Show(phase == Phase.Act && lensDarkens ? Mathf.Sin(Mathf.PI * Mathf.Clamp01(actProgress)) : 0f, target);            WatchShake(p);
            // Turned back between weight 0.9 (just lifted off) and 0.5 (the in-between point the reach came through). Also
            // while reaching again after letting go, so the hand goes back onto the part the same way, with no jump.
            // Knob: always by way of the posed twist, the first reach too (the zoom key's quick twist from high to low
            // magnification arrived at the far twist limit and cut through the gun both ways; the posed twist is clean).
            // A magnifier folded aside: there as it goes home from there (FlipReachTurns), also when called off on the way.
            bool turnBack = (unwindArmed || target.Kind == PartKind.Knob || FlipReachTurns()) && Settings.TurnBack && (phase == Phase.Return || phase == Phase.Reach);
            if (editing || (side == HandSide.Right && (rightClear || rightOverGun))) turnBack = false; // right hand off a flip magnifier / over the gun: its own way, clean from either end
            else if (rightBehind && target.Kind == PartKind.Lever) turnBack = phase == Phase.Return || phase == Phase.Reach; // there and back by the posed end
            unwind = turnBack ? Ease(Mathf.InverseLerp(0.9f, 0.5f, weight)) : 0f;

            int index = (int)side;
            BasePose(p, index, distance2Camera, out Vector3 basePos, out Quaternion baseRot);
            TargetPose(out Vector3 rootPos, out Quaternion rootRot, out Vector3 approach);
            rig.Root.SetPositionAndRotation(rootPos, rootRot); // fingers: EFT blends them in as the hand gets close
            if (ThumbPushes) PlaceThumb();
            else if (fingerTurning != FlipMover.WholeHand && rig.FingersFound)
            {
                rig.LoadFingers(plan.Fingers);
                if (fingerTurning == FlipMover.ThumbOnly)
                {
                    // Thumb flick (a sideways thumbs-up): from the posed finger shape, the tip goes where the part carries it
                    // and the whole thumb swings at its base to get there, the shortest way, so it lifts instead of spinning.
                    Transform thumbBase = rig.Thumb.Joints[0];
                    Vector3 tip = rig.Thumb.Tip;
                    Vector3 carried = plan.Flip.Point(tip, fingerFlip);
                    Vector3 from = tip - thumbBase.position, to = carried - thumbBase.position;
                    if (from.sqrMagnitude > 1e-8f && to.sqrMagnitude > 1e-8f)
                        thumbBase.rotation = Quaternion.FromToRotation(from, to) * thumbBase.rotation;
                    SqueezeWithThumb(Mathf.Clamp01(Mathf.Abs(fingerFlip) / Mathf.Max(0.01f, plan.FlipFollow)));
                }
                else
                {
                    // "Come here" flick: the index tip goes where the part carries it; Base Up / Down drops twice as fast
                    // as Tip Bend, by as much as follows it most closely.
                    Vector3 tip = rig.Index.Tip;
                    rig.IndexBeckon(plan.Flip.Point(tip, fingerFlip), IndexCurlMin, IndexCurlMax);
                }
            }
            rig.IkBonePose(rootPos, rootRot, out Vector3 endPos, out Quaternion endRot);
            NoteHandOnPart(endPos, endRot); // the left elbow is worked out from it (src/LeftElbow.cs)

            float e = Mathf.Clamp01(weight);
            Vector3 via = endPos + approach;
            bonePosition = e < 0.5f
                ? RoundTheGun(p, basePos, via, Ease(e / 0.5f)) // grip <-> in-between point: round the gun's side
                : Vector3.Lerp(via, endPos, Ease((e - 0.5f) / 0.5f));
            if (side == HandSide.Right) bonePosition = RightHandAt(p, basePos, via, endPos, e, Quaternion.Angle(baseRot, endRot)); // the same way at one pace (src/RightPath.cs)
            if (side != HandSide.Right) bonePosition = CapHandHeight(p, bonePosition, endPos); // Max Hand Height, on the way there / back only
            boneRotation = Quaternion.Slerp(baseRot, endRot, Ease(Mathf.Min(1f, e * 1.4f)));
            if (side == HandSide.Right)
            {
                boneRotation = RightHandTurn(baseRot, endRot); // src/RightClear.cs
                OffTheBounce(ref bonePosition); // the gun bounces in the shoulder, the hand in the air does not (src/RightBrace.cs)
                HoldRightFingers(e, endPos);
            }

            if (side == HandSide.Left)
            {
                TipBack(e, endRot); // off a flip magnifier (src/HandShape.cs)
                ShapeLeftFingers(e, basePos, endPos); // loose on the way, the posed shape close to the part (src/HandShape.cs)
                rig.IkTarget.transform.SetPositionAndRotation(bonePosition, boneRotation);
                LeftTarget(p) = rig.IkTarget;
                ThirdIkWeight(p).Value = 1f; // the path above already starts at the normal grip
                wroteTarget = true; // from now on any other target put there means the game took the hand (door...)
                LiftMountedLeftIk(p, e);
            }

            if (side == HandSide.Right) RightShoulder(p, Ease(e)); // src/RightArm.cs
        }

        private static bool mountLiftLogged; // Debug Log: once per move

        // The gun leaves its mount while the hand is out (his raid log 2026-12-26: not aiming, mode key, the mount ended half
        // way to the ring): the game brings its left-hand weight back from 0 only as its animation gets up from the mount, and
        // the lift below used to stop at once, so the hand left the ring for a moment, and shoulder and elbow jumped to the
        // unmounted arm. Now a move that was mounted at any time keeps the lift until the hand is home, and shoulder and
        // elbow change over in MountFade (src/LeftElbow.cs takes the other share). Mounting with the hand out: the same.
        private const float MountFade = 0.3f; // s
        private static bool mountMove;        // the gun was mounted at some time of this move
        private static bool mountFollowed;    // mountShare is this move's
        private static bool mountLeft;        // Debug Log: told that the mount ended
        private static float mountShare;      // 0 - 1: how much of the mounted arm (LeanShoulder, ElbowDownForEye) counts now

        /// <summary>Once a frame while the left hand is out.</summary>
        private static void FollowMount(Player p)
        {
            bool mounted = p.MovementContext != null && p.MovementContext.IsInMountedState;
            mountShare = mountFollowed ? Mathf.MoveTowards(mountShare, mounted ? 1f : 0f, Time.deltaTime / MountFade) : mounted ? 1f : 0f;
            mountFollowed = true;
            if (mounted)
            {
                mountMove = true;
                mountLeft = false;
                mountProne = p.IsInPronePose; // kept while the arm changes over
            }
            else if (mountMove && !mountLeft)
            {
                mountLeft = true;
                Log($"the gun left its mount with the hand out ({phase}, {weight * 100f:0}% out): the hand stays on its way, the arm changes over");
            }
        }

        /// <summary>
        /// Gun mounted lying down (bipod, prone): the mounting animation holds the left hand itself and the game's left-hand IK
        /// weight drops to 0, and Player.IkProcess then skips that hand, our target too (user 2026-12-05: no hand when
        /// prone on a bipod; standing at a table was fine). While mounted, the weight is lifted to the move's own: the hand
        /// blends from where the animation holds it, is all ours from the in-between point to the part and back, and gives
        /// the hand back to the animation as it gets home. Runs before IkProcess reads the weight (VisualPass sets it first).
        /// </summary>
        private static void LiftMountedLeftIk(Player p, float e)
        {
            FollowMount(p);
            if (!mountMove) return;
            LimbIK[] limbs = Limbs(p);
            if (limbs == null || limbs.Length == 0 || limbs[0] == null) return;
            IKSolverLimb solver = limbs[0].solver;
            MeasureMountedReach(solver);
            float want = Ease(e / 0.5f);
            float arm = want * Ease(mountShare);
            LeanShoulder(solver, arm);
            if (!mountProne && Camera.main != null)
            {
                // 0.9.66 (user): mounted standing has its own elbow sideways (Standing: Elbow Sideways), the whole move.
                eyeGuardWeight = arm;
                eyeGuardEye = Camera.main.transform;
            }
            // The fingers too: they are posed through EFT's HandPoser (HandRig), whose weight VisualPass sets from the same
            // _firstPersonLeftHand (0 lying down), so the hand got there with the animation's finger shape (0.9.55).
            HandPoser poser = rig != null ? rig.Poser : null;
            bool liftHand = solver.IKPositionWeight < want, liftFingers = poser != null && poser.weight < want;
            if (!liftHand && !liftFingers) return;
            if (!mountLiftLogged)
            {
                mountLiftLogged = true;
                Log($"gun mounted{(p.IsInPronePose ? " lying down" : "")}: the game's left-hand IK weight is {solver.IKPositionWeight:0.00}, " +
                    $"finger pose weight {(poser != null ? poser.weight.ToString("0.00") : "-")}, lifted to follow the hand");
            }
            if (liftHand)
            {
                solver.IKPositionWeight = want;
                solver.IKRotationWeight = want;
            }
            if (liftFingers) poser.weight = want;
        }

        // Mounted reach (Debug Log, user 2026-12-05: prone-mounted, view far up-right, the arm looks too straight). Per
        // move: the farthest shoulder -> hand target, overall and while on the part, against the arm's length.
        private static float reachMax, reachOnPart, armLength;
        private static bool reachSeen;

        /// <summary>Upper arm root (shoulder) to this frame's hand target, and the arm's full length (both bones).</summary>
        private static void MeasureMountedReach(IKSolverLimb solver)
        {
            if (solver.bone1 == null || solver.bone2 == null || solver.bone3 == null ||
                solver.bone1.transform == null || solver.bone2.transform == null || solver.bone3.transform == null) return;
            Vector3 shoulder = solver.bone1.transform.position, elbow = solver.bone2.transform.position, wrist = solver.bone3.transform.position;
            float length = Vector3.Distance(shoulder, elbow) + Vector3.Distance(elbow, wrist);
            if (length < 0.05f) return;
            float d = Vector3.Distance(shoulder, bonePosition);
            if (!reachSeen || d > reachMax) reachMax = d;
            if ((phase == Phase.Hold || phase == Phase.Act) && (!reachSeen || d > reachOnPart)) reachOnPart = d;
            armLength = length;
            reachSeen = true;
        }

        /// <summary>Stop: Debug Log line with how far the arm had to reach this move (mounted only).</summary>
        private static void ReportMountedReach()
        {
            UndoLean();
            if (!reachSeen) { EyeReport(); return; } // drop a stale eye measurement too
            reachSeen = false;
            Log($"mounted reach: shoulder to hand at most {reachMax * 1000f:0} mm ({Bend(reachMax)}), on the part {reachOnPart * 1000f:0} mm " +
                $"({Bend(reachOnPart)}); arm {armLength * 1000f:0} mm; shoulder leaned forward at most {leanDone * 1000f:0} mm, " +
                $"moved away from the eye at most {leanAwayDone * 1000f:0} mm" + (leanBone != null ? $" ({leanBone.name})" : "") +
                (leanReachAfter > 0f ? $", after that on the part {leanReachAfter * 1000f:0} mm ({Bend(leanReachAfter)})" : "") +
                (elbowDownNote != null ? ", " + elbowDownNote : "") + EyeReport());
            elbowDownNote = null;
            reachOnPart = 0f;
            leanDone = 0f;
            leanAwayDone = 0f;
            leanReachAfter = 0f;
        }

        // Body vs view while mounted (user 2026-12-05: mounting while the mouse moves right leaves the eye by the left
        // shoulder; moving left is fine). Yaws in degrees, "+" = turned right of the body.
        private static float Yaw(Quaternion q) => q.eulerAngles.y;
        private static float YawDiff(float from, float to) => Mathf.DeltaAngle(from, to);

        /// <summary>A world offset told in the body's frame: right / left, forward / back, up / down, millimetres.</summary>
        private static string Offset(Quaternion body, Vector3 world)
        {
            Vector3 v = Quaternion.Inverse(body) * world * 1000f;
            return $"{(v.x < 0 ? "left" : "right")} {Mathf.Abs(v.x):0} / {(v.z < 0 ? "back" : "forward")} {Mathf.Abs(v.z):0} / " +
                $"{(v.y < 0 ? "down" : "up")} {Mathf.Abs(v.y):0} mm";
        }

        /// <summary>
        /// PlayerMountingPointData.SetData prefix: turn the body about the eye when mounting lying down. Log 2026-12-06:
        /// lying down the game does not move the body at all when mounting, it only turns it to the view (+25 deg after a
        /// right turn), about the body's own root by the hips, so the chest sweeps sideways under the gun-held eye: the
        /// left shoulder ended 55-134 mm RIGHT of the eye after +25/+26 turns, 97-237 mm left after 0/-5, and the reaching
        /// left arm showed its inside. Turned about the eye instead, the upper body stays where it was behind the gun and
        /// the legs swing (as a person lying behind a bipod does); the game does move the body to the changed target.
        /// Public release: always on (user 2026-12-06); dev build: F12 Turn Body Around The Eye.
        /// </summary>
        internal static void BeforeMountSetData(EFT.WeaponMounting.PlayerMountingPointData data, ref Vector3 playerTargetPos, Quaternion targetBodyRotation)
        {
            if (mountErrors.Off) return;
            Player main = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.MainPlayer : null;
            MovementContext mc = main != null ? main.MovementContext : null;
            if (mc == null || mc.PlayerMountingPointData != data) return;
            mountShift = false;
            if (!Settings.TurnAroundEye || !Settings.Active) return; // switched off: the game's own way
            Camera cam = Camera.main;
            if (cam == null || !main.IsInPronePose) return;
            if (!mc.CanWalk) return; // held (barbed wire...): the game calls off a mount that would move the body
            float turn = YawDiff(Yaw(mc.TransformRotation), Yaw(targetBodyRotation));
            if (Mathf.Abs(turn) < 1f) return;
            Vector3 eye = cam.transform.position, body = mc.TransformPosition;
            Vector3 swung = eye + Quaternion.AngleAxis(turn, Vector3.up) * (body - eye);
            Vector3 shift = new Vector3(swung.x - body.x, 0f, swung.z - body.z); // flat: the height stays the game's
            // From the body, not on top of the target there is: another Scope Handjob beside this one may have moved it too.
            playerTargetPos = new Vector3(body.x + shift.x, playerTargetPos.y, body.z + shift.z);
            StartMountShift(body);
            Log($"mount: turning the body {turn:+0;-0} deg about the eye, not the hips: body target moved {Offset(mc.TransformRotation, shift)}");
        }

        // Mounts called off half-way (user 2026-12-26, hideout, both versions: "not every mount goes through, the hand pulls
        // back"). The game gives the body CurrentApproachTime (0.2 s lying down) to get to PlayerTargetPos and calls the mount
        // off when it ends more than 0.089 m (0.008 m2) away. Its own target lying down is where the body already is, so that
        // never happens; ours is up to 0.3 m to the side, and the body goes at most 0.28 m in 0.2 s (raid test): with the dev
        // and the public build both installed each moved the target, 0.57 m, and mounts from 17 deg on were called off. One
        // build alone: 2 of 8 on open floor (something low beside the body), the others 73-84 mm short at 30 deg; the game
        // without the mod 16 of 16. So the target now follows what the body really can do: it never costs the mount, at
        // worst the body turns a little less about the eye.
        private const float MountReach = 0.08f; // m, inside the game's 0.089
        private const float MountSettle = 0.3f; // s
        private static bool mountShift;         // the body is on its way to a target we moved
        private static Vector3 mountShiftFrom;
        private static float mountShiftDone;    // the game's progress (0 - 1) at the last step
        private static float mountShiftRest;    // s since the body got there
        private static bool mountShiftShort;    // Debug Log: told

        private static void StartMountShift(Vector3 from)
        {
            mountShift = true;
            mountShiftShort = false;
            mountShiftFrom = from;
            mountShiftDone = mountShiftRest = 0f;
        }

        /// <summary>The vector, no longer than this (5.0 has no Vector3.ClampMagnitude).</summary>
        private static Vector3 AtMost(Vector3 v, float length)
        {
            float now = v.magnitude;
            return now > length ? v * (length / now) : v;
        }

        /// <summary>An error in the two mounting hooks: this mount goes on as the game does it.</summary>
        internal static void MountFault(Exception error)
        {
            mountShift = false;
            mountErrors.Fault(error);
        }

        /// <summary>IdleWeaponMountingState.ManualAnimatorMoveUpdate prefix, every step while a gun is mounted.</summary>
        internal static void KeepMount(MovementContext mc, float deltaTime)
        {
            if (!mountShift) return;
            Player main = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.MainPlayer : null;
            if (main == null || mc == null || main.MovementContext != mc) return;
            EFT.WeaponMounting.PlayerMountingPointData data = mc.PlayerMountingPointData;
            float done = data != null ? data.TransitionProgress : 0f, time = data != null ? data.CurrentApproachTime : 0f;
            if (data == null || time <= 0f)
            {
                mountShift = false;
                return;
            }
            if (!data.TransitionMounting)
            {
                // Mounted. What stands beside the body pushes it back out over the next steps (70 mm in the raid test), and the
                // game takes a body off its target for one pulled away: where it comes to rest is its place.
                mountShiftRest += deltaTime;
                if (mountShiftRest > MountSettle) mountShift = false;
                else data.PlayerTargetPos = mc.TransformPosition;
                return;
            }
            if (done < mountShiftDone)
            {
                mountShift = false; // on the way out already
                return;
            }
            Vector3 body = mc.TransformPosition, target = data.PlayerTargetPos;
            Vector3 way = target - mountShiftFrom, went = body - mountShiftFrom;
            way.y = went.y = 0f;
            // Behind where the last step wanted it, by more than it goes in a step: something is in the way, or it is asked
            // to go faster than it can. From here on it is asked to go as fast as it has been going.
            float behind = (way * done - went).magnitude;
            if (done > 0f && behind > Mathf.Max(0.02f, way.magnitude * (done - mountShiftDone) * 1.5f))
            {
                Vector3 can = AtMost(went / done, way.magnitude);
                if (!mountShiftShort)
                {
                    mountShiftShort = true;
                    Log($"mount: the body is {behind * 1000f:0} mm behind on its way ({done * 100f:0}% of the time), it goes {can.magnitude * 1000f:0} mm instead of {way.magnitude * 1000f:0}");
                }
                way = can;
            }
            target = mountShiftFrom + way;
            // This step decides whether the mount holds: the rest of the way in one step, as far as the game allows.
            Vector3 rest = target - body;
            rest.y = 0f;
            if (time * done + deltaTime * Time.timeScale >= time * 0.999f) rest = AtMost(rest, MountReach);
            target = body + rest;
            target.y = body.y; // the game puts the body at the target's height: the ground here, not where it lay before
            data.PlayerTargetPos = target;
            mountShiftDone = done;
        }

        /// <summary>After the arms are solved.</summary>
        internal static void AfterIkApply(Player p)
        {
            if (p == player && phase != Phase.Idle && side == HandSide.Right) RestoreRightGoal();
        }

        private static string EyeReport() => "";

        // Shoulder lean (user 2026-12-05): gun mounted, the body stays put while the gun swings about the mount, so with
        // the view far up-right the zoom ring was 99% of the arm's length away and the arm looked straight (12 deg bend;
        // straight ahead 83%, 69 deg). Moving the elbow can't bend the arm more, only the shoulder coming closer can: like a
        // person reaching, the collarbone turns so the shoulder moves towards the hand, as far as needed to bring the hand
        // back to LeanFrom of the arm, at most LeanMax, blended with the move. Runs only mounted, only while our hand moves.
        private const float LeanFrom = 0.85f;    // share of the arm's length the hand may be away before the shoulder leans
        private const float LeanMax = 0.08f;     // m, farthest the shoulder moves
        private const float LeanMaxAngle = 35f;  // deg, the collarbone's turn
        private static Transform leanBone;
        private static Quaternion leanOriginal, leanSet;
        private const float EyeClear = 0.2f;     // m, the shoulder is not brought closer to the eye than this
        private const float EyeAwayMax = 0.14f;  // m, farthest the shoulder is pushed away from the eye
        private const float EyeAwayMaxAngle = 55f; // deg, the collarbone's turn for that push
        private const float EyeReach = 0.88f;    // share of the arm the hand is brought to, so the elbow bends
        private const float EyeBehind = 0.03f;   // m, the shoulder stays at least this far behind the eye
        private const float ElbowDownReach = 0.3f; // m, bend goal below the arm's middle while the eye guard is on
        private static float eyeGuardWeight;     // this frame's eye guard (LeanShoulder -> ElbowDownForEye)
        private static Transform eyeGuardEye;
        private static bool mountProne;          // this frame: mounted lying down (else standing, e.g. on a table)
        private const float StandShoulderDrop = 0.08f; // m, mounted standing: shoulder below the eye (the 0.9.62 value)
        private static float ElbowSide => mountProne ? Settings.MountElbowSide : Settings.MountStandElbowSide;
        private static bool leanActive;
        private static float leanDone, leanAwayDone, leanReachAfter;

        /// <summary>IkProcess prefix (before the arm is solved): turn the left collarbone so the shoulder meets the hand.</summary>
        private static void LeanShoulder(IKSolverLimb solver, float weight)
        {
            Transform upper = solver.bone1 != null ? solver.bone1.transform : null;
            Transform collar = upper != null ? upper.parent : null;
            if (collar == null) return;
            UndoLean(); // the animation normally sets the bone again each frame; if it did not, take our last turn off first
            if (weight <= 0f || armLength <= 0.05f) return;
            Vector3 shoulder = upper.position, toHand = bonePosition - shoulder;
            float over = toHand.magnitude - armLength * LeanFrom;
            Vector3 move = over > 0f ? toHand.normalized * Mathf.Min(over, LeanMax) : Vector3.zero;
            // Eye guard (user 2026-12-05): mounted after turning right, the game sets the eye beside the left shoulder
            // (shoulder 84-129 mm right of the eye; turned left: 424 mm left), and the forward lean then brought the
            // shoulder up beside the eye: the inside of the arm showed. Shoulder closer than EyeClear: no forward lean, the
            // shoulder goes down and sideways away from the eye instead; farther: the forward lean stops at EyeClear.
            bool away = false;
            Camera cam = Camera.main;
            if (cam != null)
            {
                Transform eye = cam.transform;
                float near = Vector3.Distance(shoulder, eye.position);
                // 0.9.69 (user 2026-12-06): mounted lying down after a LEFT turn, view up-right, the arm went straight
                // (106%, elbow high): the shoulder was 204 mm from the eye, just outside EyeClear, so the forward lean
                // stopped at 5 mm and the elbow was left to the game. Lying down this path now always runs: shoulder down
                // and forward (staying behind the eye), elbow down (Elbow Down slider).
                if (near < EyeClear || mountProne)
                {
                    // 0.9.62 (user: push lower): view turned right, the shoulder rose to eye height (up 10-13 mm) and the
                    // near-straight arm crossed the eye (0.9.61's 28-51 mm diagonal push was not enough). Down: until the
                    // shoulder is EyeDrop below the eye; sideways: as before; together at most EyeAwayMax.
                    Vector3 local = eye.InverseTransformPoint(shoulder);
                    float down = Mathf.Max(0f, local.y + (mountProne ? Settings.MountShoulderDrop : StandShoulderDrop)), side = Mathf.Clamp(EyeClear - near, 0f, LeanMax) * 0.7f;
                    Vector3 push = eye.TransformDirection(new Vector3(local.x >= 0f ? side : -side, -down, 0f));
                    // 0.9.63 (user idea: the elbow rides too high): pushed down only, the hand was at 102% and the arm a
                    // straight rod sweeping just under the eye. Also forward towards the hand until it is EyeReach of the
                    // arm away, so the elbow can bend (and is turned down, ElbowDownForEye), but the shoulder stays
                    // EyeBehind behind the eye.
                    Vector3 lowered = shoulder + push, toHandLow = bonePosition - lowered;
                    float need = toHandLow.magnitude - armLength * EyeReach;
                    if (need > 0f)
                    {
                        Vector3 forward = toHandLow.normalized * need;
                        float lo = 0f, hi = 1f; // longest share that keeps the shoulder behind the eye
                        for (int i = 0; i < 10; i++)
                        {
                            float mid = (lo + hi) * 0.5f;
                            if (eye.InverseTransformPoint(lowered + forward * mid).z <= -EyeBehind) lo = mid; else hi = mid;
                        }
                        push += forward * lo;
                    }
                    if (push.magnitude > EyeAwayMax) push = push.normalized * EyeAwayMax;
                    move = push;
                    away = true;
                }
                else if (move != Vector3.zero && Vector3.Distance(shoulder + move, eye.position) < EyeClear)
                {
                    float lo = 0f, hi = 1f; // longest share of the lean that keeps EyeClear
                    for (int i = 0; i < 10; i++)
                    {
                        float mid = (lo + hi) * 0.5f;
                        if (Vector3.Distance(shoulder + move * mid, eye.position) >= EyeClear) lo = mid; else hi = mid;
                    }
                    move *= lo;
                }
            }
            if (away)
            {
                eyeGuardWeight = weight;
                eyeGuardEye = cam.transform;
            }
            if (move.sqrMagnitude < 1e-8f) return;
            move *= weight;
            Vector3 pivot = collar.position;
            Quaternion turn = Quaternion.FromToRotation(shoulder - pivot, shoulder + move - pivot);
            turn.ToAngleAxis(out float angle, out Vector3 axis);
            if (angle > 180f) angle -= 360f;
            float maxAngle = away ? EyeAwayMaxAngle : LeanMaxAngle;
            if (Mathf.Abs(angle) > maxAngle) turn = Quaternion.AngleAxis(Mathf.Sign(angle) * maxAngle, axis);
            leanBone = collar;
            leanOriginal = collar.localRotation;
            collar.rotation = turn * collar.rotation;
            leanSet = collar.localRotation;
            leanActive = true;
            float moved = Vector3.Distance(upper.position, shoulder);
            if (away) { if (moved > leanAwayDone) leanAwayDone = moved; }
            else if (moved > leanDone) leanDone = moved;
            // Reach left after the shoulder moved (Debug Log): pushed down, the hand may no longer get to the part.
            if (phase == Phase.Hold || phase == Phase.Act)
            {
                float after = Vector3.Distance(upper.position, bonePosition);
                if (after > leanReachAfter) leanReachAfter = after;
            }
        }

        private static string elbowDownNote; // Debug Log: the bend modifier the arm solver used when the elbow was turned down

        /// <summary>
        /// Player.AdjustElbows postfix, after the elbow smoothing (before IkApply solves the arm): while the eye guard is
        /// on this frame, the elbow's bend goal goes below the arm's middle (and a little to the shoulder's side away from
        /// the eye), blended with the move, so the bent arm passes under the eye instead of sweeping across it.
        /// </summary>
        internal static void ElbowDownForEye(Player p)
        {
            float weight = eyeGuardWeight;
            Transform eye = eyeGuardEye;
            eyeGuardWeight = 0f;
            if (weight <= 0f || eye == null || p != player) return;
            if (mountProne && Settings.MountElbowDown <= 0f) return; // Elbow Down 0: the game's elbow
            LimbIK[] limbs = Limbs(p);
            if (limbs == null || limbs.Length == 0 || limbs[0] == null) return;
            IKSolverLimb solver = limbs[0].solver;
            Transform goal = solver.bendGoal;
            if (goal == null || solver.bone1?.transform == null) return;
            Vector3 shoulder = solver.bone1.transform.position;
            // 0.9.64 (user: no more clipping, but the arm looked odd looking right; push the elbow left too): down and to
            // the eye's left (the left arm's outer side), no longer to the shoulder's side (which was right, under the chin).
            // 0.9.65: user, the elbow left clipped in every view (the upper arm then crossed under the eye from a shoulder
            // right of it); sideways is now the dev slider Elbow Sideways (+ left, - right).
            Vector3 down = eye.TransformDirection(new Vector3(-ElbowSide, -1f, 0f).normalized);
            Vector3 want = (shoulder + bonePosition) * 0.5f + down * (mountProne ? Settings.MountElbowDown : ElbowDownReach);
            goal.position = Vector3.Lerp(goal.position, want, weight);
            if (elbowDownNote == null) elbowDownNote = $"elbow turned down ({(mountProne ? $"lying down, {Settings.MountElbowDown * 1000f:0} mm" : "standing")}, sideways " +
                $"{ElbowSide:+0.00;-0.00;0}, shoulder below eye {(mountProne ? Settings.MountShoulderDrop : StandShoulderDrop) * 1000f:0} mm)";
        }

        /// <summary>Our collarbone turn is still on the bone (the animation did not set it again): take it off.</summary>
        private static void UndoLean()
        {
            if (leanActive && leanBone != null && leanBone.localRotation == leanSet) leanBone.localRotation = leanOriginal;
            leanActive = false;
        }

        /// <summary>Share of the arm's length and the elbow's bend an IK arm needs for distance d (0 deg = straight).</summary>
        private static string Bend(float d)
        {
            float ratio = d / armLength;
            if (ratio >= 1f) return $"{ratio * 100f:0}% of the arm: out of reach, elbow straight";
            // Two bones of about equal length: the elbow's inner angle by the law of cosines.
            float half = armLength * 0.5f;
            float cos = Mathf.Clamp((2f * half * half - d * d) / (2f * half * half), -1f, 1f);
            return $"{ratio * 100f:0}% of the arm, elbow bent about {180f - Mathf.Acos(cos) * Mathf.Rad2Deg:0} deg";
        }

        /// <summary>Where EFT itself would put this hand this frame (same blend as Player.IkProcess).</summary>
        private static void BasePose(Player p, int index, float distance2Camera, out Vector3 pos, out Quaternion rot)
        {
            if (index == 0 && borrowedHand != null)
            {
                // Pistol Patrol stance: the hand starts from / goes back to where Stance Overhaul holds it.
                pos = borrowedHand.transform.position;
                rot = borrowedHand.transform.rotation;
                return;
            }
            Transform[] markers = Markers(p);
            Transform marker = markers != null && markers.Length > index ? markers[index] : null;
            if (marker == null)
            {
                pos = bonePosition;
                rot = boneRotation;
                return;
            }
            pos = marker.position;
            rot = marker.rotation;
            Transform[] targets = IkTargets(p);
            Transform[] references = GripReferences(p);
            if (targets != null && targets.Length > index && targets[index] != null && distance2Camera < 40f &&
                references != null && references.Length > index && references[index] != null)
            {
                float f = Mathf.InverseLerp(0.1f, 0f, Vector3.Distance(marker.position, references[index].position));
                pos = Vector3.Lerp(pos, targets[index].position, f);
                rot = Quaternion.Lerp(rot, targets[index].rotation, f);
            }
        }

        /// <summary>The planned hand-copy root pose this frame, including knob twist / lever turn / magnifier swing.</summary>
        private static void TargetPose(out Vector3 pos, out Quaternion rot, out Vector3 approach)
        {
            Transform anchor = plan.Anchor;
            pos = anchor.TransformPoint(plan.RootPos);
            rot = anchor.rotation * plan.RootRot;
            approach = anchor.TransformVector(plan.ApproachLocal);
            fingerTurning = FlipMover.WholeHand;
            throwKnown = target.Kind == PartKind.Lever || target.Kind == PartKind.Button; // the left elbow (src/LeftElbow.cs): pressed / pushed and back = one place
            throwFull = throwNow = 0f;
            throwWrist = false;
            Quaternion turn = Quaternion.identity;
            Vector3 centre = plan.Centre;

            switch (target.Kind)
            {
                case PartKind.Knob:
                    if (!strokes && knobGrabbed && phase == Phase.Hold) knobTwist = KnobAngle();
                    turn = Quaternion.AngleAxis(Unwound(Mathf.Clamp(knobTwist, plan.TwistMin, plan.TwistMax)), plan.Axis);
                    if (lift > 0f)
                    {
                        // Letting go to grip again: lift the hand off the knob a little on the way back.
                        pos = centre + turn * (pos - centre) + (turn * approach).normalized * (LiftMetres * lift);
                        rot = turn * rot;
                        approach = turn * approach;
                        return;
                    }
                    break;
                case PartKind.Lever when ThumbPushes:
                case PartKind.Button when ThumbPushes:
                    PlaceThumbHand(ref pos, ref approach); // the hand by the notch it works on, the thumb does the rest (src/ThumbLever.cs)
                    return;
                case PartKind.Lever:
                    // From the lever position the pose was made on: 0 -> LeverAngle. From the other position: back.
                    float throw01 = leverReverse ? 1f - Ease(actProgress) : Ease(actProgress);
                    if (plan.LeverPush && plan.PushAxisLocal.sqrMagnitude > 0.5f)
                    {
                        // Push: the hand rides the lever about the lever's own pivot (Specter DR / PS-320: an upright
                        // pivot, so the lever sweeps forward / back), towards the lever's other position.
                        Vector3 pivot = plan.Anchor.TransformPoint(plan.PushPivotLocal);
                        Vector3 pushAxis = plan.Anchor.TransformDirection(plan.PushAxisLocal).normalized;
                        float amount = plan.PushFromLever ? Mathf.Abs(plan.LeverAngle) : plan.LeverAngle;
                        // 3+ positions (Walther MRS, BOSS Xe): the hand pushes the lever's way each press (MRS: three one
                        // way, the last back) from the posed spot and comes back, a short push, not the lever's full turn.
                        float pushed = Unwound(SteppedLever ? SteppedLeverAngle(actProgress) : amount * throw01);
                        turn = Quaternion.AngleAxis(pushed, pushAxis);
                        if (!SteppedLever) NoteThrow(pivot, pushAxis, amount, pushed);
                        if (rightBehind)
                        {
                            RideBehind(pivot, turn, ref pos, ref rot, ref approach); // thumb and index go with the lever, the hand turns less (src/RightBehind.cs)
                            return;
                        }
                        pos = pivot + turn * (pos - pivot);
                        rot = turn * rot;
                        approach = turn * approach;
                        return;
                    }
                    float twisted = Unwound(plan.LeverAngle * throw01);
                    turn = Quaternion.AngleAxis(twisted, plan.Axis); // twist: about the scope's line (left / right)
                    NoteThrow(centre, plan.Axis, plan.LeverAngle, twisted);
                    break;
                case PartKind.Button when plan.Twists:
                    {
                        // Knob twist (MARS, Tasco): like the Vudu knob, about the chosen line (Button: Twist Axis); it stays
                        // turned until the next mode turns it back. Spring-back twist (SUSAT): out and back each press.
                        float angle = Unwound(SpringTwist
                            ? SteppedLeverAngle(actProgress)
                            : plan.ButtonTwist * (leverReverse ? 1f - Ease(actProgress) : Ease(actProgress)));
                        Vector3 pivot = anchor.TransformPoint(plan.TwistPivotLocal);
                        turn = Quaternion.AngleAxis(angle, anchor.TransformDirection(plan.TwistAxisLocal).normalized);
                        if (!SpringTwist)
                        {
                            NoteThrow(pivot, anchor.TransformDirection(plan.TwistAxisLocal).normalized, plan.ButtonTwist, angle);
                            throwWrist = plan.TwistUpright;
                        }
                        pos = pivot + turn * (pos - pivot);
                        rot = turn * rot;
                        approach = turn * approach;
                        return;
                    }
                case PartKind.Button:
                    {
                        // Press in (deepest halfway, where the mode changes), then the finger comes off the button.
                        Vector3 dir = plan.PressDirLocal.sqrMagnitude > 0.5f ? anchor.TransformDirection(plan.PressDirLocal).normalized : Vector3.zero;
                        pos += dir * ButtonOffset(actProgress);
                        return;
                    }
                case PartKind.Magnifier:
                    if (plan.Flip != null)
                    {
                        // The pose is at the in-line spot (0); aside is 1. Coming back in line runs 1 -> 0.
                        float f = swinging ? MagnifierAt(actProgress) : modeDone && actProgress >= 1f ? MagnifierAt(1f) : MagnifierAt(0f);
                        // The hand rides only part of the flip if the pose says so (a thumb flicking a lens cover open). A closing
                        // pose is made on the open part (f = 1) and rides the first part of the way back.
                        float hand = plan.CloseFlip ? 1f - (1f - f) * plan.FlipFollow : f * plan.FlipFollow;
                        if (plan.FlipMover != FlipMover.WholeHand)
                        {
                            // Thumb / index flick: the hand stays where it was posed, only that finger moves with the part.
                            float posed = plan.CloseFlip ? 1f : 0f;
                            plan.Flip.Pose(ref pos, ref rot, posed);
                            approach = plan.Flip.Rotation(posed) * approach;
                            fingerFlip = hand - posed;
                            fingerTurning = plan.FlipMover;
                            return;
                        }
                        hand = Unwound(hand);
                        plan.Flip.Pose(ref pos, ref rot, hand);
                        approach = NotPastIt(approach, plan.Flip.Rotation(hand) * approach);
                    }
                    return;
            }
            pos = centre + turn * (pos - centre);
            rot = turn * rot;
            approach = turn * approach;
        }

        /// <summary>The hand's turn on the part (degrees, or the magnifier's 0..1), eased back towards the one it arrived at
        /// (knob: the posed twist) while going home and while reaching.</summary>
        private static float Unwound(float now)
        {
            // Knob: the reach comes in by way of the posed twist; going home it does NOT turn back (user 2026-12-05: ring-zoom
            // scopes are left out of Turn Back Before Going Home), nor when reaching again after letting go.
            if (target.Kind == PartKind.Knob) return unwindArmed ? now : Mathf.Lerp(now, 0f, unwind);
            if (rightBehind && target.Kind == PartKind.Lever) return Mathf.Lerp(now, 0f, unwind); // from its far end too: by way of the posed one, clear of the gun
            if (captureUnwind)
            {
                unwindAngle = now; // first frame on the part: where the hand arrived
                captureUnwind = false;
            }
            // A flip magnifier: following its flip back sent the hand up over the top of the scope on the way home after
            // flipping it aside (a player report, 2026-12-02). Now it turns back only when where it arrived is LOWER than
            // where it let go (flipping it back in line: home by way of the side); else it leaves from where it let go and
            // Go Round The Gun keeps it clear of the gun.
            if (target.Kind == PartKind.Magnifier)
            {
                if (!Settings.TurnBack) return now; // (unwind stays 0 then)
                if (!unwindArmed) return FlipReachTurns() ? Mathf.Lerp(now, 0f, unwind) : now; // has not been on it yet
                if (phase != Phase.Return)
                {
                    flipHomeDecided = false;
                    return Mathf.Lerp(now, unwindAngle, unwind);
                }
                if (!flipHomeDecided)
                {
                    flipHomeDecided = true;
                    // Back in line with the one pose: straight home, as the hand came to it in line (3x -> 1x backwards).
                    flipTurnBack = Settings.MagnifierTurnBack || (!(target.Reverse && OnePoseFlip) && FlipArrivalLower(now));
                }
                if (!flipTurnBack) return now;
            }
            return Mathf.Lerp(now, unwindAngle, unwind);
        }

        private static bool flipHomeDecided, flipTurnBack;

        /// <summary>Is the hand's spot where it arrived on the flip part lower (off the barrel, the gun's up) than where it
        /// let go (flip value now)? Then going home by way of it is the low way.</summary>
        private static bool FlipArrivalLower(float now)
        {
            if (plan?.Flip == null || plan.Anchor == null || Mathf.Abs(now - unwindAngle) < 0.01f) return true;
            float rise = FlipRise(now, unwindAngle);
            bool lower = rise < -0.005f;
            Log($"flip part: going home {(lower ? "by way of where the hand arrived" : "from where it let go")} " +
                $"(arrival {rise * 100f:+0.0;-0.0} cm {(rise >= 0f ? "higher" : "lower")})");
            return lower;
        }

        /// <summary>How much higher (m, the gun's up) the hand is at flip place b than at a (0 = in line, 1 = aside).</summary>
        private static float FlipRise(float a, float b)
        {
            Vector3 here = plan.Anchor.TransformPoint(plan.RootPos), there = here;
            Quaternion r1 = plan.Anchor.rotation * plan.RootRot, r2 = r1;
            plan.Flip.Pose(ref here, ref r1, a);
            plan.Flip.Pose(ref there, ref r2, b);
            Vector3 up = player != null && GunFrame(player, out _, out Vector3 gunUp, out _) ? gunUp : Vector3.up;
            return Vector3.Dot(there - here, up);
        }

        /// <summary>The left hand on a flip magnifier with one pose for both ways: 1x -> 3x is 3x -> 1x played backwards.</summary>
        private static bool OnePoseFlip => side == HandSide.Left && plan?.Flip != null && plan.Anchor != null && ShellFlips && !plan.CloseFlip &&
            plan.FlipMover == FlipMover.WholeHand && plan.FlipFollow >= 0.99f;

        /// <summary>
        /// The in-between point of a magnifier turned aside. It turned with the magnifier: 70 mm off its left edge in line became 70 mm off
        /// its top AND up to 30 mm further right once folded to the right (HHS-1, 95 deg), so the left hand went past the magnifier to the
        /// right, then back onto it, and its first step home was to the right too (user 2027-01-01). Now nothing of it points
        /// away from the hand's own side of the gun: onto the folded magnifier from above, and up off it. In line (and a pose that
        /// comes in from the far side there): as it was.
        /// </summary>
        private static Vector3 NotPastIt(Vector3 inLine, Vector3 turned)
        {
            if (!OnePoseFlip || player == null || !GunFrame(player, out _, out _, out Vector3 outward) || Vector3.Dot(inLine, outward) < 0f) return turned;
            return turned - outward * Mathf.Min(0f, Vector3.Dot(turned, outward));
        }

        private static bool flipReachDecided, flipReachTurns;

        /// <summary>
        /// A magnifier folded aside is reached the way the hand goes home from there: up its side to where it is held in
        /// line, then round with the flip to the folded one (user 2026-12-25, EXPS3 + G33: 1x -> 3x must be 3x -> 1x played
        /// backwards; the hand went straight up over the gun instead). Only where the in-line spot is the lower one, as on
        /// the way home, and only with the one pose that serves both ways. Decided once a move.
        /// </summary>
        private static bool FlipReachTurns()
        {
            if (flipReachDecided) return flipReachTurns;
            if (plan == null || target == null) return false;
            flipReachDecided = true;
            flipReachTurns = false;
            if (!Settings.TurnBack || !target.Reverse || !OnePoseFlip) return false;
            float rise = FlipRise(1f, 0f);
            flipReachTurns = rise < -0.005f;
            Log($"flip part: folded aside, going there {(flipReachTurns ? "by way of its in-line spot, as home from there" : "straight")} " +
                $"(in line {rise * 100f:+0.0;-0.0} cm {(rise >= 0f ? "higher" : "lower")})");
            return flipReachTurns;
        }

        private static void Arrive()
        {
            if (!unwindArmed)
            {
                // First arrival this move: remember the hand's turn now (Unwound, this frame). Arriving again after letting go
                // keeps the first one, so going home always ends on the path the reach came in on.
                unwindArmed = true;
                captureUnwind = true;
            }
            if (target.Kind == PartKind.Knob)
            {
                phase = Phase.Hold;
                holdTimer = 0f;
                releaseZoom = true;
                if (strokes)
                {
                    // The hand arrived at its twist (the pose, or the start of a quick twist): this is where the stroke begins.
                    NewStroke(target.Zoom);
                    AfterKnobArrive(); // holding the ring: the wrist to where the whole-range turn wants it
                    if (fastPending) StartFastTwist();
                    return;
                }
                if (target.FollowsKnob)
                {
                    knobGrabbed = true;
                    knobGrabLocal = target.Part.localRotation;
                    knobTwist = 0f;
                }
                if (pendingStates != null) ApplyHeldMode(); // mode key on a variable scope: snap once the hand is on the knob
            }
            else
            {
                // Back on a lever / button after letting go, for a press kept meanwhile: press it again from here.
                if (modeDone && waitForHand && StartQueuedPressInPlace()) return;
                phase = Phase.Act;
                actProgress = 0f;
                leverMoves = !modeDone;
                AimLensDarken();
                if (target.Kind == PartKind.Magnifier && plan.Flip != null && !modeDone)
                {
                    if (ShellFlips) BeginShellFlip(); // a magnifier: the mode follows its housing (src/FlipSwitch.cs)
                    // The rest (a lens cover, a clip-on on the change-sight key) coming back in line: switch to the in-line
                    // mode FIRST and swing its own pieces from aside back in, i.e. the in-line -> aside flip played
                    // backwards. Switching at the end kept the 1x mode, and its red-dot reticle, on top of the hand.
                    else if (target.Reverse && pendingStates != null && target.EndPieces != null && target.EndPieces.Length > 0)
                    {
                        ApplyHeldMode();
                        BeginSwing(target.EndPieces, 0f);
                        Swing(MagnifierAt(0f)); // straight to aside, before this frame is drawn
                        Log("magnifier back in line: mode switched first, in-line pieces swing in from aside");
                    }
                    else BeginSwing();
                }
            }
        }

        /// <summary>Magnifier position along its swing: 0 = in line (where the pose is), 1 = aside.</summary>
        private static float MagnifierAt(float progress)
        {
            float start = target != null && target.Reverse ? 1f : 0f;
            return Mathf.Lerp(start, 1f - start, Ease(progress));
        }

        /// <summary>Remember where every visible magnifier piece is, relative to the hinge's frame.</summary>
        private static void BeginSwing() =>
            BeginSwing(target.Pieces != null && target.Pieces.Length > 0 ? target.Pieces : new[] { target.Part }, MagnifierAt(0f));

        /// <param name="pieces">the parts to move</param>
        /// <param name="piecesAt">where those parts are now along the swing (0 = in line, 1 = aside)</param>
        private static void BeginSwing(Transform[] pieces, float piecesAt)
        {
            Transform space = plan.Flip.Space;
            swingPieces = pieces;
            swingLocalPos = new Vector3[pieces.Length];
            swingLocalRot = new Quaternion[pieces.Length];
            swingSpacePos = new Vector3[pieces.Length];
            swingSpaceRot = new Quaternion[pieces.Length];
            for (int i = 0; i < pieces.Length; i++)
            {
                if (pieces[i] == null) continue;
                swingLocalPos[i] = pieces[i].localPosition;
                swingLocalRot[i] = pieces[i].localRotation;
                swingSpacePos[i] = space.InverseTransformPoint(pieces[i].position);
                swingSpaceRot[i] = Quaternion.Inverse(space.rotation) * pieces[i].rotation;
            }
            swingStart = piecesAt;
            swinging = true;
        }

        /// <summary>Turns the whole visible magnifier (housing and lenses) to swing position f; the real mode switch happens at the end.</summary>
        private static void Swing(float f)
        {
            if (!swinging || swingPieces == null || plan.Flip == null || plan.Flip.Space == null) return;
            Transform space = plan.Flip.Space;
            float delta = f - swingStart; // pieces start where they are now (aside when coming back)
            for (int i = 0; i < swingPieces.Length; i++)
            {
                if (swingPieces[i] == null) continue;
                plan.Flip.PoseLocal(swingSpacePos[i], swingSpaceRot[i], delta, out Vector3 pos, out Quaternion rot);
                swingPieces[i].SetPositionAndRotation(space.TransformPoint(pos), space.rotation * rot);
            }
        }

        private static void EndSwing()
        {
            PutLeverBack();
            if (!swinging) return;
            swinging = false;
            if (swingPieces == null) return;
            for (int i = 0; i < swingPieces.Length; i++)
            {
                if (swingPieces[i] == null) continue;
                swingPieces[i].localPosition = swingLocalPos[i];
                swingPieces[i].localRotation = swingLocalRot[i];
            }
            swingPieces = null;
        }

        private static void ApplyHeldMode()
        {
            modeDone = true;
            ScopeState[] states = pendingStates;
            pendingStates = null;
            if (states == null || controller == null || player == null || !ReferenceEquals(player.HandsController, controller)) return;
            if (ApplyHeldAimChange(states)) return; // a held change-sight press (flip clip-on)
            Replaying = true;
            try
            {
                controller.SetScopeMode(states);
                ArmReticleHandover(); // a red dot mode now: hand its reticle to the game's last pass at once
                Log("held mode change applied");
                ForgetPatrolToggle(player);
                PressShake(player); // the press itself jolts the gun
            }
            finally
            {
                Replaying = false;
            }
        }

        /// <summary>How far the knob has turned about its axis since the hand grabbed it.</summary>
        private static float KnobAngle()
        {
            Transform knob = target.Part;
            Quaternion parent = knob.parent != null ? knob.parent.rotation : Quaternion.identity;
            Quaternion delta = parent * knob.localRotation * Quaternion.Inverse(knobGrabLocal) * Quaternion.Inverse(parent);
            delta.ToAngleAxis(out float angle, out Vector3 axis);
            if (float.IsNaN(axis.x) || axis.sqrMagnitude < 1e-6f) return 0f;
            if (angle > 180f) angle -= 360f;
            return Vector3.Dot(axis, plan.Axis) >= 0f ? angle : -angle;
        }

        // ---------------------------------------------------------------- state helpers

        // A move measures the hand and the scope as the arm IK sees them. Started while the game has the first-person body
        // squashed for the picture (the scope's mouse wheel while aiming is read late in the frame), the squash is lifted
        // for the measuring and put back (FovSquash).
        private static bool Begin(Player p, Player.FirearmController fc, ScopeTarget t)
        {
            using (FovSquash squash = FovSquash.Lift(p))
            {
                if (squash.Lifted) Log($"move start during the game's FOV squash ({squash.Squash:0.###}): measured unsquashed, as the arm IK sees it");
                return BeginCore(p, fc, t);
            }
        }

        /// <summary>Starts a hand move to this scope part with its saved pose. No pose for it: false (vanilla change).</summary>
        private static bool BeginCore(Player p, Player.FirearmController fc, ScopeTarget t)
        {
            HandSide wanted = HandFor(t); // the right one on a heavy gun (src/HeavyGun.cs); hands changed: the left one (src/HandSwap.cs)
            int index = wanted == HandSide.Right ? 1 : 0;
            LimbIK[] limbs = Limbs(p);
            if (limbs == null || limbs.Length <= index || limbs[index] == null) return false;
            IKSolverLimb solver = limbs[index].solver;

            if (rig == null || !rig.Alive || rig.Owner != p || rig.Side != wanted)
            {
                rig?.Destroy();
                rig = HandRig.Build(p, wanted);
                if (rig == null) return false;
            }
            if (rig.FingersTakenByOther) return false;

            EFT.Firearms firearms = FirearmsOf(fc);
            if (firearms == null) return false;
            Transform weaponRoot = WeaponRoot(fc, firearms);
            if (weaponRoot == null) return false;

            SavedPose saved = PoseStore.Find(t, wanted, out _);
            // A flip part that is open now (lens cover up): its closing pose, if it has one.
            bool closeFlip = false;
            if (t.Kind == PartKind.Magnifier && t.Reverse)
            {
                SavedPose closing = PoseStore.FindClose(t, wanted, out _);
                if (closing != null)
                {
                    saved = closing;
                    closeFlip = true;
                }
            }
            if (saved == null) return false; // no pose for this scope: the vanilla change, no hand

            PlanSwap(p, fc, t, weaponRoot, ViewTransform(p)); // before the hand copy takes the pose's shape
            rig.Sync(solver.bone3.transform, PoseStore.BaseFor(saved, rig));
            BasePose(p, index, 0f, out Vector3 startPos, out Quaternion startRot);

            // Lever: the pose belongs to the lever position it was made on; from the other position the move runs backwards.
            Transform poseLever = null;
            if (t.Kind == PartKind.Lever)
            {
                poseLever = t.Part;
                if (t.Levers != null)
                    foreach (Transform l in t.Levers)
                        if (l != null && l.name == saved.Part) poseLever = l;
            }
            PoseFrame frame = PoseFrame.Create(t, fc, ViewTransform(p), wanted, poseLever);
            ResetMove(p, fc, t, wanted, startPos, startRot);
            leverReverse = poseLever != null && poseLever != t.Part;
            poseFrame = frame;
            // Rotary knob on a button scope: posed in the first mode, so in every other mode it sits turned and turns back.
            if (t.Kind == PartKind.Button) leverReverse = t.ModeIndex % 2 == 1;
            StartMove(PoseBuilder.Build(rig, frame, saved.Values, saved.LeverPush, saved.Face, saved.ButtonTwist, saved.Axis, saved.Follow, saved.Mover));
            plan.CloseFlip = closeFlip;
            plan.TwistBack = saved.TwistBack;
            plan.ThumbSwipe = saved.ThumbSwipe;
            PlanRightClear(p, weaponRoot, startPos, startRot); // right hand on a flip magnifier: how it gets there and off it (src/RightClear.cs)
            SetupLeverSteps(t);
            SetupStrokes();
            return true;
        }

        private static void ResetMove(Player p, Player.FirearmController fc, ScopeTarget t, HandSide wanted, Vector3 startPos, Quaternion startRot)
        {
            ResetStrokes();
            leverReverse = false;
            unwindArmed = captureUnwind = false;
            unwind = unwindAngle = 0f;
            flipReachDecided = flipReachTurns = false;
            ResetGrip();
            poseFrame = null;
            fireCancelsMove = false;
            rightClear = false;
            rightOver = rightCover = rightBehind = rightTilts = rightOverGun = false;
            clearJob = null;
            player = p;
            controller = fc;
            target = t;
            side = wanted;
            waitForHand = Settings.WaitForHand.Value;
            gunTookHand = false;
            weight = 0f;
            lastStepTime = Time.time;
            holdTimer = 0f;
            actProgress = 0f;
            pressFrom = 0f;
            repeatPress = false;
            pendingZoom = 0f;
            releaseZoom = false;
            knobGrabbed = false;
            knobTwist = 0f;
            pendingStates = null;
            modeDone = true;
            swinging = false;
            PutLeverBack();
            tabs = null;
            bonePosition = startPos;
            boneRotation = startRot;
        }

        private static void StartMove(GripPlan found)
        {
            plan = found;
            phase = Phase.Reach;
            weight = 0f;
            rig.LoadFingers(plan.Fingers);
            rig.HoldFingers();
            looseFor = null; // src/HandShape.cs
            beenOnPart = false;
            paceKnown = false; // src/FlipPace.cs
            paceInLine = paceAside = 1f;
            shapeBegan = -1f;
            shapeLogged = false;
        }

        private static Transform WeaponRoot(Player.FirearmController fc, EFT.Firearms firearms)
        {
            WeaponPrefab prefab = firearms.WeaponPrefab;
            if (prefab != null) return prefab.transform;
            GameObject go = fc.ControllerGameObject;
            return go != null ? go.transform : null;
        }

        /// <summary>Act starts: does this press throw a lever that changes magnification (Specter DR, ELCAN 1.5/6, PS-320)?</summary>
        private static void AimLensDarken()
        {
            lensDarkens = target != null && target.Kind == PartKind.Lever && pendingStates != null && controller != null
                          && ChangesAnyMagnification(controller, pendingStates);
        }

        private static void Stop()
        {
            LensDarken.Off();
            EndReticleCover(); // reticles the hand covered: back as they were
            lensDarkens = false;
            EndSwing();
            if (player != null && side == HandSide.Left && rig != null && rig.IkTarget != null && LeftTarget(player) == rig.IkTarget)
            {
                if (borrowedHand != null)
                {
                    // Back to Stance Overhaul: its target again at full weight (it fades the weight itself if the
                    // patrol stance ended meanwhile).
                    LeftTarget(player) = borrowedHand;
                    ThirdIkWeight(player).Value = 1f;
                }
                else
                {
                    LeftTarget(player) = null;
                    ThirdIkWeight(player).Value = 0f;
                }
            }
            borrowedHand = null;
            rig?.ReleaseFingers();
            UndoRightShoulder();
            RestoreRightGoal();
            clearJob = null;
            fireCancelsMove = false;
            ResetGrip();
            ReportHandHeight();
            ReportMountedReach();
            ResetStrokes();
            ResetShake();
            ClearQueuedPresses();
            LetGoOfHand(); // the next one waiting (this mod or another Handjob mod) may have the hand now
            gunTookHand = false;
            phase = Phase.Idle;
            weight = 0f;
            target = null;
            plan = null;
            zoomHandler = null;
            pendingStates = null;
            pendingZoom = 0f;
        }

        /// <summary>A move left over from a player that is gone or no longer updated (raid ended, died).</summary>
        private static void DropStale()
        {
            if (phase == Phase.Idle) return;
            if (player == null || Time.time - lastStepTime > 1f)
            {
                Log("previous hand move was stale, reset");
                Stop();
            }
        }

        /// <summary>
        /// Pose editor / background grip search: alive and the hand free (HandTurns.HandFree). A door, Stance Overhaul's
        /// pistol patrol...: the hand is theirs only while they really drive it. Stance Overhaul's LeftHandAnimator never
        /// clears its target after the pistol patrol stance, it only fades ThirdIkWeight to 0, so a target left there with
        /// no weight is nobody's (user 2026-11-25: FN-57, then no hand on any scope).
        /// </summary>
        private static bool CanStart(Player p, Player.FirearmController fc) => Alive(p) && HandFree(p, fc, out _);

        private static bool ShouldStop(Player p, out bool lostHand)
        {
            lostHand = false;
            if (!Settings.Active) return true; // switched off (or the other build took over): hand goes home
            if (side == HandSide.Left)
            {
                // Taken by something that drives it (door...). Before our first frame a leftover target with no weight
                // (Stance Overhaul after a pistol) is still there: not taken, ours replaces it.
                GripPose current = LeftTarget(p);
                if (Borrowable(current) && current != borrowedHand && ThirdIkWeight(p).Value > 0.01f)
                {
                    // Stance Overhaul's patrol hand (now, or put back by it mid-move): ours rides from / back to it.
                    // With no weight it is only a leftover after the patrol stance ended: not borrowed, ours replaces it.
                    borrowedHand = current;
                    Log("left hand borrowed from Stance Overhaul's patrol stance: reaching from there");
                }
                // Our target was in place and something put its own (a door handle...), even before its weight blends in:
                // the hand is the game's now.
                else if (current != null && current != rig.IkTarget && current != borrowedHand &&
                         (ThirdIkWeight(p).Value > 0.01f || (wroteTarget && !Borrowable(current))))
                {
                    Log($"the game put its own left-hand target ({current.name}): the hand is the game's now");
                    lostHand = true;
                    return true;
                }
            }
            if (rig.FingersTakenByOther) { lostHand = true; return true; }
            if (target == null || !target.Alive || controller == null || plan == null || plan.Anchor == null) return true;
            if (!ReferenceEquals(p.HandsController, controller)) return true;
            if (p.HealthController == null || !p.HealthController.IsAlive) return true;
            if (GunNeedsHand())
            {
                // The game's own left-hand action began mid-move (reload, mag / chamber check, malfunction...): it needs the
                // hand now, so ours lets go quickly (user 2026-11-26: the magazine floated until the hand came back).
                if (!gunTookHand) Log($"the gun needs the left hand ({controller.CurrentOperation?.GetType().Name}): hand going back quickly");
                gunTookHand = true;
                return true;
            }
            if (fireWaiting || fireCancelsMove) return true; // right hand: a shot waits for it / came before it left (src/RightFire.cs)
            if (FiringOnRing()) return true; // firing: the hand goes back to the handguard (Hardcore Mode or not)
            if (WallSendsHome(p)) return true; // gun pushed back too far by a wall (no Stance Overhaul / Short Stock / against the body)
            return p.IsSprintEnabled;
        }

        /// <summary>The gun is reloading or doing something else with the left hand (anything but idle / firing).</summary>
        private static bool GunNeedsHand() =>
            controller != null && (controller.IsInReloadOperation() || !FreeOperation(controller.CurrentOperation));

        /// <summary>You are in a raid or the hideout with a gun in your hands.</summary>
        internal static bool GunInHands => TryGetMainController(out _, out _);

        /// <summary>Warmup's last part: what a press asks first, asked once and the answers thrown away. It only reads: no hand, no change.</summary>
        internal static IEnumerator<bool> LookOnce()
        {
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(LensDarken).TypeHandle);
            yield return true;
            if (!TryGetMainController(out Player p, out Player.FirearmController fc)) yield break;
            HandFree(p, fc, out _);
            yield return true;
            ViewTransform(p);
            yield return true;
            var sights = new List<SightModVisualControllers>();
            EFT.Firearms firearms = fc.Firearms;
            if (firearms == null) yield break;
            ScopeTargets.Find(firearms, vc => { sights.Add(vc); return false; });
            yield return true;
            foreach (SightModVisualControllers vc in sights)
            {
                if (vc == null) continue; // another gun by now
                ScopeTargets.ZoomOf(vc);
                yield return true;
                if (vc == null) continue;
                ScopeTarget t = ScopeTargets.ForMode(vc);
                if (t != null) HasHandFor(t);
                yield return true;
            }
        }

        private static bool TryGetMainController(out Player p, out Player.FirearmController fc)
        {
            fc = null;
            p = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.MainPlayer : null;
            if (p == null) return false;
            fc = p.HandsController as Player.FirearmController;
            return fc != null;
        }

        private static Transform ViewTransform(Player p)
        {
            if (CameraManager.Exist && CameraManager.Instance.Camera != null) return CameraManager.Instance.Camera.transform;
            return Camera.main != null ? Camera.main.transform : p.gameObject.transform;
        }

        private static float Ease(float t) => Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t));

        /// <summary>What the mod is doing, for finding problems (public release: BepInEx debug level, hidden by default).</summary>
        internal static void Log(string message)
        {
            Plugin.Log.LogDebug(Plugin.LogTag + " " + message);
        }
    }
}
