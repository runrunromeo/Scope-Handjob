using System;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// The fingers on the way (0.9.134, user 2026-12-22: in slow motion the hand already makes the gesture of where it is
    /// going while still under way). EFT mixes our finger copy in by the copy's distance (15 cm -> 1 cm), and the last 7 cm
    /// take half of the time, so the posed shape was there long before the hand. Now the copy sits right on the hand and the
    /// mix is made here: off the grip the hand goes loose, from about half way it slowly makes the posed shape and has it
    /// just as it arrives (0.9.135, user: only close to the part, as in 0.9.134, the change was too quick and hurried).
    /// Going home the same: from about half way it slowly takes the gun's grip, done as it gets there.
    /// </summary>
    internal static partial class HandDriver
    {
        private const float LetGoOver = 0.10f;  // m from the grip over which the hand goes loose
        private const float ShapeFrom = 0.35f;  // share of the reach time at which it starts to make the posed shape (done at 1)
        private const float GripFrom = 0.55f;   // going home: share of the time still left when it starts to take the grip (done at 0)

        // The hand has been on the part: from here on the grip is taken slowly (GripFrom); until then it is let go of quickly.
        // It changes only on the part, where both give the same, so a move cut short on its way does not jump.
        private static bool beenOnPart;

        private static Quaternion[] looseFingers, looseFor;
        private static bool looseBroken; // the game does not give its finger shape: EFT's own mix is left as it is, said once in the log

        /// <summary>
        /// The game's own finger shape of this frame (weapon animation / grip), by bone: what the hand has on the grip.
        /// Called directly: the 4.1.6 delegate could not be made here (it returns the engine's Quaternion, ours is our own
        /// struct) and gave null without a word, so up to 0.9.158 every sight had EFT's mix: the gesture ready far too early.
        /// </summary>
        private static Quaternion GripFinger(HandPoser poser, int bone) => poser.GetFingerRotation(bone);

        /// <summary>Works out this move's loose hand if it has none yet. False = not possible, EFT's own mix stays.</summary>
        private static bool LooseReady()
        {
            if (looseBroken || rig == null || rig.Poser == null || !rig.FingersFound) return false;
            if (plan?.Fingers == null || plan.Fingers.Length != rig.CopyBones.Length) return false;
            if (ReferenceEquals(looseFor, plan.Fingers) && looseFingers != null) return true;
            Quaternion[] now = rig.SaveFingers();
            try
            {
                looseFingers = rig.LooseFingers(plan.Fingers, i => GripFinger(rig.Poser, i));
                looseFor = plan.Fingers;
            }
            catch (Exception error)
            {
                looseBroken = true;
                Plugin.Log.LogError(Plugin.LogTag + " the game's finger shape cannot be read, the gesture is made by the game's own rule: " + error.Message);
            }
            rig.LoadFingers(now);
            return !looseBroken;
        }

        /// <summary>How far the posed shape is made at e of the move (0 = loose, 1 = posed).</summary>
        private static float ShapeAt(float e, float from) => Ease((e - from) / (1f - from));

        /// <summary>The left hand's fingers this frame (Step, after its place is known).</summary>
        private static void ShapeLeftFingers(float e, Vector3 grip, Vector3 part)
        {
            if (fingerTurning == FlipMover.WholeHand && !ThumbPushes) rig.LoadFingers(plan.Fingers); // else the flick / the pushing thumb set them this frame
            if (e >= 1f) beenOnPart = true;
            if (e >= 1f || !LooseReady()) return; // on the part: the posed shape, the copy is on its spot
            float form = ShapeAt(e, ShapeFrom);
            float letGo = beenOnPart ? Ease(e / GripFrom)
                : Ease(Vector3.Distance(bonePosition, grip) / Mathf.Max(0.001f, Mathf.Min(LetGoOver, Vector3.Distance(grip, part) * 0.4f)));
            MixFingers(form, letGo, letGo);
            OpenOff(PeelOpen * PeelNow(e, part));
            WatchShape(e, form);
        }

        // A flip magnifier is held with the fingers over its top while the hand comes and goes from the side (0.9.161, user
        // 2026-12-25, UH-1 / LCO + G33: the fingers swept 10 to 20 mm through the top of the magnifier). Off its spot the hand
        // tips back and the fingers open, as anyone lets go of something; both fade out on the way to the grip. Worked out on
        // the models of nine such pairs: 15 / 15 keeps all fingers out, there and back, in line and aside.
        private const float PeelTurn = 15f;  // degrees the hand tips back
        private const float PeelOpen = 15f;  // degrees each joint opens (thumb: half)
        private const float PeelOver = 0.05f; // m off its spot over which both grow

        private static float PeelNow(float e, Vector3 part)
        {
            if (e >= 1f || target.Kind != PartKind.Magnifier || target.IsCover || plan.FlipMover != FlipMover.WholeHand || plan.FlipFollow < 0.99f || !rig.FingersFound) return 0f;
            return Mathf.Sin(Mathf.PI * 0.5f * Mathf.Clamp01(Vector3.Distance(bonePosition, part) / PeelOver)) * Ease(e / 0.5f);
        }

        /// <summary>Turns the hand (its wrist stays) so that the fingertips go away from the magnifier, towards the back of the hand.</summary>
        private static void TipBack(float e, Vector3 part, Quaternion partTurn)
        {
            float peel = PeelNow(e, part);
            if (peel <= 0.001f) return;
            rig.RootFromIkBone(Vector3.zero, partTurn, out _, out Quaternion root);
            boneRotation = Quaternion.AngleAxis(PeelTurn * peel, Vector3.Cross(root * rig.ForwardLocal, root * -rig.NormalLocal).normalized) * boneRotation;
        }

        private static void OpenOff(float deg)
        {
            if (deg <= 0.01f) return;
            foreach (Finger f in rig.Fingers)
                for (int k = 0; k < f.Joints.Length; k++)
                    if (f.CurlAxis[k] != Vector3.zero)
                        f.Joints[k].localRotation = Quaternion.AngleAxis(f == rig.Thumb ? -0.5f * deg : -deg, f.CurlAxis[k]) * f.Joints[k].localRotation;
        }

        /// <summary>From the shape the copy has (the posed one): loose by 1 - form, the gun's grip by 1 - letGo; the copy goes onto the hand.</summary>
        private static void MixFingers(float form, float letGo, float letGoIndex)
        {
            Transform[] bones = rig.CopyBones;
            Transform indexBase = rig.Index.Joints[0];
            for (int i = 1; i < bones.Length; i++)
            {
                Quaternion q = Quaternion.Slerp(looseFingers[i], bones[i].localRotation, form);
                float free = bones[i].IsChildOf(indexBase) ? letGoIndex : letGo;
                bones[i].localRotation = free < 1f ? Quaternion.Slerp(GripFinger(rig.Poser, i), q, free) : q;
            }
            rig.RootFromIkBone(bonePosition, boneRotation, out Vector3 pos, out Quaternion rot);
            rig.Root.SetPositionAndRotation(pos, rot);
        }

        // Thumb flicking a lens cover open: degrees the other fingers curl in with it (knuckle, middle, tip).
        private static readonly float[] SqueezeBend = { 12f, 16f, 10f };

        /// <summary>
        /// While the thumb flicks a lens cover open the other four fingers close a little towards the palm with it, as if
        /// lightly making a fist (0.9.136, user 2026-12-22, Aimpoint CS). They loosen again on the way home. amount: 0 = the
        /// posed shape, 1 = the thumb has done its flick. Called with the posed shape on the copy.
        /// </summary>
        private static void SqueezeWithThumb(float amount)
        {
            float squeeze = amount * Settings.ThumbSqueeze;
            if (squeeze <= 0f) return;
            foreach (Finger f in rig.Fingers)
            {
                if (f == rig.Thumb) continue;
                float share = f == rig.Index ? 0.8f : 1f; // it is bent the most already
                for (int k = 0; k < f.Joints.Length; k++)
                    f.Joints[k].localRotation = Quaternion.AngleAxis(squeeze * share * SqueezeBend[Mathf.Min(k, SqueezeBend.Length - 1)], f.CurlAxis[k]) * f.Joints[k].localRotation;
            }
        }

        private static float shapeBegan = -1f; // Debug Log, once per move: share of the reach at which the posed shape began
        private static bool shapeLogged;

        private static void WatchShape(float e, float form)
        {
            if (phase != Phase.Reach || shapeLogged) return;
            if (shapeBegan < 0f && form > 0.02f) shapeBegan = e;
            if (form < 0.98f) return;
            shapeLogged = true;
            Log($"fingers: loose on the way, the posed shape made from {shapeBegan * 100f:0}% to {e * 100f:0}% of the reach ({side} hand)");
        }
    }
}
