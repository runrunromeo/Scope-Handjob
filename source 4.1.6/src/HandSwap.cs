using System;
using EFT;
using HarmonyLib;
using RootMotion.FinalIK;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// 1.5.0 (dev 0.9.180, user 2026-12-31): Hand = Right on a sight that hangs on the gun's left side rail and is worked at
    /// its left (EKP-1S-03, PSO-1, PSO-1M2, PSO-1M2-1). A right hand has no business there, so the hands change places: the left
    /// hand pulls the gun into the shoulder (src/RightBrace.cs), the right one leaves the trigger and takes the handguard, the left
    /// one works the sight with its own saved pose, goes back to the handguard, and the right one goes back to the trigger.
    ///
    /// How: the move itself is the ordinary LEFT-hand move (HandDriver.Step, side = Left). This file moves the right hand beside
    /// it: swapShare 0 = on the grip, 1 = on the handguard, closed. One hand lets go only when the other one HAS the handguard (user 2027-01-01,
    /// after playing 0.9.181: at 55 % the gun hung in the air twice; the hands may go through each other, the gun may not float): the left one waits until
    /// the right one is there and closed and both have held it for a moment (SwapHoldsLeft, F12), the right one the same when the left one is back.
    /// Only if something hurries (a shot, a reload, sprinting, a changed gun) both go home at once. Its place needs no pose: it is the mirror image, about the gun's upright plane
    /// through the bore, of the hold the game's own left hand has on this gun's handguard (or foregrip; not one that hangs at the
    /// side: SideForegrips), fingers too, plus four F12 sliders.
    /// </summary>
    internal static partial class HandDriver
    {
        private const float SwapLift = 0.022f;     // m the open right palm stays off until it takes hold
        private const float SwapLoose = 0.45f;     // share of the closed hand it has until then
        private const float SwapCloseFrom = 0.75f; // share of its time at which it starts to take hold (done at 1)
        private const float SwapOut = 0.15f;       // m: how far beside the gun the way there swings (three quarters of it half way)
        private const float SwapReach = 0.96f;     // share of the arm; farther away the shoulder comes forward
        private const float SwapShoulderMost = 0.12f;
        private static readonly string[] SwapSights = { "ekp_1s_03", "belomo_pso_1" }; // in the sight's name, so other colours count too
        // Worked at their left too (user 2027-01-01): Specter DR, Epic Specter 1.5-6, PS-320, BOSS XE, BRAVO5, the Aimpoint CS lens cover. Before, and with their F12 switch off, the right
        // hand itself went there: gun down first, behind the sight (src/RightBehind.cs) or the gun tilted (src/RightBrace.cs); those right poses are kept.
        private static readonly string[] SwapLeft = { "elcan_specter_dr", "spectre 1_5-6", "valday_ps320", "boss_xe", "bravo5", "aimpoint cs" };
        // A button on their left face, never had a right pose (user 2027-01-01: "all seven go the same way"). Buttons only: the same words are in the names of sights
        // with a flip magnifier (ins_mars_2x, EXPS3 High Magnified), and those keep the right hand. MARS: the name is no more than that.
        private static readonly string[] SwapButtons = { "steiner r1x", "romeo9", "belomo_pk_06", "exps3_1", "holosun_he509t", "trijicon_rmrhd" };
        // Far in front on the rail (user 2027-01-01): the right arm got there almost straight (586 mm from the grip, 93 % of the arm with the shoulder 35 mm forward). Its flip
        // comes with the change-sight key (src/ClipOnFlip.cs), or the mode key without MakeMagnifierGreatAgain.
        private static readonly string[] SwapFar = { "eotech_skeet" };
        // In the foregrip's model name: it hangs at the gun's side, so its mirror image is thin air (user 2027-01-01: then hold the gun as if it had no foregrip).
        private static readonly string[] SideForegrips = { "zenit_b25u_rk_1" };

        private static bool swapNext;              // the last sight asked for is one of these
        private static bool swapMove;              // this (or the last) move changes hands
        private static bool swapStay;              // the right hand is wanted on the handguard
        private static bool swapQuick;             // the gun needs the hands: home at once
        private static bool swapBeen;              // it has been on the handguard this time
        private static float swapShare, swapStepAt;
        private static float swapTakenAt;          // the right hand has the handguard, closed, since then
        private static float swapLeftAt;           // the left hand was last off it then
        private static Player swapPlayer;
        private static Player.FirearmController swapGun;
        private static HandRig swapRig;
        private static Transform swapRoot;         // the gun
        private static Vector3 swapUpLocal;        // its own up
        private static Vector3 swapCentre, swapForward, swapNormal; // the left palm in its hand bone's frame (m)
        private static Quaternion[] swapPosed, swapLoose;
        private static bool[] swapIndex;           // bones of the index finger
        private static bool swapOther;             // not the hold the left hand has now but the one without that foregrip:
        private static Transform swapHold;         // the gun's next one (none: where the gun itself puts that hand)
        private static Vector3 swapPos;            // this frame
        private static Quaternion swapRot;
        private static float swapGone, swapWhole;
        private static bool swapLogged;
        private enum Touch { Grip, Air, Handguard }
        private static Touch swapTouch;            // where the right hand is now: every change jolts the gun a little
        private static float swapBegan, swapBare, swapBoth; // s: neither hand / both hands on the handguard in this move (dev log)
        private static readonly ErrorGate swapErrors = new ErrorGate("changing hands");

        private static bool IsSwapSight(ScopeTarget t) => t != null && t.ScopeName != null && Settings.HandToUse == HandSide.Right && !swapErrors.Off &&
            ((Settings.HandSwap && Named(t, SwapSights)) || (Settings.HandSwapLevers && Named(t, SwapLeft)) || (Settings.HandSwapFar && Named(t, SwapFar)) ||
             (Settings.HandSwapButtons && t.Kind == PartKind.Button && (Named(t, SwapButtons) || t.ScopeName.StartsWith("mars", StringComparison.OrdinalIgnoreCase))));

        private static bool Named(ScopeTarget t, string[] names)
        {
            foreach (string n in names)
                if (t.ScopeName.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        /// <summary>The hand that works this part (and whose pose counts).</summary>
        private static HandSide HandFor(ScopeTarget t) => IsSwapSight(t) || LeftOnly(t) ? HandSide.Left : Settings.HandToUse;

        /// <summary>The right hand is off the grip to hold the gun for the left one.</summary>
        private static bool SwapAway => swapShare > 0.001f && swapPlayer != null && Time.time - swapStepAt < 1f;

        /// <summary>A move with changed hands is going on, from its start until the right hand is on the grip again (not while posing).</summary>
        private static bool SwapOn => !editing && (SwapAway || (swapMove && phase != Phase.Idle && side == HandSide.Left));

        /// <summary>Step, Reach: the left hand holds the handguard until the right one has it, and a moment longer (F12).</summary>
        private static bool SwapHoldsLeft => swapMove && side == HandSide.Left && (swapShare < 1f || Time.time - swapTakenAt < Settings.SwapBoth);

        /// <summary>The gun is held in the shoulder for it (src/RightBrace.cs): until the right hand starts for the grip.</summary>
        private static bool SwapPullsIn => swapMove && swapStay && side == HandSide.Left;

        /// <summary>BeginCore, both hands still on the gun: the right hand's part of this move is worked out. False = without it.</summary>
        private static void PlanSwap(Player p, Player.FirearmController fc, ScopeTarget t, Transform weaponRoot, Transform view)
        {
            swapMove = false;
            swapStay = false;
            swapQuick = false;
            if (!IsSwapSight(t))
            {
                if (SwapAway) DropSwap(); // only if a move of the right hand itself starts meanwhile (HandFree lets none through)
                return;
            }
            try
            {
                bool under = SwapAway && ReferenceEquals(swapGun, fc) && swapPosed != null; // on its way home: it turns round, all is known
                if (!under && !ReadSwap(p, fc, t, weaponRoot, view)) return;
                swapMove = swapStay = true;
                swapBegan = Time.time;
                swapLogged = false;
                swapBare = swapBoth = 0f;
                if (!editing) Log($"[hand swap] {t.ScopeName}: worked at the gun's left, the right hand holds the handguard meanwhile{(under ? " (it was on its way home)" : "")}");
            }
            catch (Exception error)
            {
                DropSwap();
                swapErrors.Fault(error);
            }
        }

        /// <summary>The nearest part of the gun that carries both its muzzle and its sight: it turns with the gun whatever stance turns it.</summary>
        private static Transform TurnsWithGun(Transform muzzle, Transform sight, Transform weaponRoot)
        {
            for (Transform t = muzzle; t != null; t = t.parent)
                if (sight.IsChildOf(t)) return t.IsChildOf(weaponRoot) ? t : weaponRoot;
            return weaponRoot;
        }

        private static bool ReadSwap(Player p, Player.FirearmController fc, ScopeTarget t, Transform weaponRoot, Transform view)
        {
            LimbIK[] limbs = Limbs(p);
            if (limbs == null || limbs.Length < 2 || limbs[0]?.solver?.bone3?.transform == null || limbs[1]?.solver?.bone3?.transform == null) return false;
            if (swapRig == null || !swapRig.Alive || swapRig.Owner != p)
            {
                swapRig?.Destroy();
                swapRig = HandRig.Build(p, HandSide.Right);
            }
            if (swapRig == null || swapRig.FingersTakenByOther || !rig.FingersFound || !swapRig.FingersFound || GripFinger == null) return false;

            // The gun's own up: the axis nearest to up of the view and to the way from the palm on the grip up to the bore, both. Not the way to the sight
            // (until 2027-01-01): a canted PK-06 sits 45 deg to the side and aiming through it cants the gun by 45 too, up and right were alike. Not of weaponRoot: Stance Overhaul
            // cants the gun under it (Active Aim 36 deg, left shoulder 12), and the right hand held it 50 mm off and ran into the left one.
            Vector3 forward = fc.WeaponDirection.normalized;
            Vector3 up = Vector3.ProjectOnPlane(view.up, forward).normalized, fromGrip;
            swapRig.Sync(limbs[1].solver.bone3.transform);
            fromGrip = Vector3.ProjectOnPlane(fc.FireportPosition - swapRig.Root.TransformPoint(swapRig.PalmCentreLocal), forward).normalized;
            weaponRoot = TurnsWithGun(fc.CurrentFireport?.Original, t.Part, weaponRoot);
            float most = 0f;
            swapUpLocal = Vector3.zero;
            for (int i = 0; i < 6; i++)
            {
                Vector3 local = Vector3.zero;
                local[i / 2] = i % 2 == 0 ? 1f : -1f;
                float with = Vector3.Dot(weaponRoot.TransformDirection(local), up + fromGrip);
                if (with <= most) continue;
                most = with;
                swapUpLocal = local;
            }
            if (most < 0.9f) return false; // (2 = exactly, with a gun held upright)
            swapRoot = weaponRoot;
            swapGun = fc;
            swapPlayer = p;

            // The left palm on the handguard, and its fingers, as they are now.
            Transform left = limbs[0].solver.bone3.transform;
            rig.Sync(left, WithoutSideForegrip(p, rig.Poser, rig.RealBones.Length)); // null = its fingers as they are
            Quaternion back = Quaternion.Inverse(left.rotation);
            swapForward = back * (rig.Root.rotation * rig.ForwardLocal);
            swapNormal = back * (rig.Root.rotation * rig.NormalLocal);
            swapCentre = back * (rig.Root.TransformPoint(rig.PalmCentreLocal) - left.position);
            float miss = swapRig.MirrorFingersFrom(rig, out float knuckles);
            swapPosed = swapRig.SaveFingers();
            swapLoose = swapRig.LooseFingers(swapPosed, i => GripFinger(swapRig.Poser, i));
            Transform[] bones = swapRig.CopyBones;
            if (swapIndex == null || swapIndex.Length != bones.Length) swapIndex = new bool[bones.Length];
            for (int i = 1; i < bones.Length; i++) swapIndex[i] = bones[i].IsChildOf(swapRig.Index.Joints[0]);
            swapShare = 0f;
            swapBeen = false;
            swapTouch = Touch.Grip;
            swapStepAt = Time.time;
            HoldPose(p, 0f, out Vector3 leftPos, out _);
            Log($"[hand swap] the left hand's hold{(swapOther ? " without that foregrip" : "")} mirrored: fingers {miss:0.0} mm off, knuckles {knuckles:0.0} mm; left hand {Vector3.Dot(leftPos - fc.FireportPosition, forward) * -1000f:0} mm behind the muzzle point, gun canted {Vector3.Angle(Vector3.ProjectOnPlane(swapRoot.TransformDirection(swapUpLocal), forward), up):0} deg, grip {Vector3.Angle(Vector3.ProjectOnPlane(swapRoot.TransformDirection(swapUpLocal), forward), fromGrip):0} deg off straight under the bore ({swapRoot.name})");
            return true;
        }

        private static readonly AccessTools.FieldRef<HandPoser, Transform[]> GripPalm =
            AccessTools.FieldRefAccess<HandPoser, Transform[]>("_firstPersonPalm");

        /// <summary>
        /// The left hand holds a foregrip that hangs at the gun's side: the hold it would have without it, chosen as the game does
        /// (Player.UpdateFirstPersonGrip: of all left-hand holds on the gun the one of a launcher, else the one deepest in the model tree).
        /// Returns that hold's fingers; null = no such foregrip, the hold of now counts.
        /// </summary>
        private static Quaternion[] WithoutSideForegrip(Player p, HandPoser poser, int bones)
        {
            swapOther = false;
            swapHold = null;
            var targets = IkTargets(p);
            Transform now = targets != null && targets.Length > 0 ? targets[0] : null, top = p.PlayerBones?.WeaponRoot?.Original, foregrip = null;
            if (now == null || top == null) return null;
            for (Transform t = now; t != null && t != top; t = t.parent)
            {
                string name = t.name;
                if (Array.Exists(SideForegrips, n => name.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0)) foregrip = t;
            }
            if (foregrip == null) return null;
            GripPose best = null;
            int deepest = -1;
            foreach (GripPose g in top.GetComponentsInChildren<GripPose>())
            {
                if (g.Hand != GripPose.EHand.Left || g.GripType == GripPose.EGripType.Alternative || g.transform.IsChildOf(foregrip)) continue;
                int depth = g.GripType == GripPose.EGripType.UnderbarrelWeapon ? 1000 : 0;
                for (Transform t = g.transform; t != null && t != top; t = t.parent) depth++;
                if (depth <= deepest) continue;
                deepest = depth;
                best = g;
            }
            var palm = GripPalm(poser);
            if (best == null && (palm == null || palm.Length < bones)) return null;
            var fingers = new Quaternion[bones];
            for (int i = 0; i < bones; i++) fingers[i] = best != null ? best[i] : palm[i].localRotation;
            swapOther = true;
            swapHold = best != null ? best.transform : null;
            Log($"[hand swap] {foregrip.name} hangs at the gun's side: the right hand holds the gun as without it ({(best != null ? best.transform.parent?.name + "/" + best.name : "the gun's own spot")})");
            return fingers;
        }

        /// <summary>The left hand's hold the right one mirrors: BasePose, on the gun's other hold if there is one to use instead.</summary>
        private static void HoldPose(Player p, float distance2Camera, out Vector3 pos, out Quaternion rot)
        {
            var targets = swapOther ? IkTargets(p) : null;
            if (targets == null || targets.Length == 0)
            {
                BasePose(p, 0, distance2Camera, out pos, out rot);
                return;
            }
            Transform own = targets[0];
            targets[0] = swapHold;
            try { BasePose(p, 0, distance2Camera, out pos, out rot); }
            finally { targets[0] = own; }
        }

        /// <summary>Every frame of your own player, right after the left hand's step (before the arms are solved).</summary>
        internal static void SwapStep(Player p, float distance2Camera)
        {
            if (!swapMove && swapShare <= 0f) return;
            if (swapErrors.Off || p != swapPlayer) return;
            try
            {
                SwapStepNow(p, distance2Camera);
            }
            catch (Exception error)
            {
                DropSwap();
                swapErrors.Fault(error);
            }
        }

        private static void SwapStepNow(Player p, float distance2Camera)
        {
            if (swapRig == null || !swapRig.Alive || swapRig.FingersTakenByOther || swapGun == null || swapRoot == null ||
                !ReferenceEquals(p.HandsController, swapGun) || !Alive(p))
            {
                DropSwap();
                return;
            }
            swapStepAt = Time.time;
            bool working = swapMove && phase != Phase.Idle && side == HandSide.Left && ReferenceEquals(controller, swapGun);
            if (gunTookHand || swapGun.IsInReloadOperation() || !FreeOperation(swapGun.CurrentOperation)) swapQuick = true;
            bool hurry = fireWaiting || swapQuick || p.IsSprintEnabled || CommandsWaiting || !Settings.Active;
            bool more = queuedPresses > 0 || (waiting.Count > 0 && swapNext); // the left hand goes again: the right one holds on
            if (working && weight > 0f) swapLeftAt = Time.time;
            // Until the left hand has the handguard again, and a moment longer (F12). Called back: not out again before the left hand goes again.
            bool stay = !hurry && swapMove && (more || (working && phase != Phase.Return) || (swapStay && (working || Time.time - swapLeftAt < Settings.SwapBoth)));
            if (stay != swapStay && !editing)
                Log($"[hand swap] {(stay ? "on to the handguard again" : hurry ? "called back" : "the left hand has the handguard again, the right one goes to the grip")} (right {swapShare * 100f:0}% there, left {weight * 100f:0}% out, {Time.time - swapBegan:0.00} s)");
            swapStay = stay;

            float time = stay ? RightReachSeconds : swapQuick ? QuickReturnTime : fireWaiting ? Mathf.Min(RightReturnSeconds(p), Settings.FireReturnTime) : RightReturnSeconds(p);
            if (stay && Time.time - swapBegan < Settings.BraceHandAfter && swapShare <= 0f) return; // F12: the gun goes back first
            swapShare = Mathf.MoveTowards(swapShare, stay ? 1f : 0f, Time.deltaTime / Mathf.Max(0.01f, time));
            if (swapShare >= 1f) swapBeen = true;
            else swapTakenAt = Time.time;
            if (swapShare <= 0f || (!stay && !SwapAway)) // what SwapAway calls home is home: 5.0 does not ask again after that
            {
                if (!working) ReportSwap();
                HomeSwap(!working);
                return;
            }

            BasePose(p, 1, distance2Camera, out Vector3 gripPos, out Quaternion gripRot);
            float taken = Ease(Mathf.InverseLerp(SwapCloseFrom, 1f, swapShare));
            Support(p, distance2Camera, taken, out Vector3 holdPos, out Quaternion holdRot, out Vector3 outward, out Vector3 up);
            SwapShoulder(p, holdPos, Ease(swapShare));
            float t = Ease(swapShare);
            // One round way beside the gun, past the magazine and the charging handle, at an even pace (as src/RightPath.cs).
            Vector3 p1 = gripPos + outward * SwapOut - up * 0.02f, p2 = holdPos + outward * SwapOut - up * 0.02f;
            swapWhole = FillRightCurve(gripPos, p1, p2, holdPos);
            swapGone = t * swapWhole;
            swapPos = OnRightCurve(swapGone);
            swapRot = Quaternion.Slerp(gripRot, holdRot, Ease(Mathf.InverseLerp(0.05f, 0.95f, t)));
            if (BraceOn && !editing) swapPos -= bounce * (Ease(swapGone / OffGrip) * Ease((swapWhole - swapGone) / OffGrip)); // OffTheBounce
            SwapFingers(taken);
            SwapJolts(hurry);
            swapRig.IkTarget.transform.SetPositionAndRotation(swapPos, swapRot);

            BasePose(p, 0, distance2Camera, out Vector3 leftHold, out _);
            bool leftOn = !working || weight <= 0f || Vector3.Distance(bonePosition, leftHold) < OnHandguard, rightOn = swapWhole - swapGone < OnHandguard && taken > 0.9f;
            if (!leftOn && !rightOn) swapBare += Time.deltaTime;
            else if (leftOn && rightOn) swapBoth += Time.deltaTime;
        }

        private const float TouchesAt = 0.008f; // m from its place: the hand lands / is off

        /// <summary>
        /// The gun gives a little whenever a hand lets go of it or takes hold (user 2027-01-01: "it would look much more natural"; weaker than the press: taking hold
        /// two thirds of it, letting go one third). Here the right hand's four; the left hand's two on the handguard and the press come from src/GunShake.cs.
        /// Called home by a shot or a reload: none, nothing may move that shot.
        /// </summary>
        private static void SwapJolts(bool hurry)
        {
            Touch now = swapGone < TouchesAt ? Touch.Grip : swapWhole - swapGone < TouchesAt ? Touch.Handguard : Touch.Air, was = swapTouch;
            swapTouch = now;
            if (now == was || hurry || editing || !ShakeFor(false)) return;
            bool lands = now != Touch.Air;
            SwapKick(HandSide.Right, lands ? now : was, lands);
        }

        // What a press of the button does to the gun as the eye sees it (test raid, VSS, aiming): our own jolt (src/GunShake.cs) is the small part, the roll and most of
        // the tip are the game's "mod switch" animation. So the shares are taken of that, and made here instead of with the game's spring, which rolls nothing.
        private const float PressTip = 0.72f, PressTurn = 0.16f, PressRoll = 1.9f; // deg
        private const float TipRate = 12.5f, RollRate = 19f, RollDamping = 0.5f;   // tip and turn: there and back without a bounce, farthest after 0.08 s; roll: farthest after 0.06 s, swings back a sixth
        private static Vector3 jolt, joltV;        // deg, deg/s: tip (+ = the muzzle dips), turn (+ = right), roll

        /// <summary>A hand takes hold of the gun or lets go of it.</summary>
        private static void SwapKick(HandSide of, Touch place, bool lands)
        {
            float size = Settings.ShakeStrength.Value * (lands ? Settings.SwapShakeOn : Settings.SwapShakeOff) / 100f * UnityEngine.Random.Range(0.9f, 1.1f);
            float tip = place == Touch.Handguard == lands ? -1f : 1f; // in front a hand carries the gun (muzzle up as it takes hold), behind it holds the tail down
            float hand = of == HandSide.Left ? 1f : -1f;              // one hand taking hold and the other letting go after it: two ways, so that both are seen
            joltV.x += tip * size * PressTip * TipRate * 2.718f; // as fast as it takes to get that far
            joltV.y += hand * size * PressTurn * TipRate * 2.718f;
            joltV.z += hand * size * PressRoll * RollRate * 1.83f;
            Log($"[hand swap] {Time.time - swapBegan:0.00} s: the {(of == HandSide.Left ? "left" : "right")} hand {(lands ? "takes" : "lets go of")} the {(place == Touch.Grip ? "grip" : "handguard")}, the gun gives {size * 100f:0}% of a press");
        }

        /// <summary>Right after Brace, every frame for your player: the gun turns about the spot on its bore beside the eye, before any hand is placed, so the hands ride along.</summary>
        internal static void SwapShakeStep(Player p)
        {
            if (jolt == Vector3.zero && joltV == Vector3.zero) return;
            if (p == null || !p.IsYourPlayer) return;
            try
            {
                var gun = p.HandsController as Player.FirearmController;
                Transform root = p.ProceduralWeaponAnimation?.HandsContainer?.WeaponRootAnim, eye = ViewTransform(p);
                if (gun == null || root == null || eye == null || swapErrors.Off || !ReferenceEquals(gun, swapGun))
                {
                    jolt = joltV = Vector3.zero;
                    return;
                }
                float left = Mathf.Min(Time.deltaTime, 0.1f);
                while (left > 0f) // small steps: the same at any frame rate
                {
                    float h = Mathf.Min(left, 1f / 240f);
                    left -= h;
                    joltV.x -= (TipRate * TipRate * jolt.x + 2f * TipRate * joltV.x) * h;
                    joltV.y -= (TipRate * TipRate * jolt.y + 2f * TipRate * joltV.y) * h;
                    joltV.z -= (RollRate * RollRate * jolt.z + 2f * RollDamping * RollRate * joltV.z) * h;
                    jolt += joltV * h;
                }
                if (jolt.sqrMagnitude < 1e-5f && joltV.sqrMagnitude < 1e-3f)
                {
                    jolt = joltV = Vector3.zero;
                    return;
                }
                Vector3 forward = gun.WeaponDirection.normalized, muzzle = gun.FireportPosition;
                if (forward == Vector3.zero) return;
                Vector3 pivot = muzzle - forward * Vector3.Dot(muzzle - eye.position, forward), right = Vector3.Cross(eye.up, forward).normalized;
                root.RotateAround(pivot, right, jolt.x);
                root.RotateAround(pivot, Vector3.Cross(forward, right), jolt.y);
                root.RotateAround(pivot, forward, jolt.z);
            }
            catch (Exception error)
            {
                jolt = joltV = Vector3.zero;
                swapErrors.Fault(error);
            }
        }

        private const float OnHandguard = 0.01f; // m from its hold that count as holding (dev log only)

        /// <summary>The right hand bone on the handguard: the left hand's hold there, mirrored about the gun.</summary>
        private static void Support(Player p, float distance2Camera, float taken, out Vector3 pos, out Quaternion rot, out Vector3 outward, out Vector3 up)
        {
            HoldPose(p, distance2Camera, out Vector3 leftPos, out Quaternion leftRot);
            Vector3 forward = swapGun.WeaponDirection.normalized, bore = swapGun.FireportPosition;
            up = Vector3.ProjectOnPlane(swapRoot.TransformDirection(swapUpLocal), forward).normalized;
            Vector3 left = Vector3.Cross(forward, up).normalized;
            outward = -left;
            Vector3 centre = leftPos + leftRot * swapCentre;
            centre -= 2f * Vector3.Dot(centre - bore, left) * left;
            Vector3 fingers = Mirrored(leftRot * swapForward, left), palm = Mirrored(leftRot * swapNormal, left);
            float roll = Settings.SwapRoll;
            if (Mathf.Abs(roll) > 0.01f)
            {
                Quaternion turn = Quaternion.AngleAxis(-roll, forward); // about the handguard, a little under the bore; + = the palm further under it
                Vector3 middle = bore - up * 0.015f;
                centre = middle + turn * (centre - middle);
                fingers = turn * fingers;
                palm = turn * palm;
            }
            centre += forward * (Settings.SwapForward / 1000f) + up * (Settings.SwapUp / 1000f) - palm * (Settings.SwapOff / 1000f + SwapLift * (1f - taken));
            Quaternion root = Quaternion.LookRotation(fingers, palm) * Quaternion.Inverse(swapRig.PalmBasisLocal);
            Vector3 rootPos = centre - root * Vector3.Scale(swapRig.PalmCentreLocal, swapRig.Poser.transform.lossyScale);
            swapRig.IkBonePose(rootPos, root, out pos, out rot);
        }

        private static Vector3 Mirrored(Vector3 v, Vector3 across) => v - 2f * Vector3.Dot(v, across) * across; // (5.0 has no Vector3.Reflect)

        /// <summary>As the right hand's fingers on every move (HoldRightFingers): off the grip loose, closing from about half way, the trigger finger home last.</summary>
        private static void SwapFingers(float taken)
        {
            if (!swapRig.FingersHeld) swapRig.HoldFingers();
            float form = ShapeAt(swapShare, RightShapeFrom) * Mathf.Lerp(SwapLoose, 1f, taken);
            float index = swapBeen ? Ease(swapGone / Mathf.Max(0.0001f, Settings.TriggerFingerBack / 1000f)) : AtOnce(swapShare / LooseBy);
            float others = AtOnce(swapShare / (swapBeen ? FingersGripFrom : LooseBy));
            Transform[] bones = swapRig.CopyBones;
            for (int i = 1; i < bones.Length; i++)
            {
                Quaternion q = Quaternion.Slerp(swapLoose[i], swapPosed[i], form);
                float free = swapIndex[i] ? index : others;
                bones[i].localRotation = free < 1f ? Quaternion.Slerp(GripFinger(swapRig.Poser, i), q, free) : q;
            }
            swapRig.RootFromIkBone(swapPos, swapRot, out Vector3 pos, out Quaternion rot);
            swapRig.Root.SetPositionAndRotation(pos, rot);
        }

        /// <summary>The handguard is a long way for the right arm: the shoulder comes forward as far as it takes (or by its F12 slider, if that is more).</summary>
        private static void SwapShoulder(Player p, Vector3 hold, float blend)
        {
            IKSolverLimb s = RightSolver(p);
            if (s == null || p.MovementContext == null || p.MovementContext.IsInMountedState)
            {
                UndoRightShoulder();
                return;
            }
            UndoRightShoulder();
            Vector3 shoulder = s.bone1.transform.position, way = hold - shoulder;
            float arm = Vector3.Distance(shoulder, s.bone2.transform.position) + Vector3.Distance(s.bone2.transform.position, s.bone3.transform.position);
            float reach = arm * SwapReach, along = Vector3.Dot(way, ArmFrame(p) * Vector3.forward), aside = way.sqrMagnitude - along * along;
            float need = way.magnitude <= reach ? 0f : aside >= reach * reach ? SwapShoulderMost : along - Mathf.Sqrt(reach * reach - aside);
            float want = Mathf.Max(Settings.RightShoulderForward / 1000f, Mathf.Min(need, SwapShoulderMost));
            MoveRightShoulder(p, s, want * blend, hold);
            swapNeed = need;
        }

        private static float swapNeed;

        /// <summary>The game's arm step of 4.1.6 (IkProcess postfix): the right hand's goal is ours.</summary>
        private static void AimSwapArm(Player p)
        {
            if (!SwapAway || p != swapPlayer) return;
            try
            {
                IKSolverLimb s = RightSolver(p);
                if (s == null || Mathf.Abs(s.IKPositionWeight) <= float.Epsilon) return; // EFT skipped this hand
                s.SetIKPosition(swapPos);
                s.SetIKRotation(swapRot);
            }
            catch (Exception error)
            {
                DropSwap();
                swapErrors.Fault(error);
            }
        }

        private static void ReportSwap()
        {
            if (!swapMove || editing) return;
            Log($"[hand swap] {(swapLogged ? "" : "called off before the right hand had the handguard; ")}both hands home after {Time.time - swapBegan:0.00} s; the handguard was without a hand for {swapBare:0.00} s, both held it together for {swapBoth:0.00} s");
        }

        private static void HomeSwap(bool over)
        {
            swapShare = 0f;
            swapBeen = false;
            swapTouch = Touch.Grip;
            swapRig?.ReleaseFingers();
            UndoRightShoulder();
            if (!over) return;
            swapMove = swapStay = swapQuick = false;
        }

        /// <summary>The right hand is the game's at once (another gun, the raid over, an error).</summary>
        private static void DropSwap()
        {
            HomeSwap(true);
            swapPosed = null;
        }

        /// <summary>Plugin.Update: a change of hands left over from a player that is gone or no longer updated.</summary>
        private static void TickSwap()
        {
            if ((swapMove || swapShare > 0f) && (swapPlayer == null || Time.time - swapStepAt > 1f)) DropSwap();
        }
    }
}
