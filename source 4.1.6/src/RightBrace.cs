using System;
using EFT;
using EFT.Animations;
using HarmonyLib;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// 1.5.0 (dev 0.9.123, user 2026-12-21): while the RIGHT hand is off the grip, the left hand holds the gun hard in the
    /// shoulder: it sits a little closer than usual and its natural sway (breathing, tremor) is gone.
    /// A quick shove back that goes a little too far, bounces and settles, like the end of a magazine reload (0.9.148 - 150 had a
    /// snap and three dense shakes instead: "too much like a slingshot", user 2026-12-23; kept in work/kept-effects).
    /// Since 0.9.148 nothing waits: the right hand leaves the trigger as the gun starts to go back (it waited 0.4 s), and the
    /// left hand starts to ease off as the right one starts for home (it waited until the grip was taken).
    /// Order: right stance (StanceSupport.Right) - pull in and right hand off - its work - ease off and right hand home - the
    /// stance from before (not until the right hand is back: the gun swings then).
    ///
    /// How: a damped spring (braceX: 0 = usual, 1 = pulled in) moves HandsContainer.WeaponRootAnim along the barrel in an
    /// IkProcess prefix after Stance Overhaul has put the gun in place and before any hand is placed, so both hands ride
    /// along. The game sets that transform anew every frame (ApplyPosition), so nothing adds up. Its aiming camera has been
    /// worked out by then, so aiming too the gun really comes closer; straight along the barrel, so the sight stays on line.
    /// The right hand in the air does not bounce along (OffTheBounce): it goes by calmX, the same pull without the bounce.
    /// Tilt (0.9.153, user 2026-12-23): BOSS XE and BRAVO5 are worked at their left. While pulled in the gun also rolls about
    /// its bore, left side up, so the lever comes to stand at the upper left (Stance Overhaul's Active Aim the other way round).
    /// The hand's pose and way belong to the gun, so they stay as they are; the wrist bends far less (51 deg upright, 18 at 40).
    /// The bore stays on its line, so shots go where they went. Its own spring without bounce; the hand on the grip rolls along.
    /// Sway: BreathEffector.Process and HandShakeEffector.Process are skipped for this gun; the hands' own spring then
    /// carries the gun to rest, and back into sway afterwards, without a jump. Walking bob and mouse lag are left alone.
    /// </summary>
    internal static partial class HandDriver
    {
        private const float PullDamping = 0.36f;  // about 30% too far, then back
        private const float OffGrip = 0.04f;      // m from the grip at which the right hand no longer bounces with the gun
        private const float EaseDamping = 0.85f;  // eases out, hardly any bounce
        private const float SettleFactor = 3.9f;  // a damped spring is within 2% after 3.9 / (damping x frequency)
        private const float CalmFactor = 5.8f;    // one that just does not bounce (damping 1): after 5.8 / frequency

        private static float braceX, braceV;
        private static float calmX, calmV;
        private static float tiltX, tiltV;           // 0 = upright, 1 = tilted by the F12 angle
        private static bool rightTilts;              // this move's sight is one of those (PlanRightClear)
        private static float tiltNow;                // deg the gun is rolled this frame, about the line tiltPivot + tiltAxis
        private static Vector3 tiltPivot, tiltAxis;
        private static AccessTools.FieldRef<Player, Transform[]> elbowBends;
        private static bool elbowBendsSought, tiltElbowLogged;
        private static readonly string[] TiltedSights = { "boss_xe", "bravo5" }; // in the sight's name, so other colours count too
        private static Vector3 bounce;               // m, how far this frame's bounce has the gun off the calm pull
        private static bool braceWanted;
        private static float braceSince;
        private static Player.FirearmController braceGun;
        private static ProceduralWeaponAnimation bracePwa;
        private static readonly ErrorGate braceErrors = new ErrorGate("pulling the gun in");
        // For the log line per brace
        private static float braceFarthest, braceSwayBefore, braceSwayStill, braceMetAt, braceHandThen;
        private static int swaySkipped;

        /// <summary>The right hand works the scope (not while posing: the editor leaves the stance alone).</summary>
        internal static bool RightHandOut => (side == HandSide.Right && phase != Phase.Idle && phase != Phase.Planning && !editing) || SwapOn;

        /// <summary>The right hand's work is done, it is on its way home and the gun eases off: from here on the stance may change (user 2027-01-01: no
        /// need to wait until it has the trigger). Not with a shot waiting for that hand.</summary>
        internal static bool GunEasesOff => !braceWanted && !fireWaiting && (side == HandSide.Right ? RightGoingHome : swapMove && !swapStay);

        /// <summary>The right hand works or is about to go again: the old stance waits. Not for the hand on its way home and the gun easing off: that
        /// goes on while the stance comes back (0.9.137, user 2026-12-22: no pause between the two stances).</summary>
        internal static bool RightHandBusy => ((phase != Phase.Idle || SwapAway) && !GunEasesOff) || LeavingAim || waiting.Count > 0 || RightStillShooting ||
            (!Mathf.Approximately(replayZoom, 0f) && Time.time - rightScrollAt < 1f);

        private static float rightScrollAt; // a scroll was handed back to its scope then (not taken within 1 s: forgotten here)

        private static bool BraceOn => braceWanted || Mathf.Abs(braceX) > 0.01f || Mathf.Abs(braceV) > 0.2f || Mathf.Abs(calmX) > 0.01f || Mathf.Abs(tiltX) > 0.002f;

        private static bool IsTilted(ScopeTarget t) => t != null && t.Kind == PartKind.Lever && t.ScopeName != null &&
            Array.Exists(TiltedSights, n => t.ScopeName.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0);

        /// <summary>Start of a right-hand move: is this a sight the gun is tilted for?</summary>
        private static void PlanTilt()
        {
            rightTilts = side == HandSide.Right && !rightBehind && IsTilted(target);
            if (rightTilts && !editing) Log($"[right hand] {target.ScopeName}: worked at its left, the gun is tilted {Settings.BraceTilt:0} deg (left side up) meanwhile");
        }

        /// <summary>Step, Reach: the hand still stays on the grip (F12, 0 = it leaves as the gun starts to go back).</summary>
        private static bool BraceComing => side == HandSide.Right && braceWanted && weight <= 0f && Time.time - braceSince < Settings.BraceHandAfter;

        /// <summary>The right hand is on its way home for good: the left one eases off. Another scope command follows at once: it holds on.</summary>
        private static bool RightGoingHome => phase == Phase.Return && waiting.Count == 0 && queuedPresses == 0;

        /// <summary>
        /// A request for the right hand whose turn has come, just before the move starts. True = the gun is in a stance the
        /// right hand is not used in: it goes to idle first and replay brings the request back.
        /// </summary>
        private static bool RightStanceFirst(Player.FirearmController fc, ScopeTarget t, Action replay)
        {
            if (Settings.HandToUse != HandSide.Right || Settings.Posing) return false;
            if (LeftOnly(t)) // the left hand after all: only Short Stock is in its way
            {
                if (!Settings.LowerShortStock.Value || !StanceSupport.InShortStockHip(fc)) return false;
                StanceSupport.BeginLowering(fc, () =>
                {
                    if (TryGetMainController(out _, out Player.FirearmController gun) && ReferenceEquals(gun, fc)) replay();
                });
                return true;
            }
            if (RightLeavesAim(fc, t, replay)) return true; // aiming, and the hand has to pass between the sight and the face or the gun is tilted for it (src/RightAim.cs)
            if (!StanceSupport.RightNeedsIdle(fc)) return false;
            StanceSupport.BeginRight(fc, () =>
            {
                if (TryGetMainController(out _, out Player.FirearmController now) && now == fc) replay();
            });
            return true;
        }

        /// <summary>Short Stock is one of those stances: the right hand's own way handles it (unless its F12 toggle is off).</summary>
        private static bool RightHandlesShortStock => Settings.HandToUse == HandSide.Right && Settings.LowerShortStock.Value && !Settings.Posing;

        /// <summary>IkProcess prefix (after Stance Overhaul, before the hands), every frame for your player.</summary>
        internal static void Brace(Player p)
        {
            if (braceErrors.Off || p == null || !p.IsYourPlayer) return;
            tiltNow = 0f;
            try
            {
                var gun = p.HandsController as Player.FirearmController;
                ProceduralWeaponAnimation pwa = p.ProceduralWeaponAnimation;
                Transform root = pwa?.HandsContainer?.WeaponRootAnim;
                if (gun == null || root == null || !ReferenceEquals(gun, braceGun))
                {
                    braceGun = gun; // another gun (or none): nothing carried over
                    BraceGone();
                    braceWanted = false;
                    if (gun == null || root == null) { bracePwa = null; return; }
                }
                bracePwa = pwa;
                bool away = side == HandSide.Right ? phase != Phase.Idle && phase != Phase.Planning && !RightGoingHome : SwapPullsIn; // changed hands (src/HandSwap.cs): until the right one starts for the grip
                bool want = Settings.BraceOn && Settings.Active && away && p == player && ReferenceEquals(gun, controller) && !gunTookHand && !p.IsSprintEnabled &&
                    p.MovementContext != null && !p.MovementContext.IsInMountedState;
                float sway = pwa.HandsContainer.HandsRotation != null ? pwa.HandsContainer.HandsRotation.Current.magnitude : 0f;
                if (want && !braceWanted)
                {
                    braceSince = Time.time;
                    braceFarthest = 0f;
                    swaySkipped = 0;
                    braceSwayBefore = sway;
                    braceSwayStill = braceMetAt = -1f;
                }
                else if (!want && braceWanted)
                {
                    Log($"[right hand] gun was pulled in for {Time.time - braceSince:0.00} s: held at {braceX * Settings.BraceDistance:0.0} mm, at most " +
                        $"{braceFarthest * Settings.BraceDistance:0.0} mm, tilted {tiltX * Settings.BraceTilt:0} deg; in the shoulder after {braceMetAt:0.000} s, the right hand {braceHandThen * 100f:0}% on its way then; " +
                        $"sway {braceSwayBefore:0.00} deg before, {braceSwayStill:0.00} deg when the hand arrived (game sway skipped {swaySkipped} times); now easing off, the hand {(swapMove ? swapShare : weight) * 100f:0}% out");
                }
                braceWanted = want;
                if (!BraceOn)
                {
                    BraceGone();
                    return;
                }

                float damping = want ? PullDamping : EaseDamping;
                float time = Mathf.Max(0.05f, want ? Settings.BraceInTime : Settings.BraceOutTime);
                float speed = SettleFactor / (damping * time), calm = CalmFactor / time, to = want ? 1f : 0f, tilt = want && rightTilts ? 1f : 0f;
                float left = Mathf.Min(Time.deltaTime, 0.1f);
                while (left > 0f) // small steps: the same shove at any frame rate
                {
                    float h = Mathf.Min(left, 1f / 240f);
                    left -= h;
                    braceV += (speed * speed * (to - braceX) - 2f * damping * speed * braceV) * h;
                    braceX += braceV * h;
                    calmV += (calm * calm * (to - calmX) - 2f * calm * calmV) * h;
                    calmX += calmV * h;
                    tiltV += (calm * calm * (tilt - tiltX) - 2f * calm * tiltV) * h;
                    tiltX += tiltV * h;
                    if (want && braceMetAt < 0f && braceX >= 0.95f)
                    {
                        braceMetAt = Time.time - braceSince;
                        braceHandThen = swapMove ? swapShare : weight;
                    }
                }
                if (want && braceX > braceFarthest) braceFarthest = braceX;
                if (want && braceSwayStill < 0f && (phase == Phase.Hold || phase == Phase.Act || (swapMove && weight > 0f))) braceSwayStill = sway; // our own jolts there come after

                Vector3 barrel = gun.WeaponDirection;
                if (barrel.sqrMagnitude < 0.5f) return;
                Vector3 back = barrel.normalized * (-Settings.BraceDistance / 1000f);
                // About the bore line, so the barrel stays where it points; + turns right to up in Unity, so - is left side up.
                if (Mathf.Abs(tiltX) > 0.002f)
                {
                    tiltPivot = gun.FireportPosition;
                    tiltAxis = barrel.normalized;
                    tiltNow = Settings.BraceTilt * tiltX;
                    root.RotateAround(tiltPivot, tiltAxis, -tiltNow);
                }
                root.position += back * braceX;
                bounce = back * (braceX - calmX);
            }
            catch (Exception error)
            {
                braceWanted = false;
                BraceGone();
                braceErrors.Fault(error);
            }
        }

        private static void BraceGone()
        {
            braceX = braceV = calmX = calmV = tiltX = tiltV = 0f;
            bounce = Vector3.zero;
        }

        /// <summary>
        /// The spot the right elbow bends towards belongs to the weapon model: tilted with the gun it would come down and in, and
        /// the wrist would stay as bent as with the gun upright (51 deg; elbow left where it was: 18). So it is turned back.
        /// </summary>
        private static bool ElbowStaysUp(Player p, ref Vector3 goal)
        {
            if (Mathf.Abs(tiltNow) < 0.05f) return false;
            if (!elbowBendsSought)
            {
                elbowBendsSought = true;
                try { elbowBends = AccessTools.FieldRefAccess<Player, Transform[]>("_elbowBends"); }
                catch (Exception error) { Log("[right hand] no _elbowBends in this game version, the elbow tilts with the gun: " + error.Message); }
            }
            Transform root = p.ProceduralWeaponAnimation?.HandsContainer?.WeaponRootAnim;
            Transform[] bends = elbowBends != null ? elbowBends(p) : null;
            bool rides = root != null && bends != null && bends.Length > 1 && bends[1] != null && bends[1].IsChildOf(root);
            if (!tiltElbowLogged) Log($"[right hand] the elbow's bend spot {(rides ? "is on the gun: turned back while the gun is tilted" : "is not on the gun: nothing to turn back")}");
            tiltElbowLogged = true;
            if (rides) goal = tiltPivot + Quaternion.AngleAxis(tiltNow, tiltAxis) * (goal - tiltPivot);
            return rides;
        }

        /// <summary>The right hand's target is worked out on the gun as it stands now, bounce and all: off the grip it does not bounce along.</summary>
        private static void OffTheBounce(ref Vector3 pos)
        {
            if (editing || !BraceOn) return;
            pos -= bounce * (Ease(rightGone / OffGrip) * Ease((rightWhole - rightGone) / OffGrip)); // on the part it holds on to the gun again
        }

        /// <summary>BreathEffector / HandShakeEffector.Process prefix: true = this gun is held still, no sway this frame.</summary>
        internal static bool SwayStopped(object effector)
        {
            if (!braceWanted || bracePwa == null) return false;
            try
            {
                return StopSway(effector);
            }
            catch (Exception error) // asked every frame: the gun sways as it always does, and after too many of these it stays so
            {
                braceWanted = false;
                braceErrors.Fault(error);
                return false;
            }
        }

        private static bool StopSway(object effector)
        {
            bool breath = ReferenceEquals(effector, bracePwa.Breath);
            if (!breath && !ReferenceEquals(effector, bracePwa.HandShakeEffector)) return false;
            swaySkipped++;
            // The part of the sway they put straight on the gun (no spring behind it): eased out as they ease it in.
            var recoil = breath ? bracePwa.Shootingg?.CurrentRecoilEffect?.HandRotationRecoilEffect : null;
            if (recoil != null) recoil.Offset = Vector3.Lerp(recoil.Offset, Vector3.zero, 1f - Mathf.Exp(-10f * Time.deltaTime));
            return true;
        }
    }
}
