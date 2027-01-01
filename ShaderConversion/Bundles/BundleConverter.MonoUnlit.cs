using System;
using System.Collections.Generic;
using System.Linq;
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
            private static bool TryLegacyQueue(AssetTypeValueField subshader, out string queue)
            {
                queue = null;
                foreach (var tag in Items(Field(subshader, "m_Tags"), "tags"))
                {
                    var key = Text(tag, "first");
                    if (key.Equals("RenderPipeline", StringComparison.OrdinalIgnoreCase)) return false;
                    if (!key.Equals("Queue", StringComparison.OrdinalIgnoreCase)) continue;
                    if (queue != null) return false;
                    queue = Text(tag, "second");
                }
                return true;
            }

            private bool TryRecordMonoUnlit(long id, AssetTypeValueField shader,
                ShaderSerializationSchema schema, AssetTypeValueField subshader, List<AssetTypeValueField> passes)
            {
                if (passes.Count != 1 || ShaderDependencyRequirements.HasDeclarations(shader) ||
                    ShaderSerializationSchema.NonModifiableTextures(shader).Count != 0 ||
                    !TryLegacyQueue(subshader, out var queue)) return false;
                var pass = passes[0];
                var state = Field(pass, "m_State");
                var blend = Field(state, "rtBlend0");
                float channels = Field(Field(blend, "colMask"), "val").AsFloat;
                if (Number(pass, "m_Type") != 0 || Text(pass, "m_UseName").Length != 0 || Text(pass, "m_TextureName").Length != 0 ||
                    Number(pass, "m_ProgramMask") != 6 || Field(pass, "m_HasInstancingVariant").AsBool ||
                    ShaderSerializationSchema.ProceduralInstancing(pass) || Field(state, "lighting").AsBool ||
                    Items(Field(pass, "progVertex"), "m_SubPrograms").Count != 1 ||
                    Items(Field(pass, "progFragment"), "m_SubPrograms").Count != 1 ||
                    !pass["m_Tags"].IsDummy && Items(Field(pass, "m_Tags"), "tags").Any(IsLightMode) ||
                    Items(Field(state, "m_Tags"), "tags").Any(IsLightMode) ||
                    HasName(Items(pass, "m_NameIndices"), StereoOnly[0])) return false;
                // An untagged mesh pass already draws in URP. Adding a selector to
                // that pass preserves its queue and even property-driven blend state.
                // Generated particle streams still need the original narrower proof.
                bool particles = nativeParticlePasses && string.Equals(queue, "Transparent", StringComparison.OrdinalIgnoreCase) &&
                    Fixed(blend, "colMask", channels) && IsMonoTextureParticlePass(pass, state, channels);
                if (!particles && !repairForwardEyes) return false;
                candidates.Add(id, new Candidate { Shader = shader, Schema = schema, Pass = pass,
                    Route = ForwardRoute.MonoUnlit, MonoParticleCompatible = particles, Unlit = true, RequiresRenderer = true });
                return true;
            }

            internal bool NeedsMonoUnlitOwner(long id) => candidates.TryGetValue(id, out var candidate) &&
                (candidate.PackedMaterialsWithoutMesh != null || candidate.Route is ForwardRoute.MonoUnlit or ForwardRoute.PackedMonoUnlit);

            internal void RecordMonoUnlitOwner(long id, long materialId, AssetClassID type, AssetTypeValueField renderer, string field)
            {
                // A mesh slot already binds native mesh attributes, including Unity's default
                // for an absent COLOR. A particle slot uses the engine-generated attributes.
                var batching = renderer["m_StaticBatchInfo"];
                bool mesh = type == AssetClassID.MeshRenderer && !batching.IsDummy && Number(batching, "subMeshCount") == 0;
                var candidate = candidates[id];
                if (!mesh)
                {
                    if (!candidate.MonoParticleCompatible || type != AssetClassID.ParticleSystemRenderer ||
                        !IsDefaultParticleSlot(renderer, field))
                    {
                        Exclude(id);
                        return;
                    }
                    candidate.MonoParticleOwner = true;
                }
                else candidate.PackedMaterialsWithoutMesh?.Remove(materialId);
                candidate.Renderer = true;
            }

            private static bool IsDefaultParticleSlot(AssetTypeValueField renderer, string field)
            {
                if (renderer["m_RenderMode"].IsDummy || renderer["m_UseCustomVertexStreams"].IsDummy ||
                    renderer["m_Mesh"].IsDummy || renderer["m_Mesh1"].IsDummy ||
                    renderer["m_Mesh2"].IsDummy || renderer["m_Mesh3"].IsDummy) return false;
                var mode = Number(renderer, "m_RenderMode");
                int slots = Items(renderer, "m_Materials").Count;
                var customTrails = renderer["m_UseCustomTrailVertexStreams"];
                return slots is 1 or 2 && mode is BillboardRenderMode or NoParticleBodyRenderMode &&
                    (field == "/m_Materials/Array/0" || field == "/m_Materials/Array/1" && slots == 2) &&
                    !Field(renderer, "m_UseCustomVertexStreams").AsBool && (customTrails.IsDummy || !customTrails.AsBool) &&
                    NullPointer(renderer, "m_Mesh") && NullPointer(renderer, "m_Mesh1") &&
                    NullPointer(renderer, "m_Mesh2") && NullPointer(renderer, "m_Mesh3");
            }

            private bool IsMonoUnlitMaterial(Candidate candidate, AssetTypeValueField material)
            {
                long queue = Number(material, "m_CustomRenderQueue");
                if (queue is < -1 or > 5000 || Items(material, "stringTagMap").Count != 0 ||
                    Items(material, "disabledShaderPasses").Count != 0 || Field(material, "m_EnableInstancingVariants").AsBool) return false;
                if (queue != -1 && queue <= LastOpaqueQueue)
                {
                    if (!repairForwardEyes || candidate.MonoParticleOwner) return false;
                    candidate.MonoParticleCompatible = false;
                }
                if (HasEngineMaterialSelector(material)) return false;
                foreach (var map in Field(material, "m_SavedProperties").Children)
                {
                    if (map.FieldName is not ("m_TexEnvs" or "m_Floats" or "m_Colors" or "m_Ints")) continue;
                    foreach (var pair in Array(map).Children)
                        if (IsMonoUnlitNativeField(Text(pair, "first"))) return false;
                }
                return true;
            }

            private static bool HasEngineMaterialSelector(AssetTypeValueField material)
            {
                if (!material["m_ShaderKeywords"].IsDummy)
                {
                    string keywords = Text(material, "m_ShaderKeywords");
                    if (keywords.Length != 0)
                        foreach (var word in keywords.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
                            if (IsSupportedEngineColorSelector(word)) return true;
                }
                return HasEngineSelector("m_ValidKeywords") || HasEngineSelector("m_InvalidKeywords");

                bool HasEngineSelector(string field)
                {
                    if (material[field].IsDummy) return false;
                    foreach (var keyword in Items(material, field))
                        if (IsSupportedEngineColorSelector(keyword.AsString)) return true;
                    return false;
                }
            }

            private static bool IsMonoUnlitNativeField(string name) => name is "unity_ObjectToWorld" or "unity_MatrixVP" or
                "unity_StereoMatrixVP" or "UnityStereoViewBuffer" or "_Time" or "_SinTime" or "_CosTime";

            private void PrepareMonoUnlit(Candidate candidate, string version)
            {
                var shader = candidate.Shader.Clone();
                var form = Field(shader, "m_ParsedForm");
                var pass = Items(Items(form, "m_SubShaders")[0], "m_Passes")[0];
                var table = ShaderProgramLayout.Read(shader, candidate.Schema.EntrySize, version);
                Require(!table.IsMixed && table.TargetPrograms.Count == 2 && GraphicsStages.Skip(2).All(stage =>
                    ShaderSerializationSchema.IsProgramStageEmpty(pass, stage)), "Native unlit MONO needs exactly one complete D3D11 pair");
                var names = ReadPassNames(pass);
                string Name(long index) => ResolveName(names, index);
                var vs = ReadStage(candidate, table, pass, System.Array.Empty<string>(), Name, "progVertex", 0);
                var ps = ReadStage(candidate, table, pass, System.Array.Empty<string>(), Name, "progFragment", (int)vs.Program.ProgramType + 2);
                Require(Number(vs.Record, "m_BlobIndex") != Number(ps.Record, "m_BlobIndex"), "MONO stages share a compiled slot");
                var fields = UnlitProperties(Items(Field(form, "m_PropInfo"), "m_Props"));
                Require(!fields.Keys.Any(IsMonoUnlitNativeField), "Material declares a native unlit shader input");
                var sourceVertex = OriginalSpiPipelineSourceLayout.Read(vs.Record, Name, 1, false, false, false, vs.Program.Dxbc);
                var sourcePixel = OriginalSpiPipelineSourceLayout.Read(ps.Record, Name, 0, false, false, false, ps.Program.Dxbc);
                var channels = Items(Field(vs.Record, "m_Channels"), "m_Channels");
                Require(channels.Any(c => Number(c, "source") == 0) && channels.All(c => (Number(c, "source"), Number(c, "target")) is
                    (0, 0) or (3, 3) or (4, 5)), "Native unlit MONO needs ordinary position, color and UV0 channels");
                Require(sourceVertex.Textures.Count == 0, "Native unlit MONO vertex does not sample textures");
                // Blend state can match a particle pass on an ordinary mesh. Only
                // an actual particle owner requires the generated-stream layout.
                bool meshOnly = repairForwardEyes && !candidate.MonoParticleOwner;
                int objectMatrixBytes = 0;
                bool viewProjection = false;
                static bool OnlyObjectMatrix(OriginalSpsSourceBuffer buffer) =>
                    buffer.Layout.Members.Count == 1 && buffer.Layout.Members[0].Parameter.Semantic == "unity_ObjectToWorld";
                foreach (var buffer in sourceVertex.Buffers)
                {
                    var members = buffer.Layout.Members;
                    switch (buffer.Layout.SourceBufferName)
                    {
                        case "UnityPerDraw":
                            if (OnlyObjectMatrix(buffer)) objectMatrixBytes = buffer.Layout.ByteSize;
                            break;
                        case "UnityPerFrame":
                            viewProjection = members.Count == 1 && members[0].Parameter.Semantic == "unity_MatrixVP";
                            break;
                        case "$Globals" when meshOnly:
                            foreach (var member in members)
                                RequireUnlitField(candidate, member.Parameter, fields, sourceVertex.Textures);
                            break;
                        default: throw new UnsupportedShaderException("Unexpected native unlit MONO vertex buffer");
                    }
                }
                Require(objectMatrixBytes > 0 && viewProjection, "Native unlit MONO needs object and view-projection matrices");
                // Both stages of a non-instanced mesh can read the same eye-independent transform.
                // The stage validators below check its type, offset and actual DXBC reads.
                Require(sourcePixel.Buffers.All(buffer => buffer.Layout.SourceBufferName == "$Globals" ||
                    meshOnly && buffer.Layout.SourceBufferName == "UnityPerDraw" &&
                        buffer.Layout.ByteSize == objectMatrixBytes && OnlyObjectMatrix(buffer) ||
                    buffer.Layout.SourceBufferName == "UnityPerCamera" && buffer.Layout.Members.All(member =>
                        member.Parameter.Semantic is "_Time" or "_SinTime" or "_CosTime")) && sourcePixel.Textures.All(texture =>
                        texture.UnityDimension == 2 && fields.ContainsKey(texture.BindingName)),
                    "Native unlit MONO fragment requires material inputs, native time or a matching mesh transform");
                ValidateUnlitStage(candidate, ps.Record, ps.Program, sourcePixel, 0, false, Name, fields, false);
                RequireLink(D3D11OriginalSpiPipelineSource.ValidateLink(new[] { vs.Program.Dxbc, ps.Program.Dxbc },
                    new[] { sourceVertex.Plan, sourcePixel.Plan }, out _));

                var prepared = MonoToSpiNativeFieldsRule.PrepareNativeCohort(vs.Record, vs.Program, true, Name, fields);
                var inputs = prepared.Converted.Report.OriginalInputs;
                Require(inputs.Any(input => input.Semantic.Equals("POSITION", StringComparison.OrdinalIgnoreCase) && IsPosition(input.ConsumedMask)) &&
                    inputs.Where(input => input.ConsumedMask != 0).All(input => input.SystemValue == 0 && input.ComponentType == 3 &&
                        input.SemanticIndex == 0 && (input.Semantic.ToUpperInvariant() switch
                        {
                            "POSITION" => IsPosition(input.ConsumedMask),
                            "COLOR" => HasChannel(3),
                            "TEXCOORD" => (input.ConsumedMask & ~3) == 0 && HasChannel(4),
                            _ => false,
                        })), "Compiled unlit vertex inputs differ from the native mesh and particle channels");

                bool IsPosition(int mask) => mask == 7 || mask == 15 && meshOnly;
                bool HasChannel(int source) => channels.Any(channel => Number(channel, "source") == source);
                var programs = new List<byte[]>(table.TargetPrograms);
                AppendMonoPair(pass, names, programs, vs.Record, vs.Program, ps.Record, ps.Program, prepared);
                CommitMonoPrograms(candidate, shader, version, table, programs);
                candidate.RepairedEye = true;
            }
        }
    }
}
