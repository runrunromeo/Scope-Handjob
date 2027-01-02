using System;
using EFT;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// 1.5.0 (dev 0.9.196, user 2027-01-02: with the right hand on the sight the mode key makes the left hand give a jerk, the mouse wheel does not; with
    /// changed hands it is the right hand). A mode change plays the game's own "mod switch" clip. It moves two markers of the gun's skeleton: the spot of the
    /// left hand (5 mm), and on some guns the reference the game measures that spot against (71 mm on his RSASS). The hand holds the foregrip only while the
    /// two are together; 71 mm apart it is drawn 71 % in the hold for the bare handguard: 59 deg round and back within 0.4 s (an M4 without a foregrip: 1.5 mm,
    /// both holds are nearly the same there). The right hand that holds the handguard as its mirror image (src/HandSwap.cs) went along. When the left hand
    /// works the sight nobody sees it: it is ours then. So both markers stay where they were on the gun when the move began, until the move is over and the
    /// clip has played out. The clip's move of the gun and its click are left alone. Reload, check, another gun: the game has its hand back at once;
    /// so too when the inventory opens (his log the same night: a backpack opened right after a mode change, the left hand stuck to the handguard for a second)
    /// or anything else moves the spot farther than the clip does. With changed hands that waits until both hands are home: the right one holds on there.
    /// </summary>
    internal static partial class HandDriver
    {
        private const float SteadyPlayed = 0.003f; // m off the held spot: nearer and the clip is over
        private const float SteadyFar = 0.05f;     // m off the held spot: no clip of ours to hold against, the game wants the hand
        private const float SteadyWait = 1.2f;     // s after the move the clip may still take
        private const float SteadyFade = 0.25f, SteadyQuick = 0.08f;
        private static readonly ErrorGate steadyErrors = new ErrorGate("holding the handguard still");
        private static bool steady;
        private static Player steadyPlayer;
        private static Player.FirearmController steadyGun;
        private static Transform steadyMarker, steadyReference, steadyFrame; // the left hand's spot; what the game measures it against; what of the gun both are held against
        private static Vector3 steadyPos, steadyRefPos;
        private static Quaternion steadyRot;
        private static float steadyShare, steadyEnded;

        /// <summary>Every frame of your own player, before any hand is placed.</summary>
        internal static void SteadyHandguard(Player p)
        {
            bool right = phase != Phase.Idle && phase != Phase.Planning && side == HandSide.Right && p == player, swapped = SwapOn && p == swapPlayer;
            if ((!steady && !right && !swapped) || steadyErrors.Off || (steady && p != steadyPlayer)) return;
            try
            {
                SteadyNow(p, right ? controller : swapped ? swapGun : null, swapped);
            }
            catch (Exception error)
            {
                steady = false;
                steadyErrors.Fault(error);
            }
        }

        private static void SteadyNow(Player p, Player.FirearmController gun, bool swapped)
        {
            var markers = Markers(p);
            Transform marker = markers != null && markers.Length > 0 ? markers[0] : null;
            if (!steady)
            {
                if (gun == null || editing || gunTookHand || borrowedHand != null || marker == null || p.IsInventoryOpened || !Calm(gun)) return;
                var targets = IkTargets(p);
                steadyFrame = targets != null && targets.Length > 0 && targets[0] != null ? targets[0] : marker.parent;
                if (steadyFrame == null) return;
                steady = true;
                steadyPlayer = p;
                steadyGun = gun;
                steadyMarker = marker;
                steadyPos = steadyFrame.InverseTransformPoint(marker.position);
                steadyRot = Quaternion.Inverse(steadyFrame.rotation) * marker.rotation;
                var references = GripReferences(p);
                steadyReference = references != null && references.Length > 0 ? references[0] : null;
                if (steadyReference != null && (steadyReference == steadyFrame || steadyFrame.IsChildOf(steadyReference) || marker.IsChildOf(steadyReference))) steadyReference = null; // a bare marker only
                if (steadyReference != null && Vector3.Distance(marker.position, steadyReference.position) > 0.01f)
                {
                    steady = false; // the game has the hand off the gun right now: not a place to hold
                    return;
                }
                if (steadyReference != null) steadyRefPos = steadyFrame.InverseTransformPoint(steadyReference.position);
                steadyShare = 1f;
            }
            if (marker == null || marker != steadyMarker || steadyFrame == null || steadyGun == null || (gun != null && !ReferenceEquals(gun, steadyGun)) || borrowedHand != null)
            {
                steady = false; // another gun or foregrip: nothing to hold against any more
                return;
            }
            bool calm = Calm(steadyGun) && !gunTookHand;
            Vector3 pos = marker.position, held = steadyFrame.TransformPoint(steadyPos);
            Quaternion rot = marker.rotation, heldRot = steadyFrame.rotation * steadyRot;
            bool measured = steadyReference != null;
            Vector3 reference = measured ? steadyReference.position : pos, heldReference = measured ? steadyFrame.TransformPoint(steadyRefPos) : pos;
            bool wanted = !swapped && (p.IsInventoryOpened || Vector3.Distance(pos, held) > SteadyFar);
            if (gun != null && calm && !wanted)
            {
                steadyShare = Mathf.MoveTowards(steadyShare, 1f, Time.deltaTime / SteadyQuick);
                steadyEnded = Time.time;
            }
            else if (!calm || wanted || steadyShare < 1f || (Vector3.Distance(pos, held) < SteadyPlayed && Vector3.Distance(reference, heldReference) < SteadyPlayed) || Time.time - steadyEnded > SteadyWait)
                steadyShare = Mathf.MoveTowards(steadyShare, 0f, Time.deltaTime / (calm ? SteadyFade : SteadyQuick));
            if (steadyShare <= 0f)
            {
                steady = false;
                return;
            }
            float share = Ease(steadyShare);
            marker.SetPositionAndRotation(Vector3.Lerp(pos, held, share), Quaternion.Slerp(rot, heldRot, share));
            if (measured) steadyReference.position = Vector3.Lerp(reference, heldReference, share);
        }

        private static bool Calm(Player.FirearmController gun) => !gun.IsInReloadOperation() && FreeOperation(gun.CurrentOperation);
    }
}
