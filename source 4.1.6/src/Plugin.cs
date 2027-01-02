using System;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace ScopeHandjob
{
    [BepInPlugin(Guid, Name, Version)]
    public sealed class Plugin : BaseUnityPlugin
    {
        // Public release "Scope Handjob": no pose editor / tuning tools, the poses built in.
        public const string Guid = "scopehandjob.spt416";
        public const string Name = "Scope Handjob";
        public const string Version = "1.5.0";
        internal const string LogTag = "[ScopeHandjob]";

        internal static ManualLogSource Log;

        private void Awake()
        {
            Log = Logger;
            Settings.Bind(Config);
            Settings.HardcoreMode.SettingChanged += (_, __) => HandDriver.OnZoomKeyStrokesChanged(); // ring scale on / off
            try
            {
                Harmony harmony = new Harmony(Guid);
                Patches.Install(harmony);
                Log.LogInfo(LogTag + " " + Version + " ready, " + PoseStore.Count + " scope poses");
            }
            catch (Exception error)
            {
                Log.LogError(LogTag + " not active, a game method could not be hooked: " + error.Message);
            }
        }

        private void Start() // every plugin has loaded by now
        {
            Patches.InstallOverrides(); // e.g. Fika's SetScopeMode override, which sends the change to the other players
            Patches.InstallInteractionHolds(); // doors / switches / loot wait for the hand (EFT.Player and e.g. Fika's FikaPlayer)
            HandDriver.InstallSkeetBehind(new Harmony(Guid)); // a 1x sight in the slot of MMGA's SkeetIR may switch
            Settings.FindPipDisabler();
            Settings.FindStanceOverhaul(); // its limits for a heavy gun
            Patches.InstallStanceLock(); // Stance Overhaul's stances wait while the gun is held in the shoulder
            Settings.FindDevBuild();
        }

        private void Update()
        {
            StanceSupport.Tick();
            ScopeScreens.Tick();
            HandDriver.Tick(); // held commands, the hand queue, the release key
            Warmup.Tick(); // the first press after a game start without a hitch
        }
    }
}
