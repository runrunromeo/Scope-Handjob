using System;
using EFT;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// The game's FOV compensation squashes the first-person body and gun along the view, for the picture only:
    /// Player.LateUpdate -> ProceduralWeaponAnimation.StartFovCoroutine -> (First person / Mounting)Strategy.
    /// ApplyFovAdjustments sets the ribcage and the hands hierarchy (the gun) to localScale (1, 1, RibcageScaleCurrent),
    /// e.g. 0.65 while aiming with an FOV scale of 0.65, and the coroutine sets both back to 1 at the end of the frame
    /// (ResetFovAdjustments). The arm IK (Player.IkApply, in VisualPass) runs before that, unsquashed, and so does every
    /// input read in Update (the mode key, the mouse wheel from the hip).
    /// The mouse wheel of a variable scope WHILE AIMING is read later in the frame: OpticComponentUpdater.LateUpdate ->
    /// ScopeZoomHandler.UpdateScope -> GetZoomInput. A move started there measured a squashed hand and gun, and its
    /// wrist target came out about 16 mm along the fingers off (user repro 2026-12-12, WTT Vudu, FOV scale 0.65; the
    /// same move started from the hip, or with the mode key, was right).
    /// Lift() does the game's own reset for the length of a using block, then puts the exact scales back, so the
    /// picture of this frame is unchanged.
    /// </summary>
    internal struct FovSquash : IDisposable
    {
        private Transform ribcage, gun;
        private Vector3 ribcageScale, gunScale;

        internal bool Lifted => ribcage != null;

        /// <summary>The squash that was lifted (the ribcage's localScale z), or 1 when there was none.</summary>
        internal float Squash => ribcage != null ? ribcageScale.z : 1f;

        internal static FovSquash Lift(Player p)
        {
            var s = new FovSquash();
            try
            {
                if (p == null) return s;
                PlayerBones bones = p.PlayerBones;
                Transform rib = bones != null && bones.Ribcage != null ? bones.Ribcage.Original : null;
                if (rib == null || Mathf.Approximately(rib.localScale.z, 1f)) return s; // as the game's reset: nothing to undo
                Transform self = null;
                Player.AbstractHandsController hands = p.HandsController;
                if (hands != null && hands.HandsHierarchy != null) self = hands.HandsHierarchy.Self;

                s.ribcage = rib;
                s.ribcageScale = rib.localScale;
                rib.localScale = Vector3.one;
                if (self != null)
                {
                    s.gun = self;
                    s.gunScale = self.localScale;
                    self.localScale = Vector3.one;
                }
            }
            catch (Exception)
            {
                s.Dispose(); // put back whatever was changed; the move is then measured as before
                return new FovSquash();
            }
            return s;
        }

        public void Dispose()
        {
            if (ribcage != null) ribcage.localScale = ribcageScale;
            if (gun != null) gun.localScale = gunScale;
        }
    }
}
