using System;
using System.Collections.Generic;
using EFT;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// Flip magnifiers (HHS-1, OKP-7 + 2x, the G33 pairs...): when the mode, and with it the 1x reticle, changes during the
    /// flip (0.9.161, user 2026-12-25, OKP-7 + 2x while aiming: nothing was in front of the 1x reticle, yet it was gone the
    /// moment the hand touched the 2x, and there again the moment the 2x had reached its end).
    ///
    /// The line from the eye to the reticle is tested against the real triangles of the swinging pieces (housing and
    /// lenses) every frame. The mode switches at the very moment that line is crossed: going in line, 1x (reticle on) until
    /// the housing covers it, then the magnified mode, its picture riding in with the lens; going aside, magnified until the
    /// housing clears it, then 1x. Checked on the HHS-1 model: covered from 58% of the flip in, without a gap; from the hip
    /// the line may never be crossed: then the end, or half way going aside.
    /// Red dots of their own (MMGA's G33 with a sight in its slot) have no mode that goes: they are not drawn while the
    /// housing is in front, except inside the scope's own picture (ReticleCover).
    /// Not used by lens covers and by a clip-on that follows the change-sight key: those switch as before.
    /// </summary>
    internal static partial class HandDriver
    {
        private sealed class ShellPart
        {
            internal Transform At;
            internal MeshGeometry Mesh;
            internal Vector3 Min, Max;
        }

        private static readonly List<ShellPart> shell = new List<ShellPart>();
        private static Transform[] shellFor; // the pieces the shell was built from
        private static bool shellWasInFront, shellErrorLogged;

        /// <summary>This part's mode follows its housing.</summary>
        private static bool ShellFlips
        {
            get
            {
                if (target == null || target.Kind != PartKind.Magnifier) return false;
                if (RightFlips) return true;
                return !target.IsCover && !aimFlipMove && target.EndPieces != null && target.EndPieces.Length > 0;
            }
        }

        /// <summary>The flip's pieces without any red dot reticle (it belongs to the sight, not to the magnifier).</summary>
        private static Transform[] ShellPieces(Transform[] pieces)
        {
            if (pieces == null || pieces.Length == 0) return new[] { target.Part };
            var kept = new List<Transform>();
            foreach (Transform t in pieces)
                if (t != null && t.GetComponent<CollimatorSight>() == null) kept.Add(t);
            return kept.Count > 0 ? kept.ToArray() : new[] { target.Part };
        }

        // Meshes of both modes, read back from the graphics card one a frame while the hand is on its way (kept afterwards).
        private static readonly Queue<Mesh> shellToRead = new Queue<Mesh>();
        private static ScopeTarget shellReadFor;

        /// <summary>Reach: reads the next mesh of the magnifier, so that the flip itself does not have to.</summary>
        private static void ReadShellAhead()
        {
            if (!ShellFlips) return;
            if (!ReferenceEquals(shellReadFor, target))
            {
                shellReadFor = target;
                shellToRead.Clear();
                foreach (Transform[] pieces in new[] { target.Pieces, target.EndPieces })
                {
                    if (pieces == null) continue;
                    foreach (Transform piece in ShellPieces(pieces))
                        foreach (MeshFilter f in piece.GetComponentsInChildren<MeshFilter>(true))
                            if (f.sharedMesh != null && f.GetComponent<CollimatorSight>() == null) shellToRead.Enqueue(f.sharedMesh);
                }
            }
            if (shellToRead.Count > 0) MeshReader.Get(shellToRead.Dequeue());
        }

        /// <summary>Arrive: the flip begins with the pieces shown now, the mode stays for the moment.</summary>
        private static void BeginShellFlip()
        {
            shellWasInFront = false;
            BeginSwing(ShellPieces(target.Pieces), MagnifierAt(0f));
        }

        /// <summary>Act, after the pieces moved: switch the mode when the housing crosses the eye - reticle line.</summary>
        private static void ShellFlipSwitch()
        {
            if (!ShellFlips || modeDone || pendingStates == null || !swinging) return;
            if (target.EndPieces == null || target.EndPieces.Length == 0) return; // switched at the end, as before
            Camera cam = Camera.main;
            if (cam == null) return;
            bool goingIn = target.Reverse, inFront = false;
            float depth = 0f;
            try
            {
                if (OneXReticle(out Vector3 reticle)) inFront = ShellInFront(cam.transform.position, reticle, out depth);
            }
            catch (Exception error)
            {
                if (!shellErrorLogged) Plugin.Log.LogWarning(Plugin.LogTag + " housing test failed, the mode switches at the end of the flip: " + error);
                shellErrorLogged = true;
                return;
            }
            if (inFront) shellWasInFront = true;
            if (goingIn ? !inFront : inFront || (!shellWasInFront && actProgress < 0.5f)) return;

            float at = MagnifierAt(actProgress);
            Log($"flip {actProgress * 100f:0}% ({side} hand, aiming {AimingNow()}): the housing {(goingIn ? $"covers the reticle ({depth * 1000f:0} mm from the eye)" : shellWasInFront ? "clears the reticle" : "was never in front of the reticle")}: " +
                $"mode switched now, going {(goingIn ? "in line" : "aside")}");
            Transform[] next = target.EndPieces;
            EndSwing(); // the pieces shown until now back to their own place, then out of sight with their mode
            ApplyHeldMode();
            BeginSwing(ShellPieces(next), goingIn ? 0f : 1f); // these stand at the far end
            Swing(at);
        }

        /// <summary>Where the 1x reticle sits: the red dot of the aside mode, else the gun's red dot nearest the magnifier's middle line.</summary>
        private static bool OneXReticle(out Vector3 at)
        {
            at = Vector3.zero;
            Transform mode = target.Away != null ? target.Away.parent : null;
            CollimatorSight best = mode != null ? mode.GetComponentInChildren<CollimatorSight>(true) : null;
            if (best == null && coverSights != null && controller != null)
            {
                Vector3 through = target.HomeCenter, along = controller.WeaponDirection.normalized;
                float nearest = 0.03f; // farther off its line: not looked through this magnifier
                foreach (CollimatorSight c in coverSights)
                {
                    if (c == null || !c.isActiveAndEnabled) continue;
                    float off = Vector3.Cross(ReticleMiddle(c) - through, along).magnitude;
                    if (off < nearest) { nearest = off; best = c; }
                }
            }
            if (best == null) return false;
            at = ReticleMiddle(best);
            return true;
        }

        private static Vector3 ReticleMiddle(CollimatorSight c)
        {
            MeshFilter f = c.GetComponent<MeshFilter>(); // its own mesh: also right while its mode is not shown
            return f != null && f.sharedMesh != null ? c.transform.TransformPoint(f.sharedMesh.bounds.center) : c.transform.position;
        }

        /// <summary>
        /// Is the swinging magnifier between the eye and this red dot's reticle? The reticle shows where the sight's axis goes
        /// (seen, from the eye), if that is within the glass; else (from the hip) the middle of the glass is taken.
        /// </summary>
        private static bool BehindShell(Vector3 eye, Vector3 lens, Vector3 seen, Renderer glass)
        {
            if (!swinging || swingPieces == null) return false;
            Vector3 toLens = lens - eye;
            float within = Mathf.Atan2(LensRadius(glass), Mathf.Max(toLens.magnitude, 1e-3f)) * Mathf.Rad2Deg;
            return ShellInFront(eye, Vector3.Angle(seen, toLens) <= within ? eye + seen * toLens.magnitude : lens, out _);
        }

        private static void BuildShell()
        {
            shellFor = swingPieces;
            shell.Clear();
            var seen = new HashSet<MeshFilter>();
            foreach (Transform piece in swingPieces)
            {
                if (piece == null) continue;
                foreach (MeshFilter f in piece.GetComponentsInChildren<MeshFilter>())
                {
                    Renderer r = f.GetComponent<Renderer>();
                    if (f.sharedMesh == null || r == null || !r.enabled || !seen.Add(f) || f.GetComponent<CollimatorSight>() != null) continue;
                    MeshGeometry g = MeshReader.Get(f.sharedMesh);
                    if (g == null || g.Triangles.Length < 3) continue;
                    Bounds b = f.sharedMesh.bounds;
                    shell.Add(new ShellPart { At = f.transform, Mesh = g, Min = b.min, Max = b.max });
                }
            }
        }

        /// <summary>Is any triangle of the swinging pieces between the eye and that point? depth = how far from the eye.</summary>
        private static bool ShellInFront(Vector3 eye, Vector3 point, out float depth)
        {
            depth = 0f;
            if (!ReferenceEquals(shellFor, swingPieces) || shell.Count == 0) BuildShell(); // none yet: the new mode is not shown until later
            foreach (ShellPart part in shell)
            {
                if (part.At == null) continue;
                Vector3 o = part.At.InverseTransformPoint(eye), d = part.At.InverseTransformPoint(point) - o; // hit at o + d * k, 0..1
                if (!CrossesBox(o, d, part.Min, part.Max)) continue;
                Vector3[] v = part.Mesh.Vertices;
                int[] t = part.Mesh.Triangles;
                for (int i = 0; i + 2 < t.Length; i += 3)
                {
                    Vector3 a = v[t[i]], b = v[t[i + 1]], c = v[t[i + 2]];
                    float e1x = b.x - a.x, e1y = b.y - a.y, e1z = b.z - a.z, e2x = c.x - a.x, e2y = c.y - a.y, e2z = c.z - a.z;
                    float hx = d.y * e2z - d.z * e2y, hy = d.z * e2x - d.x * e2z, hz = d.x * e2y - d.y * e2x;
                    float det = e1x * hx + e1y * hy + e1z * hz;
                    if (det > -1e-14f && det < 1e-14f) continue;
                    float inv = 1f / det, sx = o.x - a.x, sy = o.y - a.y, sz = o.z - a.z;
                    float u = (sx * hx + sy * hy + sz * hz) * inv;
                    if (u < 0f || u > 1f) continue;
                    float qx = sy * e1z - sz * e1y, qy = sz * e1x - sx * e1z, qz = sx * e1y - sy * e1x;
                    float w = (d.x * qx + d.y * qy + d.z * qz) * inv;
                    if (w < 0f || u + w > 1f) continue;
                    float k = (e2x * qx + e2y * qy + e2z * qz) * inv;
                    if (k <= 0.02f || k >= 0.98f) continue;
                    depth = k * Vector3.Distance(eye, point);
                    return true;
                }
            }
            return false;
        }

        private static bool CrossesBox(Vector3 o, Vector3 d, Vector3 min, Vector3 max)
        {
            float from = 0f, to = 1f;
            for (int i = 0; i < 3; i++)
            {
                if (Mathf.Abs(d[i]) < 1e-9f)
                {
                    if (o[i] < min[i] || o[i] > max[i]) return false;
                    continue;
                }
                float a = (min[i] - o[i]) / d[i], b = (max[i] - o[i]) / d[i];
                if (a > b) (a, b) = (b, a);
                from = Mathf.Max(from, a);
                to = Mathf.Min(to, b);
                if (from > to) return false;
            }
            return true;
        }
    }
}
