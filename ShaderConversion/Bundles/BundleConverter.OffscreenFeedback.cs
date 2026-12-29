using System;
using System.Collections.Generic;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class DirectionalLightingPlan
        {
            // BiRP binds a full-clear camera's target directly. A D3D11 draw cannot
            // sample that attachment at the same time. URP can instead render into an
            // intermediate and accidentally feed the previous frame back into the draw.
            private sealed class FeedbackTarget
            {
                internal string Name;
                internal uint Layers;
            }

            private sealed class FeedbackReader
            {
                internal FeedbackTarget Target;
                internal string Property;
                internal long Material;
                internal bool Visible, Sampled;
            }

            private Dictionary<long, FeedbackTarget> feedbackTargets;
            private SortedSet<string> confirmedFeedback;

            internal void FindFeedbackTargets(AssetsManager manager, AssetsFileInstance assets,
                Dictionary<string, long> addresses, Predicate<string> writer, CancellationToken token)
            {
                var file = assets.file;
                if (!nativeVariants || file.GetAssetsOfType(AssetClassID.Camera).Count == 0) return;
                var textures = file.GetAssetsOfType(AssetClassID.RenderTexture);
                if (textures.Count == 0) return;
                static bool IsLocalComponent(AssetTypeValueField pair, long id)
                {
                    var component = Field(pair, "component");
                    return Number(component, "m_FileID") == 0 && Number(component, "m_PathID") == id;
                }
                var writers = new HashSet<long>();
                var names = new HashSet<string>(StringComparer.Ordinal);
                var duplicates = new HashSet<string>(StringComparer.Ordinal);
                // The host resolves each distinct name to its actual texture at prefab load.
                foreach (var texture in textures)
                {
                    token.ThrowIfCancellationRequested();
                    string name = Text(manager.GetBaseField(assets, texture), "m_Name");
                    if (!names.Add(name)) duplicates.Add(name);
                }
                foreach (var item in file.GetAssetsOfType(AssetClassID.Camera))
                {
                    token.ThrowIfCancellationRequested();
                    var camera = manager.GetBaseField(assets, item);
                    var target = camera["m_TargetTexture"];
                    if (target.IsDummy || Number(target, "m_FileID") != 0) continue;
                    long id = Number(target, "m_PathID");
                    if (id == 0) continue;
                    if (!writers.Add(id))
                    {
                        feedbackTargets?.Remove(id);
                        continue;
                    }
                    var info = file.GetAssetInfo(id);
                    if (info == null || info.GetTypeId(file) != (int)AssetClassID.RenderTexture) continue;
                    var rt = manager.GetBaseField(assets, info);
                    string name = Text(rt, "m_Name");
                    if (name.Length == 0 || duplicates.Contains(name) || !EligibleTarget(rt, camera)) continue;
                    var parent = Field(camera, "m_GameObject");
                    if (Number(parent, "m_FileID") != 0) continue;
                    var owner = file.GetAssetInfo(Number(parent, "m_PathID"));
                    if (owner == null || owner.GetTypeId(file) != (int)AssetClassID.GameObject) continue;
                    var components = Items(manager.GetBaseField(assets, owner), "m_Component");
                    if (components.Count != 2 || !IsLocalComponent(components[1], item.PathId)) continue;
                    var transform = Field(components[0], "component");
                    if (Number(transform, "m_FileID") != 0 ||
                        file.GetAssetInfo(Number(transform, "m_PathID"))?.GetTypeId(file) != (int)AssetClassID.Transform) continue;
                    if (writer != null && !OwnsFeedbackCamera(manager, assets, Number(transform, "m_PathID"),
                        owner.PathId, addresses, writer, token)) continue;
                    uint mask = Field(Field(camera, "m_CullingMask"), "m_Bits").AsUInt;
                    if (mask != 0) (feedbackTargets ??= new Dictionary<long, FeedbackTarget>()).Add(id,
                        new FeedbackTarget { Name = name, Layers = mask });
                }
            }

            // A single serialized camera can have several live instances sharing one texture.
            // Walk the actual transform ancestry. A second address anywhere along this path
            // would allow the host to instantiate the same camera through another prefab.
            private static bool OwnsFeedbackCamera(AssetsManager manager, AssetsFileInstance assets, long transform,
                long owner, Dictionary<string, long> addresses, Predicate<string> writer, CancellationToken token)
            {
                var ancestors = new HashSet<long>();
                long root;
                do
                {
                    token.ThrowIfCancellationRequested();
                    var info = assets.file.GetAssetInfo(transform);
                    if (info == null || info.GetTypeId(assets.file) != (int)AssetClassID.Transform) return false;
                    var node = manager.GetBaseField(assets, info);
                    var game = Field(node, "m_GameObject");
                    root = Number(game, "m_PathID");
                    if (Number(game, "m_FileID") != 0 || root == 0 || ancestors.Count == 0 && root != owner ||
                        !ancestors.Add(root)) return false;
                    var parent = Field(node, "m_Father");
                    if (Number(parent, "m_FileID") != 0) return false;
                    transform = Number(parent, "m_PathID");
                } while (transform != 0);

                string address = null;
                foreach (var pair in addresses)
                {
                    if (!ancestors.Contains(pair.Value)) continue;
                    if (pair.Value != root || address != null) return false;
                    address = pair.Key;
                }
                return !string.IsNullOrEmpty(address) && writer(address);
            }

            private static bool EligibleTarget(AssetTypeValueField rt, AssetTypeValueField camera)
            {
                // This is optional. Older type trees without explicit camera or target
                // options cannot establish a direct full-surface render.
                static bool Off(AssetTypeValueField obj, string name)
                {
                    var value = obj[name];
                    return !value.IsDummy && !value.AsBool;
                }
                if (rt["m_Dimension"].IsDummy || rt["m_VolumeDepth"].IsDummy || rt["m_AntiAliasing"].IsDummy ||
                    camera["m_NormalizedViewPortRect"].IsDummy || camera["m_RenderingPath"].IsDummy) return false;
                return Number(rt, "m_Dimension") == 2 && Number(rt, "m_VolumeDepth") == 1 && Number(rt, "m_AntiAliasing") == 1 &&
                    Off(rt, "m_BindMS") && Off(rt, "m_UseDynamicScale") &&
                    (Off(rt, "m_MipMap") || !rt["m_GenerateMips"].IsDummy && rt["m_GenerateMips"].AsBool) &&
                    Number(camera, "m_ClearFlags") == 2 && Field(camera, "m_Enabled").AsBool &&
                    Number(camera, "m_RenderingPath") is -1 or 1 && Off(camera, "orthographic") && Off(camera, "m_HDR") &&
                    Off(camera, "m_AllowMSAA") && Off(camera, "m_AllowDynamicResolution") &&
                    Off(camera, "m_ForceIntoRT") && OrderedLightRecords.FullViewport(camera);
            }

            private void RecordFeedbackMaterial(Candidate candidate, long materialId, AssetTypeValueField material)
            {
                if (feedbackTargets == null || candidate.Route != ForwardRoute.Standard || candidate.Schema.IsPlayer ||
                    candidate.Pass == null || candidate.CaptureBinding != null) return;
                foreach (var property in Items(Field(material, "m_SavedProperties"), "m_TexEnvs"))
                {
                    var texture = Field(Field(property, "second"), "m_Texture");
                    if (Number(texture, "m_FileID") != 0 || !feedbackTargets.TryGetValue(Number(texture, "m_PathID"), out var target)) continue;
                    (candidate.Feedback ??= new List<FeedbackReader>()).Add(new FeedbackReader
                    {
                        Material = materialId, Target = target, Property = Text(property, "first")
                    });
                }
            }

            // A saved texture does not establish a feedback path. Verify the actual
            // resource/sampler pair in the mono fragment family before changing input.
            private static bool SamplesInMono(Candidate candidate, ShaderProgramLayout layout, Func<long, string> name, string property)
            {
                try
                {
                    bool found = false;
                    foreach (var row in Items(Field(candidate.Pass, "progFragment"), "m_SubPrograms"))
                    {
                        bool stereo = false;
                        foreach (var word in Items(row, "m_GlobalKeywordIndices"))
                            if (name(Number(word)) == StereoOnly[0]) stereo = true;
                        if (stereo) continue;
                        int slot = -1, sampler = -1;
                        foreach (var binding in Items(row, "m_TextureParams"))
                        {
                            if (name(Number(binding, "m_NameIndex")) != property) continue;
                            if (slot >= 0 || Number(binding, "m_Dim") != 2 || ShaderSerializationSchema.MultisampledTexture(binding)) return false;
                            slot = checked((int)Number(binding, "m_Index"));
                            sampler = checked((int)Number(binding, "m_SamplerIndex"));
                        }
                        if (sampler < 0 || slot < 0) return false;
                        var pixel = StereoBlitRule.ReadSelector(row, false, layout.TargetPrograms, name);
                        var ps = OriginalSpiPipelineSourceLayout.Read(row, name, 0, false, false, false, pixel.Dxbc);
                        var samplers = D3D11TextureSamplerBindings.ReadPixelTextureSamplers(pixel.Dxbc,
                            ps.Plan.Textures, ps.Plan.Samplers, slot);
                        bool sampled = false;
                        foreach (int s in samplers) if (s == sampler) sampled = true;
                        if (!sampled) return false;
                        found = true;
                    }
                    return found;
                }
                catch (Exception error) when (error is UnsupportedShaderException or UnsupportedProgramException or ShaderValidationException)
                {
                    return false;
                }
            }

            internal bool HasFeedback(long shader) =>
                feedbackTargets != null && candidates.TryGetValue(shader, out var candidate) && candidate.Feedback != null;

            private static void RecordFeedbackOwner(Candidate candidate, long materialId, uint layer)
            {
                foreach (var reader in candidate.Feedback)
                    if (reader.Material == materialId && (reader.Target.Layers & layer) != 0)
                        reader.Visible = true;
            }

            private void ConfirmFeedback(Candidate candidate)
            {
                if (candidate.Feedback == null) return;
                foreach (var reader in candidate.Feedback)
                    if (reader.Sampled)
                        (confirmedFeedback ??= new SortedSet<string>(StringComparer.Ordinal)).Add(reader.Target.Name);
            }

            internal void PublishFeedbackTargets(StereoBlitResult result)
            {
                if (confirmedFeedback == null) return;
                result.SelfSampledColorTargets = new string[confirmedFeedback.Count];
                confirmedFeedback.CopyTo(result.SelfSampledColorTargets);
                result.RequiredInputs |= StereoRenderingInputs.OffscreenSelfSampling;
            }
        }
    }
}
