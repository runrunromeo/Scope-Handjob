using System;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using UnityEngine;

namespace ScopeHandjob
{
    [BepInPlugin(Guid, Name, Version)]
    [BepInDependency("com.sptushonka.core")]
    public sealed class Plugin : BasePlugin
    {
        // Public release "Scope Handjob": no pose editor / tuning tools, the poses built in.
        // The same GUID as the SPT 4.1.6 build on purpose: a mod has one GUID on the Forge, whatever SPT version a download is for.
        public const string Guid = "scopehandjob.spt416";
        public const string Name = "Scope Handjob";
        public const string Version = "1.5.0";
        internal const string LogTag = "[ScopeHandjob]";

        internal static new ManualLogSource Log;

        public override void Load()
        {
            Log = base.Log;
            Settings.Bind(Config);
            Settings.HardcoreMode.SettingChanged += (_, __) => HandDriver.OnZoomKeyStrokesChanged(); // ring scale on / off
            try
            {
                Patches.Install();
                ScopeScreens.WatchSettings();
                AddComponent<ScopeHandjobLoop>();
                Log.LogInfo(LogTag + " " + Version + " ready, " + PoseStore.Count + " scope poses");
            }
            catch (Exception error)
            {
                Log.LogError(LogTag + " not active, a game method could not be hooked: " + error);
            }
        }
    }

    /// <summary>The plugin's own Unity object: SPT 5.0's plugin class gets no Start / Update / OnGUI itself.</summary>
    public sealed class ScopeHandjobLoop : MonoBehaviour
    {
        public ScopeHandjobLoop(IntPtr pointer) : base(pointer)
        {
        }

        private void Start() // every plugin has loaded by now
        {
            Patches.InstallOverrides(); // e.g. Fika's SetScopeMode override, which sends the change to the other players
            Patches.InstallInteractionHolds(); // doors / switches / loot wait for the hand (EFT.Player and its subclasses)
            Settings.FindPipDisabler();
            Settings.FindStanceOverhaul(); // its limits for a heavy gun
            RightPatches.InstallStanceLock(); // a stance mod's stances wait while the gun is held in the shoulder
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
