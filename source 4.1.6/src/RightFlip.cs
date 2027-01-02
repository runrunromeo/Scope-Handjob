using System;
using System.Collections.Generic;
using EFT;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// 1.5.0 (dev 0.9.126, user 2026-12-21): a flip magnifier (HHS-1 and the like) worked by the RIGHT hand. The left
    /// hand's fingers cross the sight line on their way, so there the fingers hide the 1x reticle (ReticleCover). The right
    /// hand comes from the side: here the magnifier's own housing hides it, when it really is between the eye and the
    /// reticle, and the hand never does.
    ///
    /// The switch of the mode by the housing is shared with the left hand since 0.9.161: src/FlipSwitch.cs.
    /// </summary>
    internal static partial class HandDriver
    {
        private static bool RightFlips => side == HandSide.Right && !editing && target != null && target.Kind == PartKind.Magnifier;

        /// <summary>Player.IkApply postfix, right hand on a flip magnifier: reticles behind the housing are not drawn.</summary>
        private static void ShellCover(Player p)
        {
            Transform weapon = p.HandsController != null ? p.HandsController.WeaponRoot : null;
            Camera cam = Camera.main;
            if (weapon == null || cam == null || !swinging || swingPieces == null)
            {
                if (coveredNow.Count > 0 || coverWasOn.Count > 0) EndReticleCover();
                if (weapon != null && coverSights == null) FindReticles(weapon); // ready before the flip begins
                return;
            }
            if (coverSights == null || coverWeapon != weapon)
            {
                EndReticleCover();
                FindReticles(weapon);
            }
            Vector3 eye = cam.transform.position;
            Renderer scopeLens = AimedScopeLens(p);
            foreach (CollimatorSight sight in coverSights)
            {
                MeshRenderer r = sight != null ? sight.CollimatorMeshRenderer : null;
                if (r == null) continue;
                bool hidden = false;
                if (r.gameObject.activeInHierarchy)
                {
                    Vector3 lens = r.bounds.center;
                    Vector3 axis = (sight.transform.rotation * Quaternion.Inverse(CollimatorTurn())) * Vector3.forward;
                    Vector3 seen = (lens + axis * 100f - eye).normalized;
                    hidden = !(scopeLens != null && SeenThroughScope(eye, lens, seen, scopeLens)) && BehindShell(eye, lens, seen, r);
                }
                if (!hidden)
                {
                    UncoverReticle(r);
                    continue;
                }
                coveredThisMove = true;
                housedNow.Add(r);
                if (coveredNow.Add(r) && !coverLogged)
                {
                    coverLogged = true;
                    Log($"[right hand] flip {actProgress * 100f:0}%: the housing is in front of the reticle {r.name}: not drawn meanwhile");
                }
                if (!coverWasOn.ContainsKey(r)) coverWasOn[r] = r.enabled;
                else if (r.enabled) coverWasOn[r] = true; // the game switched it on meanwhile: that is what it gets back
                if (r.enabled) r.enabled = false;
            }
        }

        private static void FindReticles(Transform weapon)
        {
            coverHand = null; // a later left-hand move sets its own up again
            coverWeapon = weapon;
            coverLogged = false;
            coverSights = weapon.GetComponentsInChildren<CollimatorSight>(true);
        }
    }
}
