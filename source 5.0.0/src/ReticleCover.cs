using System;
using System.Collections.Generic;
using EFT;
using RootMotion.FinalIK;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// The hand covers red dot / holo reticles (user 2026-12-09: flip magnifier combos at 1x, the reticle drew over the
    /// hand going home, reaching, and flipping). SPT 5.0: the game's new renderer draws the reticles of the red dots on its
    /// list (IScopeOverlayController.AddCollimator / RemoveCollimator, filled as the sights are switched on and off) after
    /// the scene, so over the hand; a covered one is taken off that list and put back.
    /// While our hand moves, after the arm is solved (Player.IkApply postfix): the line from the eye to each reticle on the
    /// gun is tested against the hand (palm and finger bones as capsules). Blocked: that reticle's renderer is off and it is
    /// off the game's list. Clear: back at once. Nothing is scaled or moved; the hand idle = never touched.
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
            internal bool Palm, Tip, Wrist;
        }

        /// <summary>A segment's radius now (sliders change it live).</summary>
        private static float CoverRadius(CoverSegment seg) => seg.Wrist ? CoverWristRadius : seg.Palm ? CoverPalmRadius : CoverFingerRadius;

        private static readonly List<CoverSegment> coverBones = new List<CoverSegment>();
        private static readonly Dictionary<Renderer, bool> coverWasOn = new Dictionary<Renderer, bool>();
        private static readonly Dictionary<Renderer, CollimatorSight> offTheList = new Dictionary<Renderer, CollimatorSight>();
        private static readonly HashSet<Renderer> coveredNow = new HashSet<Renderer>();
        private static Transform coverHand, coverWeapon;
        private static CollimatorSight[] coverSights;
        private static bool coverBroken, coverLogged;

        /// <summary>The game's list of the red dots it draws a reticle for (null: no camera yet).</summary>
        private static IScopeOverlayController ReticleList =>
            EFT.CameraControl.CameraManager.Exist ? EFT.CameraControl.CameraManager.Instance?.OpticCameraManager?.ScopeOverlayController : null;

        /// <summary>Not drawn while covered. Every frame: the game puts a sight it switches on back on the list itself.</summary>
        private static void TakeOffList(Renderer r, CollimatorSight sight)
        {
            offTheList[r] = sight;
            ReticleList?.RemoveCollimator(sight.Cast<RenderStackStructure.ScopeMaskRenderingStructure.ICollimatorSight>());
        }

        /// <summary>Back on the list, unless the game itself has switched the sight off meanwhile (its own list then lacks it too).</summary>
        private static void PutOnList(CollimatorSight sight)
        {
            if (sight != null && sight.isActiveAndEnabled)
                ReticleList?.AddCollimator(sight.Cast<RenderStackStructure.ScopeMaskRenderingStructure.ICollimatorSight>());
        }

        /// <summary>AfterArms: the hand bones are where they will be drawn.</summary>
        internal static void UpdateReticleCover(Player p)
        {
            if (coverBroken || p == null) return;
            try
            {
                if (p.IsYourPlayer)
                {
                    CheckReticleHandover(p);
                }
                if (p != player) return;
                if (phase == Phase.Idle || side != HandSide.Left)
                {
                    EndReticleCover();
                    return;
                }
                var limbs = p._limbs;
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
                        coveredThisMove = true;
                        if (coveredNow.Add(r) && !coverLogged)
                        {
                            coverLogged = true;
                            Log($"{(hit.Housing ? "the magnifier's housing" : "the hand")} covers the reticle {r.name}: not drawn while covered");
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
                        TakeOffList(r, sight);
                    }
                    else UncoverReticle(r);
                }
            }
            catch (Exception error)
            {
                coverBroken = true;
                EndReticleCover();
                Plugin.Log.LogWarning(Plugin.LogTag + " the hand covering reticles switched off: " + error.Message);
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
                if (last && !fromPalm) coverBones.Add(new CoverSegment { From = parent, To = b, Tip = true });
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
                    Vector3 dir = (b - a).normalized; // last finger joint: the finger goes on past the bone
                    a = b;
                    b += dir * CoverTipLength;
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
            if (offTheList.TryGetValue(r, out CollimatorSight sight))
            {
                offTheList.Remove(r);
                PutOnList(sight);
            }
            if (!coverWasOn.TryGetValue(r, out bool on)) return;
            coverWasOn.Remove(r);
            if (r != null) r.enabled = on;
        }

        // ---- after a covered move: is the aimed reticle still on the game's list?
        // User 2026-12-10 on SPT 4.1.6 (vanilla HHS-1, aiming, 3x -> 1x): after the hand left, the 1x had no reticle, because
        // the game had not handed it to its drawing pass. SPT 5.0 keeps a list instead (adding twice does nothing), so for a
        // short while after a covered move the aimed, uncovered reticle is put on it once more.
        private const float HandoverCheckTime = 2.5f; // covers the whole hand move after the mode change
        private static float handoverUntil = -1f;
        private static bool coveredThisMove;      // something was covered at any time in this move
        private static string handoverLastNote;   // log each different outcome once per check window

        /// <summary>
        /// A held mode change was just applied: check the hand-over from now, not only after the move (user 2026-12-10:
        /// the first 3x -> 1x showed its reticle late, after the hand was home; later ones were quick only because the
        /// previous move's check was still running).
        /// </summary>
        internal static void ArmReticleHandover()
        {
            handoverUntil = Time.unscaledTime + HandoverCheckTime;
            handoverLastNote = handoverGiven = null;
        }

        private static void HandoverNote(string note)
        {
            if (note == handoverLastNote) return;
            handoverLastNote = note;
            Log("after the move: " + note);
        }

        /// <summary>The aimed scope's active red dot reticle (null: not aiming, or a magnified mode).</summary>
        private static CollimatorSight AimedReticle(Player p, out string why)
        {
            why = null;
            if (!(p.HandsController is Player.FirearmController fc)) { why = "no gun"; return null; }
            if (!fc.IsAiming) { why = "not aiming"; return null; }
            ScopePrefabCache cache = p.ProceduralWeaponAnimation?.CurrentScope?.ScopePrefabCache;
            if (cache == null) { why = "no aimed scope"; return null; }
            for (int i = 0; i < cache.ModesCount; i++)
            {
                CollimatorSight c = cache.GetScopeModeInfo(i)?.CollimatorSight;
                if (c != null && c.isActiveAndEnabled && c.Renderer != null) return c;
            }
            why = $"aimed scope {cache.name} has no active red dot reticle (a magnified mode)";
            return null;
        }

        private static void CheckReticleHandover(Player p)
        {
            if (handoverUntil < 0f) return;
            if (Time.unscaledTime > handoverUntil)
            {
                handoverUntil = -1f;
                return;
            }
            CollimatorSight active = AimedReticle(p, out string why);
            if (active == null) { HandoverNote(why); return; }
            string name = active.Renderer.name;
            if (coveredNow.Contains(active.Renderer)) { HandoverNote($"the aimed reticle {name} is under the hand"); return; }
            if (handoverGiven == name) return;
            handoverGiven = name;
            PutOnList(active);
            HandoverNote($"the aimed reticle {name} is on the game's list (renderer {(active.Renderer.enabled ? "on" : "off")}, sight enabled {active.IsEnabled})");
        }

        private static string handoverGiven; // put on the list once per check window

        /// <summary>The move ended (or the gun / hand changed): every reticle as it was.</summary>
        private static void EndReticleCover()
        {
            seenThroughLogged.Clear();
            if (coveredThisMove)
            {
                coveredThisMove = false;
                handoverUntil = Time.unscaledTime + HandoverCheckTime;
                handoverLastNote = handoverGiven = null;
            }
            coveredNow.Clear();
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
            foreach (CollimatorSight sight in offTheList.Values) PutOnList(sight);
            offTheList.Clear();
            coverHand = coverWeapon = null;
            coverSights = null;
        }
    }
}
