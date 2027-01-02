using System;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// A gun too heavy to hold up with one hand (user 2027-01-01): the left hand stays on the handguard and presses it into the
    /// shoulder, the right hand works the sight. Too heavy = Stance Overhaul would not let you tactical sprint with it, so that both
    /// mods agree: heavier than the weight limit, longer than 6 inventory cells, or not above the ergonomics limit; Strength moves
    /// both limits. The player may set limits of their own (F12 Heavy Guns Definition). Fontaine, Stance Overhaul's author, agreed to this and to reading the player's own limits there (2027-01-01). Not taken over:
    /// being a scav, health (they are about you, not about the gun).
    /// F12 Heavy Guns Animation: Left Hand = nothing of this; Mounted Only = such a gun's sights cannot be worked until it is mounted (MountFirst).
    /// Pistols never count. A mounted gun rests on something: the left hand works the sight. A sight without a right-hand pose: too.
    /// The gun is judged when it is drawn and then once a second. Judged too heavy it stays so until it is put away or something but its rounds
    /// changes, so the hands do not change over in the middle of a magazine. The hand in use changes only while both are at home.
    /// </summary>
    internal static partial class HandDriver
    {
        private const float MostWeight = 7.5f, LeastErgo = 10f; // as far as Strength takes them
        private const float WeighEvery = 1f;           // s

        // The guns Stance Overhaul's server data calls bullpups: AUG A3 and A1, MDR 5.56 and 7.62, ASh-12. Only for our own limits; in sync its own word counts.
        private static readonly string[] Bullpups = { "63171672192e68c5460cebc5", "62e7c4fba689e8c9c50dfc38", "5c488a752e221602b412af63", "5dcbd56fdbd3d91b3e5468d5", "5cadfbf7ae92152ac412eeef" };

        private static Player.FirearmController weighedGun;
        private static bool tooHeavy;
        private static float weighAgainAt, weighedErgo, weighedLimit, weighedErgoLimit;
        private static int weighedCells, weighedCellsLimit;
        private static readonly ErrorGate heavyErrors = new ErrorGate("heavy guns");

        private static bool leftNext; // the last sight asked for gets the left hand

        /// <summary>Your gun now: the right hand works its sights.</summary>
        internal static bool HeavyGun { get; private set; }

        /// <summary>A heavy gun's sight without a right-hand pose: the left hand as on any other gun.</summary>
        private static bool LeftOnly(ScopeTarget t) => t != null && Settings.RightByWeight && !IsSwapSight(t) && PoseStore.Find(t, HandSide.Right, out _) == null;

        /// <summary>The same, for the sight asked for last.</summary>
        private static bool LeftAlone => leftNext && !swapNext;

        private static bool HandsAtHome => phase == Phase.Idle && !SwapAway && waiting.Count == 0 && !RightHandBusy && StanceSupport.Resting;

        /// <summary>Plugin.Update, every frame.</summary>
        private static void TickHeavyGun()
        {
            if (heavyErrors.Off) return;
            try
            {
                bool want = false;
                if ((Settings.HeavyRightHand || Settings.HeavyMountedOnly) && TryGetMainController(out Player p, out Player.FirearmController fc))
                {
                    bool drawn = !ReferenceEquals(fc, weighedGun);
                    if (drawn || Time.time >= weighAgainAt)
                    {
                        weighAgainAt = Time.time + WeighEvery;
                        Weigh(p, fc, drawn);
                    }
                    want = tooHeavy && Settings.HeavyRightHand && !Mounted(p);
                }
                else weighedGun = null;
                if (want == HeavyGun || !HandsAtHome) return;
                HeavyGun = want;
                leftNext = swapNext = false;
                knobScales.Clear(); // a ring's turn belongs to the pose
                if (weighedGun != null) Log($"[heavy gun] the {(want ? "right" : "left")} hand works the sights now{(tooHeavy && !want ? ", the gun is mounted" : "")}");
            }
            catch (Exception error)
            {
                HeavyGun = false;
                heavyErrors.Fault(error);
            }
        }

        private static bool Mounted(Player p) => p.MovementContext != null && p.MovementContext.IsInMountedState;

        /// <summary>Heavy Guns Animation = Mounted Only, and this heavy gun is not mounted: its sights cannot be worked (GateWall, every kind of input).</summary>
        private static bool MountFirst(Player.FirearmController fc)
        {
            return Settings.HeavyMountedOnly && tooHeavy && !heavyErrors.Off && !Settings.Posing && ReferenceEquals(fc, weighedGun) &&
                TryGetMainController(out Player p, out _) && !Mounted(p);
        }

        private static void Weigh(Player p, Player.FirearmController fc, bool drawn)
        {
            weighedGun = fc;
            Weapon gun = fc.Item;
            if (gun == null || gun.WeapClass == "pistol")
            {
                tooHeavy = false;
                return;
            }
            int strength = p.Skills?.Strength != null ? p.Skills.Strength.SummaryLevel : 0;
            bool bullpup = Array.IndexOf(Bullpups, gun.TemplateId.ToString()) >= 0;
            Settings.HeavyLimits(bullpup, out float baseWeight, out float baseErgo, out int mostCells, out float perLevel, out string from);
            float limit = Mathf.Max(baseWeight, Mathf.Min(baseWeight * (1f + perLevel * strength), MostWeight));
            float ergoLimit = Mathf.Max(baseErgo * (1f - perLevel * strength), LeastErgo);
            float weight = gun.TotalWeight, ergo = gun.ErgonomicsTotal;
            int cells = gun.CalculateCellSize().X;
            bool now = weight > limit || cells > mostCells || ergo <= ergoLimit;
            bool same = !drawn && cells == weighedCells && mostCells == weighedCellsLimit && Mathf.Abs(ergo - weighedErgo) < 0.01f && Mathf.Abs(limit - weighedLimit) < 0.001f && Mathf.Abs(ergoLimit - weighedErgoLimit) < 0.01f;
            bool before = tooHeavy;
            tooHeavy = now || (same && tooHeavy);
            weighedCells = cells;
            weighedCellsLimit = mostCells;
            weighedErgo = ergo;
            weighedLimit = limit;
            weighedErgoLimit = ergoLimit;
            if (drawn || tooHeavy != before)
                Log($"[heavy gun] {gun.ShortName.Localized()}: {weight:0.00} kg (at most {limit:0.00}{(bullpup ? ", a bullpup" : "")}), {cells} cells (at most {mostCells}), ergonomics {ergo:0} (more than {ergoLimit:0.0}), Strength {strength} at {perLevel * 100f:0.##} % a level, limits from {from}: {(tooHeavy ? "too heavy for one hand" : "light enough")}");
        }
    }
}
