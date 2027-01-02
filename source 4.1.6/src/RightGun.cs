using System;
using System.Collections.Generic;
using System.Diagnostics;
using EFT;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// 1.5.0 (dev 0.9.140, user 2026-12-22): the RIGHT hand's way must not go through the gun or its attachments
    /// either, round the gun's right side if need be. Up to 0.9.139 the gun was only a 7 cm wide box just above the barrel
    /// line, and the hand turned from the first moment: its fingers pointed left while the wrist was still beside the
    /// receiver and swept through it (Kobra + 2x on the Radian: from 7 to 25 cm of the way). Now the gun's parts near the
    /// way are read as points (surface, and filled from its left to its right side), and src/RightClear.cs tries the ways
    /// against it.
    ///
    /// Cheap above all (0.9.142, user: "the most important thing is that reading the gun does not cost too much"):
    /// - only on the first flip of a gun + sight + pose; the result (two ways, a few numbers) is kept for the last ones used,
    ///   also when the gun is put away and taken out again (known by its meshes, not by its objects);
    /// - never all at once: about 2 ms a frame. Not done when the hand has to go: it goes the usual first way (which has been
    ///   the chosen one every time so far), and what is worked out counts from the next move on (since 0.9.148 nearly always: the
    ///   hand no longer waits for the gun to be pulled in);
    /// - only what lies in the box the hand moves through (no handguard, muzzle...), nothing hidden inside a bigger part, on a
    ///   5 mm grid (tried on 36 ways past the user's Radian: no clash missed, depth off by at most 1.7 mm);
    /// - not at all while posing.
    /// </summary>
    internal static partial class HandDriver
    {
        private const float GunSkip = 0.08f;       // m from the grip not judged: the hand is letting go of it there
        private const float ClearBudget = 0.002f;  // s per frame
        private const float GunRoom = 0.035f;      // m round the hand on its usual first way: what other ways and thick fingers may reach
        private const float GunGrid = 0.005f;      // m between the points on the gun
        private const int KeptPlans = 16;

        private struct GunPart
        {
            internal MeshRenderer Renderer;
            internal Mesh Mesh;
            internal Bounds Box;                   // in the gun's axes: across, up, along
        }

        /// <summary>One part as a known gun is told by: its mesh and where it sits, gun axes from the sight.</summary>
        private struct PartSpot
        {
            internal int Mesh;
            internal Vector3 At;
        }

        private const float SameSpot = 0.01f;      // m, no rounding to a grid: a part on the edge of a cell would count as moved at random

        private static PointCloud gunBody;         // GunAxes space (right, up, ahead); there only while the ways are worked out
        private static Quaternion gunTurn = Quaternion.identity; // the gun's axes seen from the sight
        private static Vector3 gunLow, gunHigh;    // the box it was read in

        private static IEnumerator<bool> clearJob;
        private static int clearFrames;
        private static double clearLongest, clearTotal, clearLookup, clearReading, clearPoints; // ms, for the log
        private static readonly List<GunPart> gunParts = new List<GunPart>();

        /// <summary>0 to 1, under way from the first moment and slowing down at the end (Ease starts slowly: a finger that hesitates).</summary>
        private static float AtOnce(float t) => Mathf.Sin(Mathf.PI * 0.5f * Mathf.Clamp01(t));

        private static void OpenAll(float deg)
        {
            if (deg <= 0.01f) return;
            foreach (Finger f in rig.Fingers)
                for (int k = 0; k < f.Joints.Length; k++)
                    if (f.CurlAxis[k] != Vector3.zero) f.Joints[k].localRotation = Quaternion.AngleAxis(-deg, f.CurlAxis[k]) * f.Joints[k].localRotation;
        }

        /// <summary>World -> right, up, ahead of the gun, metres from the sight. Rigid with the gun.</summary>
        private static Matrix4x4 ToGun() => Matrix4x4.TRS(plan.Flip.Space.position, plan.Flip.Space.rotation * gunTurn, Vector3.one).inverse;

        /// <summary>
        /// The gun's solid parts without the sight itself (that one is housing / sightBody) and without those inside a bigger
        /// one (bolt, hammer...). spots: which meshes, and where they sit seen from the sight, so a gun is known again
        /// when the game builds it anew (SameGun).
        /// </summary>
        private static List<GunPart> GunParts(Transform weaponRoot, Vector3 up, Vector3 outward, out PartSpot[] spots)
        {
            List<GunPart> parts = gunParts;
            parts.Clear();
            spots = new PartSpot[0];
            if (weaponRoot == null) return parts;
            Transform homeMode = target.Home != null ? target.Home.parent : null, awayMode = target.Away != null ? target.Away.parent : null;
            gunTurn = Quaternion.Inverse(plan.Flip.Space.rotation) * Quaternion.LookRotation(Vector3.Cross(outward, up), up);
            Matrix4x4 axes = ToGun();
            foreach (MeshRenderer r in weaponRoot.GetComponentsInChildren<MeshRenderer>(false))
            {
                if (!r.enabled || WeaponPoints.IsLowLodName(r.name) || r.name.StartsWith("patron", StringComparison.OrdinalIgnoreCase)) continue;
                Transform t = r.transform;
                if (target.BodyRoot != null ? t.IsChildOf(target.BodyRoot)
                    : (homeMode != null && t.IsChildOf(homeMode)) || (awayMode != null && t.IsChildOf(awayMode))) continue;
                MeshFilter f = r.GetComponent<MeshFilter>();
                Mesh mesh = f != null ? f.sharedMesh : null;
                if (mesh == null) continue;
                Material m = r.sharedMaterial;
                if (m == null || m.renderQueue > 2500) continue; // glass, laser beams, light cones, muzzle flash
                Matrix4x4 toAxes = axes * t.localToWorldMatrix;
                Bounds own = mesh.bounds, box = new Bounds(toAxes.MultiplyPoint3x4(own.center), Vector3.zero);
                for (int i = 0; i < 8; i++)
                    box.Encapsulate(toAxes.MultiplyPoint3x4(own.center + Vector3.Scale(own.extents, new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f))));
                parts.Add(new GunPart { Renderer = r, Mesh = mesh, Box = box });
            }
            for (int i = parts.Count - 1; i >= 0; i--)
                for (int k = 0; k < parts.Count; k++)
                    if (k != i && Inside(parts[i].Box, parts[k].Box)) { parts.RemoveAt(i); break; }
            spots = new PartSpot[parts.Count];
            for (int i = 0; i < spots.Length; i++) spots[i] = new PartSpot { Mesh = parts[i].Mesh.GetInstanceID(), At = parts[i].Box.center };
            return parts;
        }

        /// <summary>The same parts on the same spots, in any order.</summary>
        private static bool SameGun(PartSpot[] a, PartSpot[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            foreach (PartSpot part in a) if (!Has(b, part)) return false;
            foreach (PartSpot part in b) if (!Has(a, part)) return false;
            return true;
        }

        private static bool Has(PartSpot[] gun, PartSpot part)
        {
            foreach (PartSpot p in gun) if (p.Mesh == part.Mesh && (p.At - part.At).sqrMagnitude < SameSpot * SameSpot) return true;
            return false;
        }

        /// <summary>Log: the parts of this gun (just listed by GunParts) the known one does not have there.</summary>
        private static string NewParts(PartSpot[] now, PartSpot[] known)
        {
            var names = new List<string>();
            for (int i = 0; i < now.Length && i < gunParts.Count; i++) if (!Has(known, now[i])) names.Add(gunParts[i].Mesh.name);
            return names.Count > 0 ? string.Join(", ", names) : "none";
        }

        /// <summary>Hidden in a bigger part (2 mm play). Two boxes that hold each other: not hidden.</summary>
        private static bool Inside(Bounds small, Bounds big)
        {
            Vector3 low = small.min - big.min, high = big.max - small.max;
            return low.x > -0.002f && low.y > -0.002f && low.z > -0.002f && high.x > -0.002f && high.y > -0.002f && high.z > -0.002f &&
                small.size.sqrMagnitude < big.size.sqrMagnitude * 0.9f;
        }

        /// <summary>The box the hand moves through on the usual first way, magnifier in line and aside (the first 8 cm from the grip left out).</summary>
        private static IEnumerator<bool> HandRoom(Player p, Vector3 gripLocal, Quaternion gripTurn)
        {
            gunLow = Vector3.one * 10f;
            gunHigh = Vector3.one * -10f;
            for (int state = 0; state < 2; state++)
            {
                if (!GunFrame(p, out Vector3 origin, out Vector3 up, out Vector3 outward)) yield break;
                ClearWay way = NewWay(ClearPeels[0], ClearTurns[0], ClearRises[0], up, outward);
                Vector3 grip = plan.Anchor.TransformPoint(gripLocal), part = PartBone(state, out Quaternion partRot);
                float whole = BuildRightCurve(grip, part, (plan.Flip.Rotation(state) * plan.Anchor.TransformDirection(way.DirLocal)).normalized, origin, up, outward);
                Matrix4x4 toGun = ToGun();
                for (float back = 0f; back < whole - GunSkip; back += 0.04f)
                    foreach (HandRig.Capsule c in HandOnWay(way, plan.Anchor.rotation * gripTurn, part, partRot, whole, back, out _))
                    {
                        Vector3 a = toGun.MultiplyPoint3x4(c.A), b = toGun.MultiplyPoint3x4(c.B);
                        gunLow = Vector3.Min(gunLow, Vector3.Min(a, b));
                        gunHigh = Vector3.Max(gunHigh, Vector3.Max(a, b));
                    }
                yield return true;
            }
            gunLow -= Vector3.one * GunRoom;
            gunHigh += Vector3.one * GunRoom;
        }

        /// <summary>Reads the parts in that box into gunBody, small steps.</summary>
        private static IEnumerator<bool> ReadGun(List<GunPart> parts)
        {
            var cloud = new PointCloud(GunGrid);
            var clock = new Stopwatch();
            int boxes = 0;
            foreach (GunPart part in parts)
            {
                Vector3 low = part.Box.min, high = part.Box.max;
                if (part.Mesh == null || low.x > gunHigh.x || low.y > gunHigh.y || low.z > gunHigh.z || high.x < gunLow.x || high.y < gunLow.y || high.z < gunLow.z) continue;
                clock.Restart();
                MeshGeometry g = MeshReader.Get(part.Mesh);
                clearReading += clock.Elapsed.TotalMilliseconds;
                yield return true;
                if (part.Renderer == null || g == null) continue;
                if (g.FromBounds) { boxes++; continue; } // only its box is known: could be a big box round nothing
                cloud.BeginPart(part.Renderer.name);
                IEnumerator<bool> add = cloud.AddSolid(g, ToGun() * part.Renderer.transform.localToWorldMatrix, gunLow, gunHigh, GunGrid + 0.001f);
                bool more = true;
                while (more)
                {
                    clock.Restart();
                    more = add.MoveNext();
                    clearPoints += clock.Elapsed.TotalMilliseconds;
                    if (more) yield return true;
                }
            }
            cloud.Done();
            gunBody = cloud;
            Log($"[right hand] shape of the gun: {cloud.Count} points, {cloud.PartNames.Count} of {parts.Count} parts where the hand passes ({string.Join(", ", cloud.PartNames)})" +
                (boxes > 0 ? $"; {boxes} parts not readable, left out" : ""));
        }

        /// <summary>A small bite of the work, every frame on the way there and back.</summary>
        private static void StepRightClear()
        {
            if (clearJob == null) return;
            var clock = Stopwatch.StartNew();
            try
            {
                bool more = true;
                while (more && clock.Elapsed.TotalSeconds < ClearBudget) more = clearJob.MoveNext();
                clearFrames++;
                clearTotal += clock.Elapsed.TotalMilliseconds;
                clearLongest = Math.Max(clearLongest, clock.Elapsed.TotalMilliseconds);
                if (more) return;
                clearJob = null;
                Log($"[right hand] worked out: {clearTotal:0.0} ms over {clearFrames} frames, longest {clearLongest:0.0} ms (meshes read {clearReading:0.0}, points {clearPoints:0.0}; looking the gun up {clearLookup:0.00} ms); " +
                    (weight <= 0f && phase == Phase.Reach ? "in time for this move" : "from the next move on, this one goes the usual first way"));
            }
            catch (Exception error)
            {
                clearJob = null;
                Plugin.Log.LogWarning(Plugin.LogTag + " [right hand] the way round the gun and the magnifier was not worked out, the usual first way: " + error);
            }
            finally
            {
                if (rig != null && plan?.Fingers != null) rig.LoadFingers(plan.Fingers);
            }
        }

        /// <summary>How deep the hand copy, where it stands now, is in the gun.</summary>
        private static float InGun(List<HandRig.Capsule> hand, out string by)
        {
            by = null;
            if (gunBody == null) return 0f;
            Matrix4x4 toGun = ToGun();
            float worst = 0f;
            foreach (HandRig.Capsule c in hand)
            {
                Vector3 a = toGun.MultiplyPoint3x4(c.A), b = toGun.MultiplyPoint3x4(c.B);
                float deep = gunBody.Penetration(a, b, c.R);
                if (deep <= worst) continue;
                worst = deep;
                gunBody.Explain(a, b, c.R, out string part);
                by = c.Name + " into " + part;
            }
            return worst;
        }
    }
}
