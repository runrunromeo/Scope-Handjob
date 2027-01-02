using System;
using EFT;
using EFT.InputSystem;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// 1.5.0 (dev 0.9.181, user 2027-01-01): "with the gun hard in the shoulder the stance cannot change: aiming stays aiming until
    /// it is eased off, every other stance the same". So from the pull-in (src/RightBrace.cs) until the gun STARTS to ease off (his second word the
    /// same day; before, it was until the right hand had the grip again, 0.45 s later), aiming neither starts nor ends, no Stance Overhaul
    /// stance comes or goes and the game's own left shoulder waits.
    /// What the player asked for meanwhile is kept, the last word counts, and is done the moment the gun is free.
    ///
    /// How: the left shoulder key is kept at GamePlayerOwner.TranslateCommand. Aiming is kept at ToggleAim / SetAim: whoever starts it (the
    /// key, UIFixes' repeated try, the game after a wall), but only the KEY is kept from ending it (an aim command came in the same frame:
    /// what that key does differs by version and its hold / toggle setting); anything else that ends it is the game's need (falling, a
    /// wall, sprinting) and goes through. Stance Overhaul changes its stance in one place only, Reconcile(): StanceSupport.Right.cs.
    /// Sprinting, a mount, another gun or the pose editor end the lock at once. A hand resting on a zoom ring lets go of it when
    /// something waits (KnobHold), or the player would be held in the old stance for the whole Let Go After No Zoom time.
    /// </summary>
    internal static partial class HandDriver
    {
        private static bool gunLocked;
        private static bool? aimAsked;       // what the aim key wants once the gun is free, if that is not what it is now
        private static Action leftAsked;     // the left shoulder key was pressed (an odd number of times)
        private static Player.FirearmController lockGun;
        private static float lockedAt;
        private static int aimKeyFrame = -1; // an aim key command came in this frame
        private static readonly ErrorGate lockErrors = new ErrorGate("keeping the stance");

        /// <summary>The gun is held in the shoulder: no change of stance now.</summary>
        internal static bool GunLocked => gunLocked && !lockErrors.Off && LockHolds();

        /// <summary>Aiming or a stance was asked for and waits for the gun to be free.</summary>
        private static bool StanceWaits => gunLocked && (aimAsked.HasValue || leftAsked != null || StanceSupport.StanceAsked);

        private static bool LockHolds() =>
            braceWanted && !editing && !TuningHold &&
            TryGetMainController(out Player p, out Player.FirearmController fc) && GameObj.Same(fc, lockGun) && Alive(p) &&
            !p.IsSprintEnabled && p.MovementContext != null && !p.MovementContext.IsInMountedState;

        /// <summary>Plugin.Update, before anything that aims or shoots.</summary>
        private static void TickStanceLock()
        {
            if (!gunLocked && !braceWanted) return;
            if (lockErrors.Off) return;
            try
            {
                if (!gunLocked)
                {
                    lockGun = braceGun;
                    if (!LockHolds()) return;
                    gunLocked = true;
                    lockedAt = Time.time;
                    aimAsked = null;
                    leftAsked = null;
                    return;
                }
                if (!LockHolds()) Unlock();
            }
            catch (Exception error)
            {
                gunLocked = false;
                aimAsked = null;
                leftAsked = null;
                lockErrors.Fault(error);
            }
        }

        private static void Unlock()
        {
            bool? aim = aimAsked;
            Action left = leftAsked;
            gunLocked = false;
            aimAsked = null;
            leftAsked = null;
            bool same = TryGetMainController(out Player p, out Player.FirearmController fc) && GameObj.Same(fc, lockGun) && Alive(p);
            string stance = StanceSupport.LockEnded(same);
            if (!same) return;
            bool now = fc.IsAiming, change = aim.HasValue && aim.Value != now && aimAway == AimAway.None && !(aim.Value && (p.IsSprintEnabled || p.IsInventoryOpened));
            if (aim.HasValue || left != null || stance != null)
                Log($"[stance lock] the gun is free after {Time.time - lockedAt:0.00} s: {(change ? (aim.Value ? "aiming starts" : "aiming ends") : now ? "still aiming" : "not aiming")}" +
                    (left != null ? ", left shoulder key" : "") + (stance != null ? ", " + stance : ""));
            left?.Invoke();
            if (change) OwnAim(fc, aim.Value);
        }

        /// <summary>GamePlayerOwner.TranslateCommand prefix: true = this key is kept until the gun is free.</summary>
        internal static bool KeepStanceKey(GamePlayerOwner owner, ECommand command)
        {
            if (!gunLocked) return false;
            if (command == ECommand.ToggleAlternativeShooting || command == ECommand.EndAlternativeShooting || command == ECommand.PressAlternativeShooting) aimKeyFrame = Time.frameCount; // on to the game, which asks ToggleAim / SetAim
            if (command != ECommand.LeftStanceToggle && command != ECommand.PressAlternativeShooting) return false;
            try
            {
                if (owner == null || owner.Player != player || !GunLocked) return false;
                if (command == ECommand.PressAlternativeShooting)
                {
                    // Key down while aiming (let go and pressed again): the game has nothing to do and asks nobody.
                    if (aimAway == AimAway.None && lockGun.IsAiming) AskAim(true, true);
                    return false;
                }
                leftAsked = leftAsked == null ? () => owner.TranslateCommand(command) : (Action)null;
                Log($"[stance lock] left shoulder key: {(leftAsked != null ? "waits until the gun is free" : "pressed again, nothing waits")}");
                return true;
            }
            catch (Exception error)
            {
                lockErrors.Fault(error);
                return false;
            }
        }

        private static void AskAim(bool want, bool now)
        {
            bool? ask = want == now ? (bool?)null : want;
            if (ask == aimAsked) return;
            aimAsked = ask;
            Log($"[stance lock] {(ask.HasValue ? (want ? "aiming waits until the gun is free" : "aim key let go: aiming goes on until the gun is free") : now ? "aim key again: aiming just goes on" : "aim key let go: no aiming after this")}");
        }

        /// <summary>ToggleAim / SetAim while the gun is locked: false = kept.</summary>
        private static bool LockLetsAim(Player.FirearmController fc, bool toggle, bool on)
        {
            bool now = fc.IsAiming, key = aimKeyFrame == Time.frameCount, want = toggle ? !(key ? aimAsked ?? now : now) : on;
            if (!key && (!want || now)) return true; // the game ends it, or it is there already
            AskAim(want, now);
            return want == now && !toggle;
        }
    }
}
