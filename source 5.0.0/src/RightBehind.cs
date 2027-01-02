using EFT;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// 1.5.0 (dev 0.9.151, user 2026-12-23): sights worked at their LOWER LEFT with the right hand (Specter DR, Epic
    /// Specter 1.5-6, PS-320: lever). His own Specter DR pose shows how: the hand goes BETWEEN the
    /// sight and you, palm forward, fingers to the left, thumb down, elbow out and up, as Wing Chun's Bong Sau. Thumb and
    /// index pinch the lever's end. (0.9.151 had the Aimpoint CS cover here too, thumb from behind; 0.9.152, user: index finger
    /// from the gun's right instead, the usual elbow, no lens cover goes this way.)
    /// It is told by the pose alone (a lever, fingers across, palm forward), so it holds for any such sight. It
    /// brings: this way there and back, its own elbow slider (src/RightArm.cs), no aiming meanwhile (src/RightAim.cs).
    /// The way: out and up beside the gun, over the back of the sight and down onto the part, not past the eye (a lower way
    /// behind the sight came within 12 to 70 mm of it; this one keeps about 100, with the gun pulled in 20 mm). From the grip (palm left) to
    /// there (palm forward, thumb down) the hand turns about 180 degrees, where the shortest way may go either way round: it
    /// is always the one a forearm can do, palm down half way. One set of numbers, tried outside the game on all three sights
    /// and his gun, on 0 / 18 / 36 mm risers and from both ends of the levers.
    /// </summary>
    internal static partial class HandDriver
    {
        // Metres along the gun's own right, up and muzzle: the two inner points of the curve, from the grip and from the hand on the part.
        private static readonly Vector3 BehindLeave = new Vector3(0.255f, 0.127f, 0.018f), BehindLand = new Vector3(-0.03f, 0.17f, -0.069f);
        private static readonly ClearWay BehindWay = new ClearWay { Tilt = 0f, Open = 18f, From = 0.26f, Turn = 1f, Shape = 0.283f, Pronate = true };
        private const float BehindTurns = 0.3f;       // of the lever's angle the hand turns itself; thumb and index go all of it
        private const float BehindAcross = 0.6f, BehindPalm = 0.5f;

        private static bool rightBehind;              // this move goes that way

        // 0.9.154 (user 2026-12-23, BRAVO5: "the right hand sometimes goes through the sight and the gun, there and back"): his
        // own BRAVO5 and BOSS XE poses stand over the receiver behind the sight, fingers forward, the wrist over or left of the
        // bore. The plain way went straight from the grip to there, so through the receiver, the charging handle and the sight.
        // This one goes up beside the gun and over it, the fingers lifted, and down onto the lever; turning all the way, no hook.
        // Found and tried outside the game on both sights and his gun, on 0 / 18 / 36 mm risers, from both ends of the BRAVO5's
        // lever: nothing deeper than the pose itself, about 95 mm from the eye (his BRAVO5 pose stands at 95).
        private static readonly Vector3 OverGunLeave = new Vector3(0.18f, 0.189f, -0.041f), OverGunLand = new Vector3(0.034f, 0.046f, 0.013f);
        private static readonly ClearWay OverGunWay = new ClearWay { Tilt = 26.7f, Open = 0f, From = 0f, Turn = 1f, Shape = 0.322f, Pronate = true };
        private static bool rightOverGun;             // this move goes that way
        private static Transform behindRoot;          // the gun's root: which way is up on the gun itself
        private static Vector3 behindUp;

        /// <summary>Does this part's right-hand pose stand behind the sight?</summary>
        private static bool GoesBehind(ScopeTarget t)
        {
            if (t == null || t.Kind != PartKind.Lever) return false;
            SavedPose pose = PoseStore.Find(t, HandSide.Right, out _);
            return pose != null && PalmForward(pose.Values);
        }

        /// <summary>The same from the pose's numbers alone (PoseBuilder.Build's angles, on an upright gun).</summary>
        internal static bool PalmForward(float[] v)
        {
            if (v == null || v.Length < 6) return false;
            // LookRotation(tangent, inwards) * Euler(v3, -v4, -v5), written out: how far the fingers point left, and the palm forward.
            float sin = Mathf.Sin(v[0] * Mathf.Deg2Rad), cos = Mathf.Cos(v[0] * Mathf.Deg2Rad);
            float sx = Mathf.Sin(v[3] * Mathf.Deg2Rad), cx = Mathf.Cos(v[3] * Mathf.Deg2Rad), sy = Mathf.Sin(-v[4] * Mathf.Deg2Rad), cy = Mathf.Cos(-v[4] * Mathf.Deg2Rad);
            float sz = Mathf.Sin(-v[5] * Mathf.Deg2Rad), cz = Mathf.Cos(-v[5] * Mathf.Deg2Rad);
            float across = -(-cos * cy * cx - sin * -sx);          // the hand's right is along the gun, it adds nothing sideways
            float palm = -(-sz * cy + cz * sx * sy);               // up x forward = towards the eye
            return across > BehindAcross && palm > BehindPalm;
        }

        private static bool StandsBehind(Player p)
        {
            if (side != HandSide.Right || target == null || target.Kind != PartKind.Lever || plan == null || plan.Anchor == null ||
                rig == null || !rig.FingersFound || !GunFrame(p, out _, out _, out Vector3 outward)) return false;
            Quaternion root = plan.Anchor.rotation * plan.RootRot;
            return -Vector3.Dot(root * rig.ForwardLocal, outward) > BehindAcross && Vector3.Dot(root * rig.NormalLocal, controller.WeaponDirection.normalized) > BehindPalm;
        }

        /// <summary>Start of a right-hand move (PlanRightClear).</summary>
        private static void PlanBehind(Player p, Transform weaponRoot)
        {
            behindRoot = weaponRoot;
            rightBehind = StandsBehind(p);
            elbowBehind = rightBehind || (side == HandSide.Right && GoesBehind(target)) ? 1f : 0f;
            if (rightBehind && !editing) Log($"[right hand] {target.Name}: palm forward, between the sight and you; elbow slider {RightElbowSlider:0} mm");
        }

        /// <summary>On the lever: the pinching fingertips go with its end, the hand itself turns less (a wrist has no 35 degrees left there).</summary>
        private static void RideBehind(Vector3 pivot, Quaternion turn, ref Vector3 pos, ref Quaternion rot, ref Vector3 approach)
        {
            Quaternion little = Quaternion.Slerp(Quaternion.identity, turn, BehindTurns);
            Vector3 pinch = plan.Anchor.TransformPoint(plan.PinchLocal);
            pos = pivot + turn * (pinch - pivot) + little * (pos - pinch);
            rot = little * rot;
            approach = little * approach;
        }

        /// <summary>The way there as rightCurve; up / outward from GunFrame lean towards a part at the side, these numbers are for the gun's own.</summary>
        private static float BuildBehindCurve(Vector3 grip, Vector3 part, Vector3 up, Vector3 outward, Vector3 leave, Vector3 land)
        {
            Vector3 forward = controller.WeaponDirection.normalized;
            if (behindRoot != null)
            {
                Vector3 best = up;
                float most = 0.85f; // the lean is 22 degrees at most (0.93), its other axes are 68 or more off
                for (int i = 0; i < 3; i++)
                {
                    Vector3 across = Vector3.ProjectOnPlane(i == 0 ? behindRoot.right : i == 1 ? behindRoot.up : behindRoot.forward, forward);
                    if (across.sqrMagnitude < 0.5f) continue;
                    across.Normalize();
                    float with = Vector3.Dot(across, up);
                    if (Mathf.Abs(with) <= most) continue;
                    most = Mathf.Abs(with);
                    best = with > 0f ? across : -across;
                }
                outward = Quaternion.FromToRotation(up, best) * outward;
                up = best;
            }
            behindUp = up;
            return FillRightCurve(grip, grip + outward * leave.x + up * leave.y + forward * leave.z,
                part + outward * land.x + up * land.y + forward * land.z, part);
        }

        /// <summary>From the grip's angle to the part's, share u of it, the way round on which the palm faces down half way.</summary>
        private static Quaternion Pronated(Quaternion grip, Quaternion part, float u)
        {
            (part * Quaternion.Inverse(grip)).ToAngleAxis(out float angle, out Vector3 axis);
            if (float.IsNaN(axis.x) || axis.sqrMagnitude < 0.5f) return Quaternion.Slerp(grip, part, u);
            if (angle > 180f) angle -= 360f;
            rig.RootFromIkBone(Vector3.zero, Quaternion.AngleAxis(angle * 0.5f, axis) * grip, out _, out Quaternion half);
            if (Vector3.Dot(half * rig.NormalLocal, behindUp) > 0f) angle += angle > 0f ? -360f : 360f;
            return Quaternion.AngleAxis(angle * u, axis) * grip;
        }
    }
}
