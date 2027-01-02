using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// A small lever with 3+ notches side by side, worked by the thumb alone (user 2026-12-24, Walther MRS; his two videos): the
    /// fist stays by the sight, the thumb lies on top of it and points across the gun. Each push is ONE movement one way: the
    /// bent thumb straightens and takes the lever to the next notch, then the hand leaves (no coming back). From the last
    /// notch the straight thumb bends and pulls the lever all the way back: one movement the other way, a longer one.
    /// A press kept meanwhile goes on from where the thumb is, again one way. The lever turns under the thumb instead of jumping.
    /// The pose is made with the thumb nearly straight, touching the lever in its first position.
    /// Levers / dials with big steps (BOSS Xe, over 35 deg) keep the short push (SteppedLeverAngle).
    /// A button pose with ThumbSwipe (SUSAT, user 2026-12-25) is that long pull of the MRS on a sight with two modes and nothing
    /// that moves: played backwards from the first mode (the thumb stretches, left to right), as on the MRS from the second.
    /// All places here are metres to the side (across the gun, SideOfPush) from the lever's pivot (swipe: from where the MRS
    /// pivot would be, so that the posed thumb does exactly what it does there).
    /// </summary>
    internal static partial class HandDriver
    {
        private const float ThumbNotchMax = 35f;   // deg, the biggest single notch
        private const float ThumbWholeMax = 90f;   // deg, from the last notch back to the first
        private const float ThumbBeside = 0.004f;  // the thumb's middle is this far behind the lever's, seen the way it pushes
        private const float ThumbRunUp = 0.010f;   // push: starts bent, this much before it touches the lever
        private const float ThumbPast = 0.001f;    // pull back: starts straight, this much past the lever
        private const float ThumbFollow = 0.007f;  // pull back: the thumb goes on this much after the lever has stopped
        private const float ThumbPace = 0.0095f;   // a movement up to this long takes Switch Time (/ Settings.ThumbLeverSpeed), longer ones more
        private const float ThumbHandMax = 0.008f; // the hand moves over at most this much if the thumb lies across the lever anyway
        private const float ThumbFromBehind = 0.04f; // the hand comes in (and leaves) this much further back: clear of the sight's rear edge
        private const float ThumbMiddleShare = 0.7f; // the middle joint bends this much of what the outer one does (his videos)
        private const float ThumbCurlMax = 75f, ThumbStretchMax = 36f; // deg from the posed bend

        // Swipe: the MRS lever's notches, + = away from the hand, and how far the thumb of his MRS pose lies beyond the lever.
        private static readonly float[] SwipeNotches = { -0.0058f, -0.0010f, 0.0042f, 0.0090f };
        private const float SwipeSpare = 0.0284f;

        private static float[] tabs;               // where the lever's end is in each position; null = not such a lever
        private static float thumbPosed;           // where the posed thumb is: touching the lever the pose was made on
        private static float thumbReach;           // where that thumb ends its own push: stretched
        private static float thumbStart, thumbTouch, thumbDone, thumbEnd; // start, touches the lever, lever is in its notch, stops
        private static float thumbSpare, thumbFree; // the posed tip is this far beyond where it would touch; and can still go out this far
        private static bool thumbMeasured;
        private static float handFrom, handTo;     // the hand's place against the posed one; kept press: moves over during the push
        private static bool leverMoves;            // this push turns the lever itself (not when the mode had already changed)
        private static Transform pushedLever;
        private static Vector3 pushedPos;
        private static Quaternion pushedRot;

        private static bool ThumbPushes => tabs != null && plan != null;

        /// <summary>Start of a move (after SetupLeverSteps): is this such a lever, and where are its notches?</summary>
        private static void SetupThumbPush()
        {
            tabs = null;
            // 0.9.177 (user 2026-12-31): the right hand too. The lever, its notches and the way it goes are the sight's own; a right
            // thumb only does the other half of it: it lies across the gun from the right, so what the left one pushes it pulls, and
            // the long way back is its push.
            if (rig != null && rig.FingersFound && rig.Thumb.Joints.Length >= 3) FindNotches();
        }

        private static void FindNotches()
        {
            if (plan.ThumbSwipe)
            {
                UseNotches(SwipeNotches, 0);
                return;
            }
            if (!SteppedLever || !plan.HasLeverEnd) return;
            float[] angles = plan.LeverAngles;
            int n = angles.Length, posed = -1;
            for (int i = 0; i < n; i++)
            {
                if (posed < 0 && Mathf.Abs(angles[i]) < 0.01f) posed = i;
                if (Mathf.Abs(angles[(i + 1) % n] - angles[i]) > (i + 1 < n ? ThumbNotchMax : ThumbWholeMax)) return;
            }
            if (posed < 0) return;
            Vector3 pivot = plan.Anchor.TransformPoint(plan.PushPivotLocal), axis = plan.Anchor.TransformDirection(plan.PushAxisLocal).normalized;
            Vector3 end = plan.Anchor.TransformPoint(plan.LeverEndLocal) - pivot, across = SideOfPush();
            var places = new float[n];
            for (int i = 0; i < n; i++) places[i] = Vector3.Dot(Quaternion.AngleAxis(angles[i], axis) * end, across);
            for (int i = 0; i + 1 < n; i++) // side by side, all one way
                if ((places[i + 1] - places[i]) * (places[1] - places[0]) <= 0f || Mathf.Abs(places[i + 1] - places[i]) < 0.002f) return;
            UseNotches(places, posed);
            Log($"thumb lever: notches {string.Join(" / ", System.Array.ConvertAll(places, x => (x * 1000f).ToString("0.0")))} mm across, now in {leverAt}");
        }

        private static void UseNotches(float[] places, int posed)
        {
            tabs = places;
            thumbPosed = places[posed] - WayFrom(posed) * ThumbBeside;
            thumbReach = places[(posed + 1) % places.Length] - WayFrom(posed) * ThumbBeside;
            // A right thumb stretches to the gun's left. Posed on the last notch (his start pose) that is its long push back; posed on
            // another one the next notch lies the other way, so as far to this side.
            if (side == HandSide.Right && !plan.ThumbSwipe && controller != null && GunFrame(player, out _, out _, out Vector3 outward) &&
                (thumbReach - thumbPosed) * Vector3.Dot(SideOfPush(), outward) > 0f) thumbReach = 2f * thumbPosed - thumbReach;
            leverMoves = false;
            thumbMeasured = false;
            thumbSpare = plan.ThumbSwipe ? SwipeSpare : 0f;
            thumbFree = 1f;
            AimFirst();
        }

        private static void AimFirst()
        {
            if (plan.ThumbSwipe) AimSwipe(false);
            else AimThumb(leverAt, false);
        }

        /// <summary>
        /// Swipe: the MRS pull from the last notch back to the first, or the very same played backwards (from the first mode). The
        /// one ends where the other begins, and the hand is at the same place for both. on = a kept press: from where the thumb is.
        /// </summary>
        private static void AimSwipe(bool on)
        {
            float now = on ? ThumbAt(actProgress) : 0f;
            AimThumb(SwipeNotches.Length - 1, false);
            if (SwipeStretches)
            {
                float start = thumbStart, touch = thumbTouch;
                thumbStart = thumbEnd;
                thumbTouch = thumbDone;
                thumbDone = touch;
                thumbEnd = start;
            }
            if (on) thumbStart = now;
        }

        /// <summary>Swipe, left to right from the first mode on: that is the left thumb stretching, and the right one pulling.</summary>
        private static bool SwipeStretches => leverReverse == (side == HandSide.Right);

        /// <summary>Across the gun, level with the lever's turn (which of the two ways does not matter, it is the same all along).</summary>
        private static Vector3 SideOfPush() =>
            Vector3.Cross(plan.Anchor.TransformDirection(plan.PushAxisLocal), plan.Axis).normalized;

        /// <summary>+1 / -1: the way the lever goes from this position to the next (from the last one: back to the first).</summary>
        private static float WayFrom(int at) => tabs[(at + 1) % tabs.Length] > tabs[at] ? 1f : -1f;

        /// <summary>The next push, from position `at`. on = the thumb is still there from the push before (a kept press).</summary>
        private static void AimThumb(int at, bool on)
        {
            float now = on ? ThumbAt(actProgress) : 0f, hand = on ? HandAt(actProgress) : 0f;
            int n = tabs.Length;
            leverAt = ((at % n) + n) % n;
            float way = WayFrom(leverAt);
            bool push = way * (thumbReach - thumbPosed) > 0f; // the way the thumb straightens; else it bends and pulls
            thumbTouch = tabs[leverAt] - way * ThumbBeside;
            thumbDone = tabs[(leverAt + 1) % n] - way * ThumbBeside;
            thumbStart = thumbTouch - way * (push ? ThumbRunUp : ThumbPast);
            thumbEnd = push ? thumbDone : thumbDone + way * FollowPull(way);
            // Push: the same stroke at every notch. Pull: begins as stretched as a push ends.
            handTo = push ? thumbTouch - thumbPosed : thumbStart - thumbReach;
            // A thumb too short for that stroke, or a hand that would go far over (its index into the sight): a thumb that lies
            // across the lever does all of it further back, so the hand stays; else the hand makes up for what the thumb lacks.
            float outward = Mathf.Sign(thumbReach - thumbPosed), stroke = Mathf.Abs(push ? thumbDone - thumbTouch : thumbReach - thumbPosed);
            float lack = Mathf.Max(0f, stroke - thumbFree), back = Mathf.Min(thumbSpare, lack + Mathf.Max(0f, outward * handTo - ThumbHandMax));
            handTo += outward * (lack - back);
            thumbStart -= outward * back;
            thumbTouch -= outward * back;
            thumbDone -= outward * back;
            thumbEnd -= outward * back;
            // Right hand, the long push back to the first notch: a pull of one short notch comes next, and that begins on the far side of
            // the lever. So this push goes on over it, with the hand further out (where the pulls have it too) and the same thumb stroke;
            // without it a press kept meanwhile found the thumb already past the lever, which then turned by itself (2026-12-31).
            int next = (leverAt + 1) % n;
            if (push && side == HandSide.Right && !plan.ThumbSwipe && WayFrom(next) != way && Mathf.Abs(tabs[(next + 1) % n] - tabs[next]) < 2f * ThumbBeside)
            {
                thumbStart += way * ThumbFollow;
                thumbEnd += way * ThumbFollow;
                handTo += way * ThumbFollow;
            }
            handFrom = on ? hand : handTo;
            if (!on) return;
            thumbStart = now; // one way only: on from here (already past the lever = its pad is on it, it takes it along at once)
            if ((thumbTouch - now) * way < 0f) thumbTouch = now;
            // The hand stays where it is; it only goes along (the same way) where the thumb alone would be too short.
            float need = thumbEnd - thumbPosed - outward * (stroke - lack);
            handTo = push && way * (need - hand) > 0f ? need : hand;
        }

        /// <summary>
        /// Pull: how far the thumb goes on after the lever has stopped. When the next push goes the same way again (one notch after the
        /// other pulled) only half that notch: a press kept meanwhile has to find the lever still ahead of the thumb.
        /// </summary>
        private static float FollowPull(float way)
        {
            int next = (leverAt + 1) % tabs.Length;
            return WayFrom(next) != way ? ThumbFollow : Mathf.Min(ThumbFollow, Mathf.Abs(tabs[(next + 1) % tabs.Length] - tabs[next]) * 0.5f);
        }

        /// <summary>Kept press: the thumb is on the lever, on to the next position from where it is.</summary>
        private static void NextThumbPush()
        {
            if (!thumbLogged) LogThumb();
            PutLeverBack();
            if (plan.ThumbSwipe)
            {
                leverReverse = !leverReverse;
                AimSwipe(true);
            }
            else AimThumb(leverAt + 1, true);
            actProgress = 0f;
            leverMoves = true;
        }

        /// <summary>Where the thumb is at press progress p.</summary>
        private static float ThumbAt(float p)
        {
            return Mathf.Lerp(thumbStart, thumbEnd, Ease(Mathf.Clamp01(p)));
        }

        /// <summary>How far the hand is moved over from its posed spot.</summary>
        private static float HandAt(float p)
        {
            return Mathf.Lerp(handFrom, handTo, Ease(Mathf.Clamp01(p)));
        }

        /// <summary>How much of its way the lever has done (0..1).</summary>
        private static float LeverShare() =>
            Mathf.Abs(thumbDone - thumbTouch) < 1e-5f ? 1f : Mathf.Clamp01((ThumbAt(actProgress) - thumbTouch) / (thumbDone - thumbTouch));

        /// <summary>The magnification / reticle changes in the middle of the lever's own way.</summary>
        private static bool HalfPressed() => ThumbPushes ? LeverShare() >= 0.5f : actProgress >= 0.5f;

        /// <summary>The hand by the notch it works on, and coming in from a little further back.</summary>
        private static void PlaceThumbHand(ref Vector3 pos, ref Vector3 approach)
        {
            pos += SideOfPush() * HandAt(actProgress);
            approach -= plan.Axis * ThumbFromBehind;
        }

        /// <summary>Longer movements take longer; 1 = Switch Time.</summary>
        private static float ThumbPushPace() => Settings.ThumbLeverSpeed * Mathf.Clamp(ThumbPace / Mathf.Max(0.001f, Mathf.Abs(thumbEnd - thumbStart)), 0.4f, 1f);

        /// <summary>The thumb onto its place (the hand copy is at this frame's spot, moved over by PlaceThumbHand).</summary>
        private static void PlaceThumb()
        {
            rig.LoadFingers(plan.Fingers);
            if (!thumbMeasured) MeasureThumb();
            Vector3 mark = rig.Thumb.Tip + SideOfPush() * (ThumbAt(actProgress) - thumbPosed - HandAt(actProgress));
            ThumbTo(rig.Thumb.Joints[0], rig.Thumb.Joints[1], rig.Thumb.Joints[2], rig.Thumb.AxisParent[2], rig.Thumb.TipLocal, mark);
            thumbOff = Vector3.Distance(rig.Thumb.Tip, mark);
        }

        /// <summary>
        /// First frame of a move, the hand copy at its spot with the posed fingers: does the thumb only touch the lever or lie across
        /// it (user's pose 2026-12-24: 30 mm further), and how far can it stretch from there? Then the push is worked out again.
        /// </summary>
        private static void MeasureThumb()
        {
            thumbMeasured = true;
            Finger thumb = rig.Thumb;
            float outward = Mathf.Sign(thumbReach - thumbPosed);
            Vector3 across = SideOfPush() * outward, tip = thumb.Tip, root = thumb.Joints[0].position;
            float place = Vector3.Dot(tip - plan.Anchor.TransformPoint(plan.PushPivotLocal), across) - outward * HandAt(actProgress);
            if (!plan.ThumbSwipe) thumbSpare = Mathf.Max(0f, place - outward * thumbPosed);
            thumbFree = RoomToStretch(tip - root, across, StraightThumb(thumb.Joints[0], thumb.Joints[1], thumb.Joints[2], thumb.AxisParent[2], thumb.TipLocal));
            AimFirst();
            if (thumbMeasured) Log($"thumb lever: the posed tip is {thumbSpare * 1000f:0.0} mm beyond the lever, the thumb alone goes {thumbFree * 1000f:0.0} mm further out, the hand {HandAt(0f) * outward * 1000f:0.0} mm over");
        }

        /// <summary>How far the tip can go that way before the thumb is straight (a hair less, so it never quite locks).</summary>
        private static float RoomToStretch(Vector3 tip, Vector3 way, float straight)
        {
            float along = Vector3.Dot(tip, way), rest = along * along + straight * straight - tip.sqrMagnitude;
            return rest <= 0f ? 0f : Mathf.Max(0f, Mathf.Sqrt(rest) - along - 0.0003f);
        }

        private static float thumbOff;
        private static bool thumbLogged;

        private static void LogThumb() =>
            Log($"thumb lever: {(plan.ThumbSwipe ? SwipeStretches ? "swipe, the MRS one backwards" : "swipe as on the MRS" : leverAt + " -> " + (leverAt + 1) % tabs.Length)}, thumb {thumbStart * 1000f:0.0} -> {thumbEnd * 1000f:0.0} mm across, " +
                $"off its mark {thumbOff * 1000f:0.0} mm, lever {(plan.ThumbSwipe ? "none" : leverMoves ? "turned with it" : "had moved before")}");

        /// <summary>
        /// Brings the thumb tip to a point as in his videos: the middle and the outer joint bend or stretch in one plane (the outer
        /// joint's) until the tip is as far from the thumb's base as the point is, then the whole thumb swings at its base. Bent,
        /// the knuckle stands up; straight, the thumb lies flat.
        /// </summary>
        private static void ThumbTo(Transform j0, Transform j1, Transform j2, Vector3 axis2, Vector3 tipLocal, Vector3 mark)
        {
            Vector3 p0 = j0.position, p1 = j1.position, p2 = j2.position, tip = j2.TransformPoint(tipLocal);
            Vector3 axis = j2.parent.TransformDirection(axis2).normalized;
            float want = (mark - p0).magnitude, lo = Straightest(p0, p1, p2, tip, axis), hi = ThumbCurlMax;
            for (int i = 0; i < 12; i++)
            {
                float mid = (lo + hi) * 0.5f;
                if ((Bent(p1, p2, tip, axis, mid) - p0).magnitude > want) lo = mid; // still too far out: bend more
                else hi = mid;
            }
            float bend = (lo + hi) * 0.5f;
            Vector3 from = Bent(p1, p2, tip, axis, bend) - p0, to = mark - p0;
            j1.rotation = Quaternion.AngleAxis(bend * ThumbMiddleShare, axis) * j1.rotation;
            j2.rotation = Quaternion.AngleAxis(bend, axis) * j2.rotation;
            if (from.sqrMagnitude > 1e-8f && to.sqrMagnitude > 1e-8f) j0.rotation = Quaternion.FromToRotation(from, to) * j0.rotation;
        }

        /// <summary>Where the tip is with the middle and the outer joint bent this much more than now.</summary>
        private static Vector3 Bent(Vector3 p1, Vector3 p2, Vector3 tip, Vector3 axis, float a) =>
            p1 + Quaternion.AngleAxis(a * ThumbMiddleShare, axis) * (p2 - p1 + Quaternion.AngleAxis(a, axis) * (tip - p2));

        /// <summary>The bend (deg from now) with the tip furthest from the thumb's base.</summary>
        private static float Straightest(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 tip, Vector3 axis)
        {
            float a = 0f;
            while (a > -ThumbStretchMax && (Bent(p1, p2, tip, axis, a - 3f) - p0).sqrMagnitude > (Bent(p1, p2, tip, axis, a) - p0).sqrMagnitude) a -= 3f;
            return a;
        }

        private static float StraightThumb(Transform j0, Transform j1, Transform j2, Vector3 axis2, Vector3 tipLocal)
        {
            Vector3 p0 = j0.position, p1 = j1.position, p2 = j2.position, tip = j2.TransformPoint(tipLocal), axis = j2.parent.TransformDirection(axis2).normalized;
            return (Bent(p1, p2, tip, axis, Straightest(p0, p1, p2, tip, axis)) - p0).magnitude;
        }

        /// <summary>
        /// Every frame of the push: the lever turns while the thumb is on it. Each notch is another object (one per mode), so
        /// until the mode changes the old one is turned forward, after it the new one comes the rest of the way.
        /// </summary>
        private static void PushLever()
        {
            if (!ThumbPushes) return;
            if (actProgress >= 1f && !thumbLogged) LogThumb();
            thumbLogged = actProgress >= 1f;
            if (!leverMoves || target.Levers == null || target.Levers.Length != tabs.Length) return;
            int next = (leverAt + 1) % tabs.Length;
            Transform lever = target.Levers[modeDone ? next : leverAt];
            if (lever != pushedLever)
            {
                PutLeverBack();
                if (lever == null) return;
                pushedLever = lever;
                pushedPos = lever.localPosition;
                pushedRot = lever.localRotation;
            }
            if (lever == null) return;
            if (actProgress >= 1f)
            {
                PutLeverBack();
                return;
            }
            float done = LeverShare();
            float turn = (plan.LeverAngles[next] - plan.LeverAngles[leverAt]) * (modeDone ? done - 1f : done);
            lever.localPosition = pushedPos;
            lever.localRotation = pushedRot;
            Vector3 pivot = plan.Anchor.TransformPoint(plan.PushPivotLocal);
            Quaternion q = Quaternion.AngleAxis(turn, plan.Anchor.TransformDirection(plan.PushAxisLocal).normalized);
            lever.SetPositionAndRotation(pivot + q * (lever.position - pivot), q * lever.rotation);
        }

        /// <summary>The lever object back to its own place (push over, or cut short).</summary>
        private static void PutLeverBack()
        {
            if (pushedLever != null)
            {
                pushedLever.localPosition = pushedPos;
                pushedLever.localRotation = pushedRot;
            }
            pushedLever = null;
        }
    }
}
