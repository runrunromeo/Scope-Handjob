using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using EFT;
using EFT.Visual;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace ScopeHandjob
{
    /// <summary>
    /// The hand covers a red dot's reticle point by point, as in the real world (user 2026-12-27: "如果只遮一部份就只畫一部份").
    /// SPT 4.1.6: the game's last image pass (SSAAPropagator.FillCommandBuffer) empties a distance picture and draws the aimed
    /// reticle into it with the sight's own shader (CW FX/Collimator, which leaves out what is behind something). Nothing else is
    /// in that picture, so nothing covers the reticle. While our hand moves, the arms' distances go into it just before the
    /// reticle is drawn (distances only, no colour). The gun's own parts are not in it: nothing else about the reticle changes.
    /// The extra step sits before the loads of that draw, where the other mods that look for it (Glassplay) do not stumble.
    /// </summary>
    internal static class ReticleDepth
    {
        private static readonly EBodyModelPart[] ArmParts = { EBodyModelPart.Hands, EBodyModelPart.Body }; // gloves / skin, sleeves

        private struct Piece
        {
            internal Renderer Renderer;
            internal int Parts;
        }

        private static readonly List<Piece> arms = new List<Piece>();
        private static readonly ErrorGate errors = new ErrorGate("the hand covering part of a red dot");
        private static FieldInfo reticle, reticleMaterial;
        private static Material distanceOnly;
        private static bool ready, inPlace;

        // ---- the extra step in the game's pass

        internal static void Install(Harmony harmony, MethodInfo fill, FieldInfo collimator)
        {
            try
            {
                reticle = collimator;
                reticleMaterial = AccessTools.Field(fill.DeclaringType, "_collimatorMaterial");
                harmony.Patch(fill, transpiler: new HarmonyMethod(typeof(ReticleDepth), nameof(AddArms)));
            }
            catch (Exception error)
            {
                inPlace = false;
                Plugin.Log.LogWarning(Plugin.LogTag + " the hand hides an aimed red dot all at once, not point by point: " + error.Message);
                return;
            }
            if (!inPlace) Plugin.Log.LogWarning(Plugin.LogTag + " the game's red dot draw was not found: the hand hides an aimed red dot all at once, not point by point");
        }

        /// <summary>buffer.DrawRenderer(_collimatorRenderer, _collimatorMaterial): "DrawArms(buffer)" goes in front of it.</summary>
        private static IEnumerable<CodeInstruction> AddArms(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            int at = -1, found = 0;
            for (int i = 5; i < code.Count; i++)
            {
                if (!(code[i].operand is MethodInfo m) || m.Name != "DrawRenderer" || m.DeclaringType != typeof(CommandBuffer)) continue;
                if (!code[i - 1].LoadsField(reticleMaterial) || !code[i - 3].LoadsField(reticle) || !code[i - 5].IsLdloc()) continue;
                at = i - 5;
                found++;
            }
            inPlace = found == 1;
            if (!inPlace) return code;
            var first = new CodeInstruction(code[at].opcode, code[at].operand);
            first.labels.AddRange(code[at].labels);
            code[at].labels.Clear();
            code.InsertRange(at, new[] { first, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ReticleDepth), nameof(DrawArms))) });
            return code;
        }

        /// <summary>The arms can be put in front of the reticle now (else the caller hides it as a whole).</summary>
        internal static bool Ready(Player p)
        {
            if (!inPlace || errors.Off) return false;
            try
            {
                if (!ready)
                {
                    if (p == null) return false;
                    FindArms(p);
                }
                return arms.Count > 0 && Prepare();
            }
            catch (Exception error)
            {
                errors.Fault(error);
                return false;
            }
        }

        /// <summary>In the game's pass, right before the aimed red dot is drawn.</summary>
        public static void DrawArms(CommandBuffer buffer)
        {
            if (buffer == null || errors.Off) return;
            try
            {
                bool ours = HandDriver.HandOut;
                Player p = ours ? HandDriver.Owner : HandDriver.GameHandOut(); // our hand's move, or a reload and the like (src/GameHand.cs)
                if (!ours && p == null || !Ready(p)) return;
                Camera cam = Camera.main;
                if (cam == null) return;
                Matrix4x4 view = cam.worldToCameraMatrix;
                buffer.SetViewProjectionMatrices(view, cam.nonJitteredProjectionMatrix); // as the reticle itself is drawn
                try
                {
                    foreach (Piece arm in arms)
                    {
                        if (arm.Renderer == null || !arm.Renderer.enabled) continue;
                        for (int i = 0; i < arm.Parts; i++) buffer.DrawRenderer(arm.Renderer, distanceOnly, i, 0);
                    }
                }
                finally
                {
                    buffer.SetViewProjectionMatrices(view, cam.projectionMatrix);
                }
                if (ours) HandDriver.NotePartialReticle();
            }
            catch (Exception error)
            {
                errors.Fault(error);
            }
        }

        /// <summary>The hand is home: nothing kept.</summary>
        internal static void Rest()
        {
            if (!ready) return;
            ready = false;
            arms.Clear();
        }

        private static void FindArms(Player p)
        {
            ready = true;
            arms.Clear();
            var skins = p.PlayerBody != null ? p.PlayerBody.BodySkins : null;
            if (skins == null) return;
            foreach (EBodyModelPart part in ArmParts)
            {
                SkinnedMeshRenderer r = null;
                if (skins.TryGetValue(part, out LoddedSkin skin) && skin != null)
                    foreach (Renderer one in skin.GetRenderers())
                        if (one is SkinnedMeshRenderer nearest) { r = nearest; break; } // the most detailed one comes first
                bool seen = r != null && r.sharedMesh != null && r.enabled && r.gameObject.activeInHierarchy && r.shadowCastingMode != ShadowCastingMode.ShadowsOnly;
                if (seen) arms.Add(new Piece { Renderer = r, Parts = r.sharedMesh.subMeshCount });
            }
        }

        private static bool Prepare()
        {
            if (distanceOnly != null) return true;
            Shader plain = Shader.Find("Hidden/Internal-Colored"); // part of every Unity game
            if (plain == null) return false;
            distanceOnly = new Material(plain) { hideFlags = HideFlags.HideAndDontSave };
            distanceOnly.SetInt("_SrcBlend", (int)BlendMode.Zero); // the picture itself stays as it is
            distanceOnly.SetInt("_DstBlend", (int)BlendMode.One);
            distanceOnly.SetInt("_ZWrite", 1);
            distanceOnly.SetInt("_ZTest", (int)CompareFunction.LessEqual);
            distanceOnly.SetInt("_Cull", (int)CullMode.Back);
            return true;
        }
    }
}
