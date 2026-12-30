using System;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using System.Collections.Generic;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class SceneColorPlan
        {
            internal bool LateParticles;
            private HashSet<long> afterParticles;

            // The host can approximate the intra-queue distance tie, never a known
            // later slot. Screen effects without a renderer are outside this order.
            internal void CheckParticleOrder(AssetsFile file)
            {
                if (!LateParticles) return;
                LateParticles = false;
                if (file.GetAssetsOfType(AssetClassID.SortingGroup).Count != 0 ||
                    file.GetAssetsOfType(AssetClassID.Camera).Count != 0) return;
                foreach (var c in records.Values)
                    if (c.Reader && !c.Unnamed && c.Index == 0 && c.Passes.Children.Count == 2 && !c.Schema.IsPlayer)
                    {
                        LateParticles = true;
                        return;
                    }
            }

            internal void ObserveParticleOrder(long shader, long id, AssetTypeValueField material)
            {
                long custom = Number(material, "m_CustomRenderQueue");
                if (layers == null || !layers.TryGetValue(shader, out var layer) ||
                    (ulong)(custom == -1 ? layer.Queue : custom) > 3000)
                    (afterParticles ??= new HashSet<long>()).Add(id);
            }

            internal void CheckParticleSlot(long material, AssetTypeValueField renderer)
            {
                if (afterParticles?.Contains(material) == true || renderer == null ||
                    renderer["m_SortingLayerID"].IsDummy || renderer["m_SortingOrder"].IsDummy ||
                    Number(renderer, "m_SortingLayerID") != 0 || Number(renderer, "m_SortingOrder") > 0)
                    LateParticles = false;
            }


            internal bool TracksParticleColor(long id) =>
                LateParticles && records.TryGetValue(id, out var c) && c.Reader && !c.OtherOwner &&
                !c.Unnamed && c.Index == 0 && c.Passes.Children.Count == 2 && !c.Schema.IsPlayer;

            internal void ExcludeParticleColor(long id) => records[id].OtherOwner = true;

            internal void ObserveParticleColor(long id, long material, AssetTypeValueField owner)
            {
                var capture = records[id];
                if (owner == null || owner["m_RenderingLayerMask"].IsDummy || owner["m_MaskInteraction"].IsDummy ||
                    owner["m_SortMode"].IsDummy || owner["m_RenderMode"].IsDummy || !OrdinaryMesh(owner) || Number(owner, "m_RenderMode") != 0 ||
                    Number(owner, "m_SortMode") != 0 || Number(owner, "m_RenderingLayerMask") != 1 ||
                    Number(owner, "m_MaskInteraction") != 0 || !FixedZeroFudge(owner))
                    capture.OtherOwner = true;
                else (capture.ParticleMaterials ??= new HashSet<long>()).Add(material);
            }

            private static bool FixedZeroFudge(AssetTypeValueField renderer) =>
                renderer["m_SortingFudge"].IsDummy || Field(renderer, "m_SortingFudge").AsFloat == 0;

            // The first reader owns a named snapshot for the frame. A separate mesh
            // consumer or any other producer for this name makes that cut ambiguous.
            private Capture ParticleCapture()
            {
                Capture selected = null;
                foreach (var capture in records.Values)
                {
                    if (!TracksParticleColor(capture.Id) || capture.Instanced || capture.TexelSize ||
                        capture.ParticleMaterials?.Count != capture.Owners || capture.RepairedEyes ||
                        capture.ProjectedPrograms != null || !CanUseTransparentColor(capture.Passes.Children[1])) continue;
                    if (selected != null) return null;
                    selected = capture;
                }
                if (selected != null)
                    foreach (var other in records.Values)
                        if (other != selected && other.Binding == selected.Binding) return null;
                return selected;
            }

            private static bool CanUseTransparentColor(AssetTypeValueField pass)
            {
                var state = Field(pass, "m_State");
                return Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 &&
                    Tag(state, "LightMode") == null && (pass["m_Tags"].IsDummy || Tag(pass, "LightMode") == null) &&
                    !ShaderSerializationSchema.ProceduralInstancing(pass) && !Field(state, "lighting").AsBool &&
                    Fixed(state, "zClip", 1) &&
                    DirectionalLightingPlan.HasFixedMeshState(state, 2, readOnlyDepth: true);
            }
        }
    }
}
