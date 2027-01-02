namespace ScopeHandjob
{
    /// <summary>
    /// Which sight a mode key press is for. The game counts: sights in order of their item ids, each as many as its item says it
    /// has scopes (ScopesCount), and moves on the one whose count is Weapon.AimIndex. That number really counts AIM POINTS of
    /// the models. WTT-Armory's Aimpoint CS has two aim points (red dot, iron sight on top) but says one scope, so with it on
    /// the gun every later sight is one off: aiming through a canted PK-06 the key switched the Holosun, aiming through the
    /// Holosun it switched nothing (user 2026-12-28). Nothing of the game in here, so it can be tested on its own.
    /// </summary>
    internal static class AimedSight
    {
        /// <summary>
        /// The state the press belongs to when the game picked another one (or none); -1 = leave the request as it is.
        /// aimSights / aimBones: the gun's aim points in the game's order (sight item id or null, a number for the bone).
        /// aimIndex: the selected one. stateSights: the sight of each state in the request. moved: the state it moves on, -1 = none.
        /// </summary>
        internal static int Target(string[] aimSights, int[] aimBones, int aimIndex, string[] stateSights, int moved)
        {
            if (aimIndex < 0 || aimIndex >= aimSights.Length) return -1;
            string sight = aimSights[aimIndex];
            if (sight == null) return -1; // the gun's own iron sights
            if (moved != (aimIndex < stateSights.Length ? aimIndex : -1)) return -1; // not the game's own count: another mod's request
            // Two aim points on one bone: only a mod does that (Make Magnifier Great Again's clip-on in front of a scope), and it
            // sorts out the mode key itself. OrphanPress knows that case.
            for (int i = 0; i < aimBones.Length; i++)
                for (int j = i + 1; j < aimBones.Length; j++)
                    if (aimBones[i] == aimBones[j]) return -1;

            int scope = 0; // which of its sight's aim points: 0 = the first
            for (int i = 0; i < aimIndex; i++)
                if (aimSights[i] == sight) scope++;
            int target = -1;
            for (int i = 0; i < stateSights.Length; i++)
            {
                if (stateSights[i] != sight) continue;
                target = i; // more aim points than scopes (the Aimpoint CS's iron sight): the sight's last scope
                if (scope-- == 0) break;
            }
            return target == moved ? -1 : target;
        }
    }
}
