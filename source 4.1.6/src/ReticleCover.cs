using System;
using System.Collections.Generic;
using System.Reflection;
using EFT;
using RootMotion.FinalIK;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// The hand covers red dot / holo reticles (user 2026-12-09: flip magnifier combos at 1x, the reticle drew over the
    /// hand going home, reaching, and flipping). Found with the dev reticle tests: while aiming, the game draws the aimed
    /// reticle AGAIN in its last image pass (SSAAPropagator.FillCommandBuffer: CommandBuffer.DrawRenderer of its
    /// _collimatorRenderer, after the whole scene, ignoring renderer.enabled / active); not aiming, the reticle's own
    /// renderer (CW FX/Collimator, overlay queue) draws over the hand too.
    /// Since 2026-12-27 the arm covers the aimed reticle point by point in that last pass (src/ReticleDepth.cs). The rest of this
    /// file (all or nothing) is for the red dots that draw themselves, for a swinging magnifier's housing, and for the aimed one
    /// should the point by point way not be there:
    /// While our hand moves, after the arm is solved (Player.IkApply postfix): the line from the eye to each reticle on the
    /// gun is tested against the hand (palm and finger bones as capsules). Blocked: that reticle's renderer is off and the
    /// last pass skips it this frame. Clear: back at once. Nothing is scaled or moved; the hand idle = never touched.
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
        private static readonly Dictionary<MeshRenderer, bool> coverWasOn = new Dictionary<MeshRenderer, bool>();
        private static readonly HashSet<Renderer> coveredNow = new HashSet<Renderer>();
        private static readonly HashSet<Renderer> housedNow = new HashSet<Renderer>(); // of these: behind the magnifier's housing, not the hand
        private static Transform coverHand, coverWeapon;
        private static CollimatorSight[] coverSights;
        private static bool coverLogged;
        private static readonly ErrorGate coverErrors = new ErrorGate("the hand covering reticles");

        /// <summary>Our hand is on its way or at work, and it covers reticles.</summary>
        internal static bool HandOut => phase != Phase.Idle && !coverErrors.Off;

        internal static Player Owner => player;

        internal static void NotePartialReticle()
        {
        }

        /// <summary>All or nothing: this reticle is under the hand (or behind the housing) this frame.</summary>
        internal static bool ReticleCovered(Renderer r) => r != null && coveredNow.Contains(r);

        /// <summary>Player.IkApply postfix: the hand bones are where they will be drawn.</summary>
        internal static void UpdateReticleCover(Player p)
        {
            if (coverErrors.Off || p == null) return;
            try
            {
                if (p.IsYourPlayer)
                {
                    CheckReticleHandover(p);
                    GameHandHome();
                }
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
                LimbIK[] limbs = Limbs(p);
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
                    MeshRenderer r = sight != null ? sight.CollimatorMeshRenderer : null;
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

        /// <summary>CollimatorSight.TransformLocalRotation (static, not public), read once; identity if missing.</summary>
        private static Quaternion CollimatorTurn()
        {
            if (collimatorTurn.HasValue) return collimatorTurn.Value;
            FieldInfo f = HarmonyLib.AccessTools.Field(typeof(CollimatorSight), "TransformLocalRotation");
            collimatorTurn = f != null && f.GetValue(null) is Quaternion q ? q : Quaternion.identity;
            Log($"reticle cover: the game's collimator turn {collimatorTurn.Value.eulerAngles}{(f == null ? " (not found, none)" : "")}");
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

        /// <summary>Aiming a magnified mode: the scope lens whose picture the game's last pass draws; else null.</summary>
        private static Renderer AimedScopeLens(Player p)
        {
            if (!(p.HandsController is Player.FirearmController fc) || !fc.IsAiming) return null;
            object propagator = Propagator(out _);
            if (propagator == null) return null;
            if (propagatorLens == null) propagatorLens = HarmonyLib.AccessTools.Field(propagator.GetType(), "_opticLensRenderer");
            Renderer lens = propagatorLens?.GetValue(propagator) as Renderer;
            return lens != null && lens.enabled && lens.gameObject.activeInHierarchy ? lens : null;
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

        private static void UncoverReticle(MeshRenderer r)
        {
            coveredNow.Remove(r);
            housedNow.Remove(r);
            if (!coverWasOn.TryGetValue(r, out bool on)) return;
            coverWasOn.Remove(r);
            if (r != null) r.enabled = on;
        }

        // ---- after a covered move: is the aimed reticle still handed to the game's last pass?
        // User 2026-12-10 (vanilla HHS-1, aiming, 3x -> 1x): after the hand left, the 1x had no reticle. Scope Glassplay's
        // log at the same moment: "mode 1: marked as a red dot, but the game did not hand it over". The aimed reticle is
        // drawn only by SSAAPropagator's last pass, which gets it from CameraManager.OpticCameraManagerOnCollimatorUpdated
        // (raised by CollimatorSight.LookAt). For a short while after a covered move, if the aimed scope's active reticle
        // is not the one that pass holds, it is handed over again the game's own way.
        private const float HandoverCheckTime = 2.5f; // covers the whole hand move after the mode change
        private static float handoverUntil = -1f;
        private static bool coveredThisMove;      // something was covered at any time in this move
        private static string handoverLastNote;   // log each different outcome once per check window
        private static MethodInfo collimatorUpdated;
        private static PropertyInfo ssaaProperty;
        private static FieldInfo ssaaProp, ssaaCollimator, propagatorLens;

        /// <summary>
        /// A held mode change was just applied: check the hand-over from now, not only after the move (user 2026-12-10:
        /// the first 3x -> 1x showed its reticle late, after the hand was home; later ones were quick only because the
        /// previous move's check was still running).
        /// </summary>
        internal static void ArmReticleHandover()
        {
            handoverUntil = Time.unscaledTime + HandoverCheckTime;
            handoverLastNote = null;
        }

        private static void HandoverNote(string note)
        {
            if (note == handoverLastNote) return;
            handoverLastNote = note;
            Log("after the move: " + note);
        }

        /// <summary>The game's SSAA and its last-pass propagator (null if missing).</summary>
        private static object Propagator(out object ssaa)
        {
            ssaa = null;
            EFT.CameraControl.CameraManager manager = EFT.CameraControl.CameraManager.Instance;
            if (manager == null) return null;
            if (ssaaProperty == null) ssaaProperty = HarmonyLib.AccessTools.Property(typeof(EFT.CameraControl.CameraManager), "SSAA");
            ssaa = ssaaProperty?.GetValue(manager, null);
            if (ssaa == null) return null;
            if (ssaaProp == null) ssaaProp = HarmonyLib.AccessTools.Field(ssaa.GetType(), "_prop");
            return ssaaProp?.GetValue(ssaa);
        }

        /// <summary>
        /// The parts of the sight the gun is aimed with; null when there is none. While a gun comes into the hands (raid start,
        /// weapon change) the game's list of sights is empty for a moment, and its CurrentScope fails then (his log, 2026-12-26).
        /// </summary>
        private static ScopePrefabCache AimedCache(Player p)
        {
            var pwa = p.ProceduralWeaponAnimation;
            if (pwa == null || pwa.ScopeAimTransforms == null || pwa.ScopeAimTransforms.Count == 0) return null;
            return pwa.CurrentScope?.ScopePrefabCache;
        }

        /// <summary>The aimed scope's active red dot reticle (null: not aiming, or a magnified mode).</summary>
        private static CollimatorSight AimedReticle(Player p, out string why)
        {
            why = null;
            if (!(p.HandsController is Player.FirearmController fc)) { why = "no gun"; return null; }
            if (!fc.IsAiming) { why = "not aiming"; return null; }
            ScopePrefabCache cache = AimedCache(p);
            if (cache == null) { why = "no aimed scope"; return null; }
            for (int i = 0; i < cache.ModesCount; i++)
            {
                CollimatorSight c = cache.GetScopeModeInfo(i)?.CollimatorSight;
                if (c != null && c.isActiveAndEnabled && c.CollimatorMeshRenderer != null) return c;
            }
            why = $"aimed scope {cache.name} has no active red dot reticle (a magnified mode)";
            return null;
        }

        private static MethodInfo setLensCollimator;

        private static void CheckReticleHandover(Player p)
        {
            if (handoverUntil < 0f) return;
            if (Time.unscaledTime > handoverUntil)
            {
                handoverUntil = -1f;
                return;
            }
            if (propagatorCollimator == null) { HandoverNote("the game's last pass was not found"); return; }
            object propagator = Propagator(out object ssaa);
            if (propagator == null || ssaa == null) { HandoverNote("the game's last pass object was not found"); return; }
            Renderer held = propagatorCollimator.GetValue(propagator) as Renderer;
            if (ssaaCollimator == null) ssaaCollimator = HarmonyLib.AccessTools.Field(ssaa.GetType(), "_collimatorRenderer");
            Renderer wanted = ssaaCollimator?.GetValue(ssaa) as Renderer;
            // 1) The game's SSAA holds a reticle its last pass lost (seen aiming and not aiming after our flips): give the
            //    last pass the same one, the way SSAA itself does (SSAAPropagator.SetLensCollimator).
            if (wanted != null && held != wanted && wanted.gameObject.activeInHierarchy)
            {
                if (setLensCollimator == null) setLensCollimator = HarmonyLib.AccessTools.Method(propagator.GetType(), "SetLensCollimator");
                if (setLensCollimator == null) { HandoverNote("the game's SetLensCollimator was not found"); return; }
                setLensCollimator.Invoke(propagator, new object[] { wanted });
                HandoverNote($"the game's last pass held {(held != null ? held.name : "no reticle")}, the game's SSAA {wanted.name}: given to the last pass too");
                return;
            }
            // 2) Aiming a red dot mode that neither holds: hand it over the game's own way (CollimatorSight event handler).
            CollimatorSight active = AimedReticle(p, out string why);
            if (active == null) { HandoverNote(why); return; }
            MeshRenderer mine = active.CollimatorMeshRenderer;
            if (held == mine)
            {
                HandoverNote($"the game's last pass holds the aimed reticle {mine.name} (forceRenderingOff {mine.forceRenderingOff})");
                return;
            }
            if (collimatorUpdated == null) collimatorUpdated = HarmonyLib.AccessTools.Method(typeof(EFT.CameraControl.CameraManager), "OpticCameraManagerOnCollimatorUpdated");
            if (collimatorUpdated == null) { HandoverNote("the game's hand-over method was not found"); return; }
            collimatorUpdated.Invoke(EFT.CameraControl.CameraManager.Instance, new object[] { active });
            Renderer now = propagatorCollimator.GetValue(propagator) as Renderer;
            HandoverNote($"the game's last pass held {(held != null ? held.name : "no reticle")}, not the aimed {mine.name}: handed over again, now {(now != null ? now.name : "none")}");
        }

        /// <summary>The move ended (or the gun / hand changed): every reticle as it was.</summary>
        private static void EndReticleCover()
        {
            seenThroughLogged.Clear();
            if (coveredThisMove)
            {
                coveredThisMove = false;
                handoverUntil = Time.unscaledTime + HandoverCheckTime;
                handoverLastNote = null;
            }
            coveredNow.Clear();
            housedNow.Clear();
            if (gameHandFrame < 0) ReticleDepth.Rest(); // else a move of the game goes on (src/GameHand.cs)
            if (coverWasOn.Count > 0)
            {
                foreach (KeyValuePair<MeshRenderer, bool> entry in coverWasOn)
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

        // ---- the game's last image pass (SSAAPropagator.FillCommandBuffer), optional hook

        private static FieldInfo propagatorCollimator;
        private static readonly ErrorGate lastPassErrors = new ErrorGate("hiding a covered red dot");

        internal static void InstallReticleCover(HarmonyLib.Harmony harmony)
        {
            try
            {
                Type propagator = HarmonyLib.AccessTools.TypeByName("SSAAPropagator");
                MethodInfo fill = propagator != null ? HarmonyLib.AccessTools.Method(propagator, "FillCommandBuffer") : null;
                propagatorCollimator = propagator != null ? HarmonyLib.AccessTools.Field(propagator, "_collimatorRenderer") : null;
                if (fill == null || propagatorCollimator == null)
                {
                    Plugin.Log.LogWarning(Plugin.LogTag + " SSAAPropagator.FillCommandBuffer not found: an aimed red dot may still show over the hand");
                    return;
                }
                harmony.Patch(fill, prefix: new HarmonyLib.HarmonyMethod(typeof(HandDriver), nameof(BeforeLastPass)),
                    postfix: new HarmonyLib.HarmonyMethod(typeof(HandDriver), nameof(AfterLastPass)));
                ReticleDepth.Install(harmony, fill, propagatorCollimator);
            }
            catch (Exception error)
            {
                Plugin.Log.LogWarning(Plugin.LogTag + " the hand covering an aimed red dot is off: " + error.Message);
            }
        }

        private static void BeforeLastPass(object __instance, ref Renderer __state)
        {
            __state = null;
            if (coveredNow.Count == 0 || lastPassErrors.Off) return;
            try
            {
                Renderer r = propagatorCollimator.GetValue(__instance) as Renderer;
                if (!ReticleCovered(r) || (!housedNow.Contains(r) && ReticleDepth.Ready(player))) return; // the arms go in front of it instead
                __state = r;
                propagatorCollimator.SetValue(__instance, null);
            }
            catch (Exception error)
            {
                __state = null;
                lastPassErrors.Fault(error);
            }
        }

        private static void AfterLastPass(object __instance, Renderer __state)
        {
            if ((object)__state == null) return;
            try
            {
                propagatorCollimator.SetValue(__instance, __state);
            }
            catch (Exception error)
            {
                lastPassErrors.Fault(error);
            }
        }
    }
}
