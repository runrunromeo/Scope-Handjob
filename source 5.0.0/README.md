# Scope Handjob: source code for SPT 5.0.0

The source code of the Scope Handjob release DLL (`BepInEx/plugins/ScopeHandjob/ScopeHandjob.dll`), a BepInEx
client plugin, for **SPT 5.0.0**. The SPT 4.1.6 build has its own folder next to this one.

## Build

1. Install the .NET 10 SDK.
2. Run:

   ```powershell
   ./build.ps1
   ```

   The first build downloads the reference packages (BepInEx, the game's and SPT's reference libraries) from the feeds
   in `NuGet.Config`. Your SPT folder is not needed.
3. The result is `bin/Release/ScopeHandjob.dll`.

## What is where

| File | What it does |
|---|---|
| `src/Patches.cs` | The hooks into the game: zoom input, mode key, change-sight key, scope-state snap, hand IK. |
| `src/Arms.cs`, `src/FrameGate.cs` | Where the hand gets its place, once a frame: SPT 5.0 solves arms in one shared step, which it runs again for every bot. |
| `src/HandDriver.cs` | Moves the hand: reach, hold or act, return. Holds zoom and mode changes until the hand is there. |
| `src/HandDriver.Path.cs` | The hand's way between the handguard and the scope: round the gun's side, not through it. |
| `src/HandDriver.Grip.cs` | Holding the zoom ring (whole range in one wrist turn), Hardcore Mode's smarter regrips, when the hand lets go, and reloads / checks / doors waiting for the hand. |
| `src/HandShape.cs` | The fingers on the way: loose off the grip, then slowly into the posed shape, done as the hand arrives. |
| `src/LeftElbow.cs` | The left elbow and shoulder give way so the wrist does not bend too far. |
| `src/ElbowSmoothing.cs` | The elbow never jumps when the arm crosses its bend direction. |
| `src/ThumbLever.cs` | Small levers worked by the thumb alone: notch by notch, then all the way back (Walther MRS, SUSAT). |
| `src/KnobStrokes.cs` | Mouse-wheel strokes and regrips on a zoom knob, and the mode key's quick twist (or turn in strokes). |
| `src/AimedSight.cs` | Which of the gun's sights a mode key press is for: the one aimed through. |
| `src/GameHand.cs` | Reticles hidden behind the hands during the game's own moves too: reloads, magazine checks, bolts, doors. |
| `src/HeavyGun.cs` | Is this gun too heavy for one hand? Then the right hand works its sights. The same limits as Stance Overhaul's tactical sprint. |
| `src/RightArm.cs` | The right shoulder and elbow while the right hand works the sight. |
| `src/RightPath.cs`, `src/RightClear.cs`, `src/RightGun.cs` | The right hand's way from the pistol grip to the sight and back: one round curve, clear of the gun, its attachments and a flip magnifier. |
| `src/RightBehind.cs` | Levers at a sight's lower left, worked by the right hand from behind the sight. |
| `src/RightFlip.cs` | Flip magnifiers worked by the right hand: the housing hides the 1x reticle, not the hand. |
| `src/RightBrace.cs` | Meanwhile the left hand pulls the gun into the shoulder and it stops swaying. |
| `src/RightFire.cs` | A trigger pull with the right hand off the grip waits until it is back. |
| `src/RightAim.cs` | Sights the right hand cannot work while you aim: the gun comes down first, and aiming goes on after it. |
| `src/HandSwap.cs` | Sights worked at the gun's left: the hands change places, the right one holds the handguard meanwhile. |
| `src/StanceLock.cs` | While the gun is held in the shoulder, aiming and stances stay as they are; what you asked for comes right after. |
| `src/StanceSupport.Right.cs` | Stance Overhaul stances the right hand does not work in: idle first, then the stance comes back. |
| `src/WeaponPoints.cs` | Points on a gun's surfaces, to see whether a hand would go through it. |
| `src/RightPatches.cs` | The hooks the right hand needs. |
| `src/HandTurns.cs` | Whose turn the hand is: waits for the game's own hand actions and for other mods, keeps waiting presses. |
| `src/Warmup.cs` | Gets the mod's code ready a little every frame after the game start, so the first press has no hitch. |
| `src/ErrorGate.cs` | Errors that come back every frame: logged a few times, then that part (or the whole mod) switches itself off. |
| `src/HandQueue.cs` | The left-hand queue shared with other mods (first come, first served; same copy in each mod). |
| `src/PressQueue.cs` | Repeated mode-key presses: at most 4 a second, each one done by the hand. |
| `src/ScopeTargets.cs` | Finds the part the hand goes to: knob, lever, flip magnifier, or a button on the body. |
| `src/Canted.cs` | Canted sights, and which sight the mode key is for (also when a clip-on in front is selected, or another mod moves the change). |
| `src/SteadyHand.cs` | The hand that holds the handguard stays still while the game plays its mode switch animation. |
| `src/FlipPace.cs` | One speed to a flip magnifier in line and folded aside: the longer way takes longer. |
| `src/ClipOnFlip.cs` | Clip-ons that flip with the change-sight key (the SkeetIR with Make Magnifier Great Again): the hand swings them like a flip magnifier. |
| `src/FlipSwitch.cs` | Flip magnifiers: the mode and the 1x reticle change at the moment the magnifier's housing crosses your line of sight. |
| `src/ReticleCover.cs` | The hand or the magnifier covers a red dot / holo reticle while it passes in front of it. |
| `src/ReticleDepth.cs` | The aimed red dot's reticle is left out only where the hand is in front of it. |
| `src/Poses.cs`, `src/GripPlan.cs` | The built-in hand poses (`poses.json`) and how a pose is turned into a hand placement. |
| `src/HandRig.cs` | A copy of the hand's bones, used to pose the fingers through the game's own hand poser. |
| `src/Hinge.cs`, `src/MeshReader.cs` | How a lever or magnifier swings, worked out from the scope's meshes. |
| `src/FovSquash.cs` | Lifts the game's FOV squash of the first-person arms while a hand move is measured. |
| `src/LensDarken.cs` | Lever scopes: the picture through the scope goes dark and blurred mid-throw. |
| `src/ScopeScreens.cs` | Thermal / night vision screens keep their picture when you are not aiming. |
| `src/GunShake.cs` | The small gun jolts. |
| `src/StanceSupport.cs` | Optional Stance Overhaul (Realism) support, by reflection: Short Stock lowering, and Patrol stance when an obstacle pushes the gun back. |
| `src/WallGuard.cs` | When an obstacle pushes the gun back: still able to aim, too close to aim, or against the body (the game's own measure). |
| `src/Notices.cs` | The short on-screen notice, in the game's language. |
| `src/Settings.cs` | The F12 settings. |
| `src/Plugin.cs` | The plugin itself: start-up and the per-frame calls. |
| `src/FastMath.cs` | Vectors, rotations and matrices worked out here, because in SPT 5.0 every sum of the engine's own is a slow call. |
| `src/GameObj.cs`, `src/Json.cs` | Comparing and copying game objects in SPT 5.0, and reading `poses.json`. |
| `poses.json` | The hand poses, one per scope part. They were made by hand in game with a separate posing build of the mod. |
