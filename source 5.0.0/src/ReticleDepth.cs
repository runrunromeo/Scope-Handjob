using System.Collections.Generic;
using EFT;
using EFT.Visual;
using RenderStackStructure.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace ScopeHandjob
{
    /// <summary>
    /// The hand covers a red dot's reticle point by point, as in the real world (user 2026-12-27: "如果只遮一部份就只畫一部份").
    /// SPT 5.0: the game's reticle shader (Hidden/CrosshairEffect, pass 2) already leaves out every point where the scene is
    /// nearer than the glass, but only by more than the sight's DepthBias, which is more than a hand is. While our hand moves,
    /// the shader is given another distance picture for that one draw: only the arms, drawn here, and no tolerance. The gun's
    /// own parts are not in it, so nothing else about the reticle changes; the shader, its colours and brightness are the game's.
    /// The picture is as large as the screen and only there while the hand moves.
    /// </summary>
    internal static class ReticleDepth
    {
        private static readonly int DistanceId = Shader.PropertyToID("_CameraDepthTexture"), ToleranceId = Shader.PropertyToID("_CrosshairDepthBias");
        private static readonly EBodyModelPart[] ArmParts = { EBodyModelPart.Hands, EBodyModelPart.Body }; // gloves / skin, sleeves

        private struct Piece
        {
            internal Renderer Renderer;
            internal int Parts;
        }

        private static readonly List<Piece> arms = new List<Piece>();
        private static Material distanceOnly;
        private static RenderTexture picture;
        private static bool ready;

        /// <summary>
        /// Just before the game draws the reticle: the arms' distances into our picture, and that draw uses it. False: nothing
        /// changed, the caller decides whether the reticle is drawn.
        /// </summary>
        internal static bool Record(ImageEffectContext context, MaterialPropertyBlock block, Player p)
        {
            CommandBuffer buffer = context.CommandBuffer;
            RenderTexture screen = context.Destination;
            if (buffer == null || screen == null || block == null || p == null) return false;
            if (!ready) FindArms(p);
            if (arms.Count == 0 || !Prepare(screen)) return false;
            var back = new RenderTargetIdentifier(screen);
            try
            {
                buffer.SetRenderTarget(new RenderTargetIdentifier(picture));
                buffer.ClearRenderTarget(true, false, Color.clear);
                foreach (Piece arm in arms)
                {
                    if (arm.Renderer == null || !arm.Renderer.enabled) continue;
                    for (int i = 0; i < arm.Parts; i++) buffer.DrawRenderer(arm.Renderer, distanceOnly, i, 0);
                }
            }
            finally
            {
                buffer.SetRenderTarget(back); // whatever happened: the game goes on drawing on the screen
            }
            block.SetTexture(DistanceId, picture); // for this draw only: the effect empties its values before every draw
            block.SetFloat(ToleranceId, 0f);
            return true;
        }

        /// <summary>The hand is home: nothing kept.</summary>
        internal static void Rest()
        {
            if (!ready) return;
            ready = false;
            arms.Clear();
            if (picture != null) picture.Release();
        }

        private static void FindArms(Player p)
        {
            ready = true;
            arms.Clear();
            var skins = p.PlayerBody != null ? p.PlayerBody.BodySkins : null;
            if (skins == null) return;
            foreach (EBodyModelPart part in ArmParts)
            {
                LoddedSkin skin = skins.ContainsKey(part) ? skins[part] : null;
                var lods = skin != null ? skin._lods : null;
                SkinnedMeshRenderer r = lods != null && lods.Length > 0 && lods[0] != null ? lods[0].SkinnedMeshRenderer : null;
                bool seen = r != null && r.sharedMesh != null && r.enabled && r.gameObject.activeInHierarchy && r.shadowCastingMode != ShadowCastingMode.ShadowsOnly;
                if (seen) arms.Add(new Piece { Renderer = r, Parts = r.sharedMesh.subMeshCount });
            }
        }

        private static bool Prepare(RenderTexture screen)
        {
            if (distanceOnly == null)
            {
                Shader plain = Shader.Find("Hidden/Internal-Colored"); // part of every Unity game
                if (plain == null) return false;
                distanceOnly = new Material(plain) { hideFlags = HideFlags.HideAndDontSave };
                distanceOnly.SetInt("_ZWrite", 1);
                distanceOnly.SetInt("_ZTest", (int)CompareFunction.LessEqual);
                distanceOnly.SetInt("_Cull", (int)CullMode.Back);
            }
            if (picture != null && (picture.width != screen.width || picture.height != screen.height))
            {
                picture.Release();
                Object.Destroy(picture);
                picture = null;
            }
            if (picture == null)
                picture = new RenderTexture(screen.width, screen.height, 32, RenderTextureFormat.Depth) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point };
            return picture.IsCreated() || picture.Create();
        }
    }
}
