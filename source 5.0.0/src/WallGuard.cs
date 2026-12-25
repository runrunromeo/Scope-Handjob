using System;
using EFT;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// Gun pushed back by a wall (user 2026-12-06). The game measures every frame how deep the gun would go into a wall
    /// (FirearmController.OverlapValue, metres) and stops aiming beyond EFTHardSettings.STOP_AIMING_AT; its pushed-back
    /// pose (ProceduralWeaponAnimation.TurnAway.OverlapValue, 0..1) is full at about 0.5 m, the gun against the body.
    /// Stance Overhaul's Patrol stance clears the push (its WeaponOverlapping prefix sets the overlap to 0 there).
    /// Three states for scope / sight use:
    ///   Clear       - not pushed, or pushed but still able to aim: as usual.
    ///   NoAds       - pushed so far it cannot aim, or only flickers in and out of aim (AdsMargin short of the game's
    ///                 limit, or the game just broke off aiming because of the wall): refused; with Stance Overhaul (not in
    ///                 Short Stock) Patrol stance first, the change, then the stance from before.
    ///   AgainstBody - pushed all the way: refused, Stance Overhaul or not.
    /// </summary>
    internal static class WallGuard
    {
        internal enum State { Clear, NoAds, AgainstBody }

        internal static State Check(Player.FirearmController fc, out string detail)
        {
            detail = "";
            if (fc == null) return State.Clear;
            Player p = HandDriver.HandsOwnerOf(fc);
            var pwa = p != null ? p.ProceduralWeaponAnimation : null;
            if (pwa == null || pwa.TurnAway == null) return State.Clear;
            if (p.MovementContext != null && p.MovementContext.IsInMountedState) return State.Clear; // mounted: the game ignores it too

            float depth = fc.OverlapValue, stop = StopAimingAt(), turned = pwa.TurnAway.OverlapValue;
            bool interrupted = fc.AimingInterruptedByOverlap;
            detail = $" (gun {depth * 1000f:0} mm into the wall, game stops aiming at {stop * 1000f:0} mm, refused from " +
                $"{(stop - Settings.WallAdsMargin) * 1000f:0} mm; pushed-back pose {turned * 100f:0}% (against the body from " +
                $"{Settings.WallAgainstBodyAt * 100f:0}%); aim broken off by the wall: {(interrupted ? "yes" : "no")}; aiming: {(fc.IsAiming ? "yes" : "no")})";
            if (turned >= Settings.WallAgainstBodyAt) return State.AgainstBody;
            if (depth > 0.02f && (depth >= stop - Settings.WallAdsMargin || interrupted)) return State.NoAds;
            return State.Clear;
        }

        private const float RoomHysteresis = 0.05f; // m: room again only this much short of the refuse depth

        // The game's own wall line (FirearmController.WeaponOverlapping / OverlapLn): from the hands (HandsContainer.
        // HandsPosition through WeaponRootAnim's parent, or WeaponRootAnim itself in left stance) to WeaponLn along
        // -WeaponRoot.up; no hit there: from the body's axis at that height out to the hands (hit = all the way in).
        // User 2026-12-06: copy it when Patrol stance begins (the gun still raised), kept relative to the eye, and
        // measure with the game's own OverlapLn from there while in Patrol (Stance Overhaul clears the real depth).
        private static bool lineKept;
        private static Vector3 lineOrigin, lineUp; // in the camera's space
        // The gun's length as the line was kept: Stance Overhaul changes FirearmController.WeaponLn per stance
        // (WeaponLengthPatch), so in Patrol the live value may not be the raised gun's.
        private static float lineLength;
        private static bool lengthNoted;

        // The frame the line is kept in (user 2026-12-06: free look turns the camera, not the gun). Position: the eye
        // (free look moves it a few centimetres); rotation: the aim (MovementContext.Rotation: x = yaw, y = pitch),
        // which free look leaves alone. The pitch's sign is matched to the camera when the line is kept.
        private static float pitchSign = 1f;

        private static Quaternion Aim(MovementContext mc) => Quaternion.Euler(pitchSign * mc.Rotation.y, mc.Rotation.x, 0f);

        private static Vector3 keptCamera, keptPlayer; // places when the line was kept (log: how far they went since)
        // The line turns about the body's upright axis at eye height (as kept): the gun turns with the head, not the feet.
        private static float anchorHeight;
        private static Vector3 Anchor(Player p) => p.Position + Vector3.up * anchorHeight;
        private static float patrolLogAt;

        /// <summary>Log: the measure now, how far the camera looks off the aim (free look), how far it moved since.</summary>
        internal static string Describe(Player p, Player.FirearmController fc)
        {
            Camera cam = Camera.main;
            if (p == null || fc == null || cam == null || p.MovementContext == null) return "";
            RoomAgain(p, fc, out float depth);
            float look = Vector3.Angle(Aim(p.MovementContext) * Vector3.forward, cam.transform.forward);
            return $"measure {depth * 1000f:0} mm (room below {(StopAimingAt() - Settings.WallAdsMargin - RoomHysteresis) * 1000f:0} mm, " +
                $"against the body from {FullPushDepth * Settings.WallAgainstBodyAt * 1000f:0} mm), camera {look:0} deg off the aim " +
                $"(free look), camera moved {Vector3.Distance(cam.transform.position, keptCamera) * 1000f:0} mm and the player " +
                $"{Vector3.Distance(p.Position, keptPlayer) * 1000f:0} mm since Patrol began" +
                (lineKept ? "" : ", eye line (game's line not kept)");
        }

        /// <summary>Plugin.Update via StanceSupport.Tick in the wall's Patrol: a Debug Log line every second.</summary>
        internal static void LogPatrol(Player p, Player.FirearmController fc)
        {
            if (Time.time - patrolLogAt < 1f) return;
            patrolLogAt = Time.time;
            HandDriver.Log("wall Patrol: " + Describe(p, fc));
        }

        /// <summary>Pick the pitch sign that puts the aim frame's forward on the camera's (not free looking now).</summary>
        private static float MatchPitch(MovementContext mc, Transform cam)
        {
            float best = 1f, bestAngle = float.MaxValue;
            foreach (float sign in new[] { 1f, -1f })
            {
                float angle = Vector3.Angle(Quaternion.Euler(sign * mc.Rotation.y, mc.Rotation.x, 0f) * Vector3.forward, cam.forward);
                if (angle < bestAngle) { bestAngle = angle; best = sign; }
            }
            pitchSign = best;
            return bestAngle;
        }

        /// <summary>The game's line now, in world space (the gun as it is held now). False: not available.</summary>
        private static bool GameLine(Player p, Player.FirearmController fc, out Vector3 origin, out Vector3 up)
        {
            origin = up = Vector3.zero;
            var hands = p?.ProceduralWeaponAnimation?.HandsContainer;
            Transform anim = hands != null ? hands.WeaponRootAnim : null;
            if (anim == null || fc.WeaponRoot == null) return false;
            bool left = p.MovementContext != null && p.MovementContext.LeftStanceEnabled;
            Transform frame = left ? anim : anim.parent;
            if (frame == null) return false;
            origin = frame.TransformPoint(hands.HandsPosition.Get());
            up = fc.WeaponRoot.up;
            return true;
        }

        /// <summary>BeginPatrol, the gun still raised: keep the game's line relative to the eye; log it against the game.</summary>
        internal static void KeepLine(Player p, Player.FirearmController fc)
        {
            lineKept = lengthNoted = false;
            Camera cam = Camera.main;
            if (p == null || fc == null || cam == null) return;
            try
            {
                if (p.MovementContext == null || !GameLine(p, fc, out Vector3 origin, out Vector3 up)) return;
                float off = MatchPitch(p.MovementContext, cam.transform);
                Quaternion inverse = Quaternion.Inverse(Aim(p.MovementContext));
                // From the player's own place, not the camera (0.9.82, user: entering Patrol moved the camera ~28 mm forward,
                // so the line read ~28 mm deeper); stance changes and free look leave the player's place alone.
                anchorHeight = Vector3.Dot(cam.transform.position - p.Position, Vector3.up);
                lineOrigin = inverse * (origin - Anchor(p));
                lineUp = inverse * up;
                lineLength = fc.WeaponLn;
                lineKept = lineLength > 0f;
                keptCamera = cam.transform.position;
                keptPlayer = p.Position;
                patrolLogAt = Time.time;
                bool withPlayer = false;
                float mine = fc.OverlapLn(origin, fc.WeaponLn, ref withPlayer, (UnityEngine.Vector3)up);
                HandDriver.Log($"wall: the game's line kept for Patrol stance, in the aim's frame (copy measures {mine * 1000f:0} mm, " +
                    $"the game {fc.OverlapValue * 1000f:0} mm; aim vs camera {off:0} deg{(off > 10f ? ": free looking now?" : "")})");
            }
            catch (Exception error)
            {
                HandDriver.Log("wall: the game's line not kept, eye line instead: " + error.Message);
            }
        }

        /// <summary>
        /// In Patrol stance Stance Overhaul clears the game's wall depth, so the depth is measured here: the game's own
        /// line as it was when Patrol began, kept relative to the eye (KeepLine), through the game's own OverlapLn;
        /// without it the gun's length along the eye line (camera forward), the player's own colliders skipped.
        /// </summary>
        internal static bool RoomAgain(Player p, Player.FirearmController fc, out float depth)
        {
            depth = 0f;
            Camera cam = Camera.main;
            if (p == null || fc == null || cam == null || fc.WeaponLn <= 0f) return false;
            if (lineKept && p.MovementContext != null)
            {
                try
                {
                    bool withPlayer = false;
                    Quaternion aim = Aim(p.MovementContext);
                    depth = fc.OverlapLn(Anchor(p) + aim * lineOrigin, lineLength, ref withPlayer, (UnityEngine.Vector3)(aim * lineUp));
                    if (Mathf.Abs(fc.WeaponLn - lineLength) > 0.005f && !lengthNoted)
                    {
                        lengthNoted = true;
                        HandDriver.Log($"wall: in Patrol the gun's length reads {fc.WeaponLn * 1000f:0} mm; the kept {lineLength * 1000f:0} mm is used");
                    }
                    return depth < StopAimingAt() - Settings.WallAdsMargin - RoomHysteresis;
                }
                catch (Exception)
                {
                    lineKept = false; // eye line from now on
                }
            }
            try
            {
                float length = fc.WeaponLn, nearest = length;
                int mask = EFTHardSettings.Instance.WEAPON_OCCLUSION_LAYERS;
                Vector3 ahead = p.MovementContext != null ? Aim(p.MovementContext) * Vector3.forward : cam.transform.forward; // not free look
                RaycastHit[] hits = Physics.RaycastAll(cam.transform.position, ahead, length, mask, QueryTriggerInteraction.Ignore);
                foreach (RaycastHit hit in hits)
                {
                    if (hit.collider == null || hit.collider.transform.IsChildOf(p.gameObject.transform)) continue;
                    if (hit.distance < nearest) nearest = hit.distance;
                }
                depth = length - nearest;
                return depth < StopAimingAt() - Settings.WallAdsMargin - RoomHysteresis;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private const float FullPushDepth = 0.5f; // m: the game's pushed-back pose is full at this depth (TurnAwayEffector)

        /// <summary>
        /// In Patrol stance (the game's depth cleared by Stance Overhaul): would the gun be against the body now? The
        /// eye-line estimate against the depth where the game's pushed-back pose is full, times Against The Body At.
        /// </summary>
        internal static bool AgainstBodyByEye(Player p, Player.FirearmController fc, out float depth)
        {
            RoomAgain(p, fc, out depth);
            return depth >= FullPushDepth * Settings.WallAgainstBodyAt;
        }

        private static float stopAimingAt = -1f;

        /// <summary>EFTHardSettings.STOP_AIMING_AT (metres of overlap), read once.</summary>
        private static float StopAimingAt()
        {
            if (stopAimingAt > 0f) return stopAimingAt;
            try
            {
                stopAimingAt = EFTHardSettings.Instance != null ? EFTHardSettings.Instance.STOP_AIMING_AT : 0.25f;
            }
            catch (Exception)
            {
                stopAimingAt = 0.25f;
            }
            if (stopAimingAt <= 0f) stopAimingAt = 0.25f;
            return stopAimingAt;
        }
    }
}
