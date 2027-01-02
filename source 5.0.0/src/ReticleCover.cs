using System;
using System.Collections.Generic;
using EFT;
using RootMotion.FinalIK;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// The hand covers red dot / holo reticles (user 2026-12-09: flip magnifier combos at 1x, the reticle drew over the
    /// hand going home, reaching, and flipping). SPT 5.0: the game draws the reticle of the sight in use in an image effect,
    /// after the scene, so over the hand (CrosshairEffect.DrawCollimatorCrosshair, seen in pictures of a test raid
    /// 2026-12-27: whatever the reticle's own renderer says). While our hand moves, that draw leaves out the points the arm is
    /// in front of (src/ReticleDepth.cs, Patches.ReticleDrawPatch); behind a swinging magnifier's housing it is skipped.
    /// Up to 0.9.172 / 1.4.7 it was taken off the scope overlay's list instead, which only holds masks: it never helped.
    /// The rest of this file (all or nothing) is for the other red dots on the gun, which draw themselves, for the housing, and
    /// for the aimed one should the point by point way fail:
    /// While our hand moves, after the arm is solved (Player.IkApply postfix): the line from the eye to each reticle on the
    /// gun is tested against the hand (palm and finger bones as capsules). Blocked: that reticle's renderer is off.
    /// Clear: back at once. Nothing is scaled or moved; the hand idle = never touched.
    /// </summary>
    internal static partial class HandDriver
    {
        // Sizes (metres): dev sliders F12 "7. Reticle Test", public consts (Settings.Cover*). User 2026-12-09: bigger.
        private static float CoverPalmRadius => Settings.CoverPalm;     // wrist -> finger base segments: the palm
        private static float CoverFingerRadius => Settings.CoverFinger;
        private static float CoverTipLength => Settings.CoverTip;       // past the last finger joint
        private static float CoverWristRadius => Settings.CoverWrist;   // forearm (elbow -> wrist), its last part

        private struct CoverSegment
        {
            internal Transform From, To;
            internal bool Palm, Tip, Wrist, Thumb;
            internal Vector3 Along; // thumb tip: the way it goes on past its last joint, in that joint's own space
        }

        /// <summary>A segment's radius now (sliders change it live).</summary>
        private static float CoverRadius(CoverSegment seg) => seg.Wrist ? CoverWristRadius : seg.Palm ? CoverPalmRadius : seg.Thumb && seg.Tip ? Settings.CoverThumb : CoverFingerRadius;

        private static readonly List<CoverSegment> coverBones = new List<CoverSegment>();
        private static readonly Dictionary<Renderer, bool> coverWasOn = new Dictionary<Renderer, bool>();
        private static readonly HashSet<Renderer> coveredNow = new HashSet<Renderer>();
        private static readonly HashSet<Renderer> housedNow = new HashSet<Renderer>(); // of these: behind the magnifier's housing, not the hand
        private static Transform coverHand, coverWeapon;
        private static CollimatorSight[] coverSights;
        private static bool coverLogged;
        private static readonly ErrorGate coverErrors = new ErrorGate("the hand covering reticles");

        /// <summary>
        /// The game is about to draw this reticle over the picture. False: not now. Else it is drawn, while our hand moves only
        /// where the arm is not in front of it.
        /// </summary>
        internal static bool DrawReticle(RenderStackStructure.Core.ImageEffectContext context, MaterialPropertyBlock block, Renderer r)
        {
            if (coverErrors.Off) return !ReticleCovered(r);
            if (phase == Phase.Idle)
            {
                Player p = GameHandOut(); // a reload and the like (src/GameHand.cs)
                if (p != null) ReticleDepth.Record(context, block, p);
                return !ReticleCovered(r);
            }
            if (Holds(housedNow, r)) return false;
            return ReticleDepth.Record(context, block, player) || !ReticleCovered(r);
        }

        private static bool Holds(HashSet<Renderer> set, Renderer r)
        {
            if (set.Count == 0) return false;
            foreach (Renderer c in set)
                if (GameObj.Same(c, r)) return true;
            return false;
        }

        /// <summary>All or nothing: is this reticle under the hand (or behind the housing) now?</summary>
        internal static bool ReticleCovered(Renderer r)
        {
            bool covered = Holds(coveredNow, r);
            return covered;
        }

        /// <summary>AfterArms: the hand bones are where they will be drawn.</summary>
        internal static void UpdateReticleCover(Player p)
        {
            if (coverErrors.Off || p == null) return;
            try
            {
                if (gameHandFrame >= 0 && p.IsYourPlayer) GameHandHome();
                if (p != player) return;
                if (phase != Phase.Idle && RightFlips)
                {
                    ShellCover(p); // right hand on a flip magnifier: its housing hides the reticle, not the hand (src/RightFlip.cs)
                    return;
                }
                if (phase == Phase.Idle)
                {
                    EndReticleCover();
                    return;
                }
                var limbs = p._limbs;
                if (side == HandSide.Right) limbs = limbs != null && limbs.Length > 1 ? new[] { limbs[1] } : null; // that arm's own fingers
                Transform hand = limbs != null && limbs.Length > 0 && limbs[0] != null && limbs[0].solver.bone3 != null ? limbs[0].solver.bone3.transform : null;
                Transform weapon = p.HandsController != null ? p.HandsController.WeaponRoot : null;
                Camera cam = Camera.main;
                if (hand == null || weapon == null || cam == null)
                {
                    EndReticleCover();
                    return;
                }
                if (hand != coverHand || weapon != coverWeapon) SetupReticleCover(hand, weapon, limbs[0].solver.bone2 != null ? limbs[0].solver.bone2.transform : null);
                if (coverSights == null || coverSights.Length == 0) return;

                Vector3 eye = cam.transform.position;
                Renderer scopeLens = AimedScopeLens(p);
                foreach (CollimatorSight sight in coverSights)
                {
                    Renderer r = sight != null ? sight.Renderer : null;
                    if (r == null) continue;
                    // Two lines (user 2026-12-09: going home after a flip the reticle showed through the hand still on the
                    // magnifier): to the lens middle, and along the sight's own axis. A red dot's reticle sits "at
                    // infinity" on that axis (ProceduralWeaponAnimation.CollimatorLookAt turns the collimator to the zeroing
                    // point, then CollimatorSight.LookAt applies TransformLocalRotation), so off the axis the eye sees it
                    // off the lens middle.
                    bool blocked = false, throughScope = false;
                    CoverHit hit = default;
                    if (r.gameObject.activeInHierarchy)
                    {
                        Vector3 lens = r.bounds.center;
                        Vector3 axis = (sight.transform.rotation * Quaternion.Inverse(CollimatorTurn())) * Vector3.forward;
                        Vector3 seen = (lens + axis * 100f - eye).normalized;
                        // Aiming a magnifier's 3x behind this red dot (user 2026-12-11, MMGA G33 + EOTech 553: the 3x reticle
                        // went the moment the hand touched the G33): the eye sees this reticle only inside the scope's
                        // picture, which the scope camera draws. The hand on the magnifier's body is not in front of that
                        // picture, but it is near the line, which runs inside the magnifier's tube. Hiding the red dot here
                        // took the reticle out of the 3x picture. So: never hidden while seen through the aimed scope.
                        throughScope = scopeLens != null && SeenThroughScope(eye, lens, seen, scopeLens);
                        if (!throughScope)
                        {
                            blocked = CoverBlocked(eye, lens, out hit);
                            if (!blocked && CoverBlocked(eye, eye + seen * 1.5f, out hit)) { blocked = true; hit.AxisLine = true; }
                            if (!blocked && ShellFlips && BehindShell(eye, lens, seen, r)) { blocked = true; hit.Housing = true; } // the swinging magnifier (src/FlipSwitch.cs)
                        }
                        else if (seenThroughLogged.Add(r))
                            Log($"reticle {r.name} is seen inside the scope picture of {scopeLens.name} (a magnifier behind it): the hand does not hide it");
                    }
                    if (blocked)
                    {
                        if (hit.Housing) housedNow.Add(r); else housedNow.Remove(r);
                        if (coveredNow.Add(r) && !coverLogged)
                        {
                            coverLogged = true;
                            Log($"{(hit.Housing ? "the magnifier's housing" : "the hand")} covers the reticle {r.name}");
                        }
                        // Remember the game's own state. A reticle the game switches on only after we covered it (HHS-1
                        // 3x -> 1x: the 1x mode comes on as the flip ends, its renderer a frame later) shows up here as
                        // enabled again: that is the state to give back (user 2026-12-10: the 1x reticle stayed gone).
                        if (!coverWasOn.TryGetValue(r, out bool was)) coverWasOn[r] = r.enabled;
                        else if (r.enabled && !was)
                        {
                            coverWasOn[r] = true;
                            Log($"reticle {r.name} switched on by the game while covered: it comes back when uncovered");
                        }
                        if (r.enabled) r.enabled = false;
                    }
                    else UncoverReticle(r);
                }
            }
            catch (Exception error)
            {
                EndReticleCover();
                coverErrors.Fault(error); // the reticle shows over the hand this time
            }
        }

        private static void SetupReticleCover(Transform hand, Transform weapon, Transform elbow)
        {
            EndReticleCover();
            coverHand = hand;
            coverWeapon = weapon;
            coverSights = weapon.GetComponentsInChildren<CollimatorSight>(true);
            coverBones.Clear();
            coverLogged = false;
            if (coverSights.Length == 0) return;
            if (elbow != null) coverBones.Add(new CoverSegment { From = elbow, To = hand, Wrist = true }); // the forearm's last third
            foreach (Transform b in hand.GetComponentsInChildren<Transform>())
            {
                if (b == hand || !IsDigit(b)) continue;
                Transform parent = b.parent;
                bool fromPalm = parent == null || parent == hand || !IsDigit(parent);
                coverBones.Add(new CoverSegment { From = fromPalm ? hand : parent, To = b, Palm = fromPalm });
                bool last = true;
                for (int i = 0; i < b.childCount; i++)
                    if (IsDigit(b.GetChild(i))) { last = false; break; }
                if (last && !fromPalm) coverBones.Add(new CoverSegment { From = parent, To = b, Tip = true, Thumb = IsThumb(b), Along = b.localPosition.normalized });
            }
        }

        private static Quaternion? collimatorTurn;

        /// <summary>CollimatorSight._transformLocalRotation, read once.</summary>
        private static Quaternion CollimatorTurn()
        {
            if (collimatorTurn.HasValue) return collimatorTurn.Value;
            collimatorTurn = CollimatorSight._transformLocalRotation;
            Log($"reticle cover: the game's collimator turn {collimatorTurn.Value.eulerAngles}");
            return collimatorTurn.Value;
        }

        private static bool IsDigit(Transform t) => t.name.IndexOf("Digit", StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool IsThumb(Transform t) => t.name.IndexOf("Digit1", StringComparison.OrdinalIgnoreCase) >= 0; // 1 = thumb ... 5 = little finger

        /// <summary>What blocked a line: which hand segment, how close, where along the line (dev log).</summary>
        private struct CoverHit
        {
            internal int Segment;
            internal float Dist, Along; // metres: bone to line, eye to the closest point
            internal bool AxisLine;     // the line along the sight's axis (else: to the lens middle)
            internal bool Housing;      // not the hand: the flip magnifier while it swings
        }

        /// <summary>Does any palm / finger capsule cut the line from the eye to the reticle (before the reticle)?</summary>
        private static bool CoverBlocked(Vector3 eye, Vector3 reticle, out CoverHit hit)
        {
            hit = default;
            for (int i = 0; i < coverBones.Count; i++)
            {
                CoverSegment seg = coverBones[i];
                if (seg.From == null || seg.To == null) continue;
                Vector3 a = seg.From.position, b = seg.To.position;
                if (seg.Tip)
                {
                    // last finger joint: the finger goes on past the bone, the thumb the way its own last joint is bent
                    Vector3 dir = seg.Thumb ? seg.To.TransformDirection(seg.Along) : (b - a).normalized;
                    a = b;
                    b += dir * (seg.Thumb ? Settings.CoverThumbTip : CoverTipLength);
                }
                else if (seg.Wrist) a = Vector3.Lerp(a, b, 0.66f); // only the forearm's last third (wrist), not to the elbow
                SegmentsClosest(eye, reticle, a, b, out float s, out float dist);
                if (s > 0.02f && s < 0.995f && dist < CoverRadius(seg))
                {
                    hit = new CoverHit { Segment = i, Dist = dist, Along = s * Vector3.Distance(eye, reticle) };
                    return true;
                }
            }
            return false;
        }

        private static readonly HashSet<Renderer> seenThroughLogged = new HashSet<Renderer>();

        /// <summary>Aiming a magnified mode: the lens of the scope whose picture is drawn; else null.</summary>
        private static Renderer AimedScopeLens(Player p)
        {
            if (!(p.HandsController is Player.FirearmController fc) || !fc.IsAiming) return null;
            EFT.CameraControl.IOpticCameraManager optics = EFT.CameraControl.CameraManager.Exist ? EFT.CameraControl.CameraManager.Instance?.OpticCameraManager : null;
            EFT.CameraControl.OpticSight sight = optics?.CurrentOpticSight;
            if (sight == null || !sight.isActiveAndEnabled) return null;
            Renderer lens = sight.LensRenderer; // the game may hide this renderer while its own pass draws the lens
            return lens != null && lens.gameObject.activeInHierarchy ? lens : null;
        }

        /// <summary>
        /// Is this red dot seen inside the aimed scope's picture? The scope lens is nearer the eye than the red dot, and both
        /// the red dot's glass and its reticle (on its axis) fall within the scope lens as the eye sees it. A mini red dot
        /// on top of a scope is outside the scope lens, so the hand still hides that one.
        /// </summary>
        private static bool SeenThroughScope(Vector3 eye, Vector3 reticleLens, Vector3 seen, Renderer scopeLens)
        {
            Vector3 toScope = scopeLens.bounds.center - eye;
            float d = toScope.magnitude;
            if (d < 1e-4f || d >= Vector3.Distance(eye, reticleLens)) return false;
            float within = Mathf.Atan2(LensRadius(scopeLens), d) * Mathf.Rad2Deg;
            return Vector3.Angle(toScope, seen) < within && Vector3.Angle(toScope, reticleLens - eye) < within;
        }

        /// <summary>The lens's radius in metres: its mesh half size times its scale, the largest axis.</summary>
        private static float LensRadius(Renderer lens)
        {
            MeshFilter mf = lens.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null)
            {
                Vector3 e = mf.sharedMesh.bounds.extents, s = lens.transform.lossyScale;
                return Mathf.Max(Mathf.Abs(e.x * s.x), Mathf.Abs(e.y * s.y), Mathf.Abs(e.z * s.z));
            }
            return lens.bounds.extents.magnitude * 0.7f;
        }

        /// <summary>Closest approach of segments p0-p1 and q0-q1: s = where along p (0..1), dist = their distance.</summary>
        private static void SegmentsClosest(Vector3 p0, Vector3 p1, Vector3 q0, Vector3 q1, out float s, out float dist)
        {
            Vector3 d1 = p1 - p0, d2 = q1 - q0, r = p0 - q0;
            float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r);
            float t;
            if (a <= 1e-9f && e <= 1e-9f) { s = 0f; dist = r.magnitude; return; }
            if (a <= 1e-9f) { s = 0f; t = Mathf.Clamp01(f / e); }
            else
            {
                float c = Vector3.Dot(d1, r);
                if (e <= 1e-9f) { t = 0f; s = Mathf.Clamp01(-c / a); }
                else
                {
                    float b = Vector3.Dot(d1, d2), denom = a * e - b * b;
                    s = denom > 1e-9f ? Mathf.Clamp01((b * f - c * e) / denom) : 0f;
                    t = (b * s + f) / e;
                    if (t < 0f) { t = 0f; s = Mathf.Clamp01(-c / a); }
                    else if (t > 1f) { t = 1f; s = Mathf.Clamp01((b - c) / a); }
                }
            }
            dist = ((p0 + d1 * s) - (q0 + d2 * t)).magnitude;
        }

        private static void UncoverReticle(Renderer r)
        {
            coveredNow.Remove(r);
            housedNow.Remove(r);
            if (!coverWasOn.TryGetValue(r, out bool on)) return;
            coverWasOn.Remove(r);
            if (r != null) r.enabled = on;
        }

        /// <summary>The move ended (or the gun / hand changed): every reticle as it was.</summary>
        private static void EndReticleCover()
        {
            seenThroughLogged.Clear();
            coveredNow.Clear();
            housedNow.Clear();
            if (gameHandFrame < 0) ReticleDepth.Rest(); // else a move of the game goes on (src/GameHand.cs)
            if (coverWasOn.Count > 0)
            {
                foreach (KeyValuePair<Renderer, bool> entry in coverWasOn)
                {
                    if (entry.Key == null) continue;
                    entry.Key.enabled = entry.Value;
                    if (!entry.Value && entry.Key.gameObject.activeInHierarchy)
                        Log($"reticle {entry.Key.name} given back OFF (it was off when the hand first covered it)");
                }
                coverWasOn.Clear();
            }
            coverHand = coverWeapon = null;
            coverSights = null;
        }
    }
}
