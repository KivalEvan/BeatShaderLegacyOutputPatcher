using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class DirectionalLightingPlan
        {
            private static bool MeshColorQueue(AssetTypeValueField material)
                => Number(material, "m_CustomRenderQueue") is -1 or >= GeometryQueue and <= 5000;

            // Both passes belong to the same native mesh list. Retain their order and
            // state, including depth, stencil and alpha effects of the first draw.
            private bool TryRecordMeshColorPair(long id, AssetTypeValueField shader, ShaderSerializationSchema schema,
                AssetTypeValueField sub, List<AssetTypeValueField> passes, AssetTypeValueField capture, string binding)
            {
                int first = capture == null ? 0 : 1;
                if (passes.Count != first + 2 || capture != null && passes[0] != capture ||
                    !TryLegacyQueue(sub, out var queue) || SceneColorPlan.RenderQueue(-1, queue) is < GeometryQueue or > 5000)
                    return false;

                var form = Field(shader, "m_ParsedForm");
                if (Items(form, "m_Dependencies").Count != 0 ||
                    !SupportsPass(passes[first], out var firstMode, out int firstMask) ||
                    !SupportsPass(passes[first + 1], out var secondMode, out int secondMask) ||
                    ((firstMask | secondMask) & 14) == 0)
                    return false;

                // Keep the existing particle path for any family with a particle owner.
                if (candidates.TryGetValue(id, out var particle))
                    particle.OrderedColorMesh = true;
                else
                    candidates.Add(id, new Candidate
                    {
                        Shader = shader, Schema = schema, Pass = passes[first], Mode = firstMode,
                        Route = ForwardRoute.OrderedColorMesh, TargetMode = ForwardModes[0], Unlit = true,
                        OrderedColorMesh = true, CaptureBinding = binding, RequiresRenderer = true,
                        Next = new Candidate
                        {
                            Shader = shader, Schema = schema, Pass = passes[first + 1], Mode = secondMode,
                            Route = ForwardRoute.OrderedColorMesh, TargetMode = ForwardModes[1], Unlit = true,
                            CaptureBinding = binding
                        }
                    });
                return true;

                static bool SupportsPass(AssetTypeValueField pass, out AssetTypeValueField mode, out int mask)
                {
                    mode = null;
                    mask = 0;
                    if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6 ||
                        Text(pass, "m_UseName").Length != 0 || Text(pass, "m_TextureName").Length != 0 ||
                        ShaderSerializationSchema.ProceduralInstancing(pass) ||
                        !pass["m_Tags"].IsDummy && Items(Field(pass, "m_Tags"), "tags").Any(IsLightMode) ||
                        GraphicsStages.Skip(2).Any(stage => !ShaderSerializationSchema.IsProgramStageEmpty(pass, stage)))
                        return false;
                    var state = Field(pass, "m_State");
                    var blend = Field(state, "rtBlend0");
                    var color = Field(blend, "colMask");
                    float channels = Field(color, "val").AsFloat;
                    if (Field(state, "lighting").AsBool || Field(state, "rtSeparateBlend").AsBool ||
                        Text(color, "name") is not ("" or "<noninit>") || channels is not (0 or 1 or 14 or 15))
                        return false;
                    foreach (var tag in Items(Field(state, "m_Tags"), "tags"))
                    {
                        if (!IsLightMode(tag)) continue;
                        if (mode != null || !Text(tag, "second").Equals("Always", StringComparison.OrdinalIgnoreCase))
                            return false;
                        mode = Field(tag, "second");
                    }
                    mask = (int)channels;
                    return true;
                }
            }

            private void PrepareMeshColorPair(Candidate first, string version, List<byte[]> pending)
            {
                var form = Field(first.Shader, "m_ParsedForm");
                var properties = Items(Field(form, "m_PropInfo"), "m_Props");
                var fields = UnlitProperties(properties);
                Dictionary<string, AssetTypeValueField> instanceProperties = null;
                var table = ShaderProgramLayout.Read(first.Shader, first.Schema.EntrySize, version, true);
                Require(!table.IsMixed, "Ordered mesh draws need one D3D11 program layout");
                if (pending != null)
                {
                    RequirePreserved(pending.Count > table.TargetPrograms.Count, "Stereo repair did not append any programs");
                    for (int i = table.TargetPrograms.Count; i < pending.Count; ++i)
                        table.TargetPrograms.Add(pending[i]);
                }

                for (var draw = first; draw != null; draw = draw.Next)
                {
                    var pass = draw.Pass;
                    var names = ReadPassNames(pass);
                    string Name(long n) => ResolveName(names, n);
                    var vs = IndexAuthoredStages(table, pass, "progVertex", Name, null, requireStereoCoverage: true, proveTiers: true);
                    var ps = IndexAuthoredStages(table, pass, "progFragment", Name, null, requireStereoCoverage: true, proveTiers: true);
                    Require(vs.Count > 0 && vs.Count == ps.Count, "Ordered mesh draws need matched SPI selectors");
                    // Each entry is either untiered or the representative of three
                    // byte-equivalent tiers. Every serialized selector remains in place.
                    draw.EquivalentTiers = true;
                    int instanceCount = 0;
                    foreach (var pair in vs)
                    {
                        var v = pair.Value;
                        ps.TryGetValue(pair.Key, out var p);
                        Require(v != null && p != null, "Ordered mesh draw has an ambiguous or missing SPI pair");
                        Require(Number(v, "m_ShaderRequirements") == Number(p, "m_ShaderRequirements"),
                            "Ordered mesh stages have different feature requirements");
                        var vertexProgram = ReadProgram(draw, table, Name, v, 0);
                        bool instanced = vertexProgram.Keywords.Contains("INSTANCING_ON");
                        if (instanced)
                        {
                            instanceCount++;
                            Require(Field(pass, "m_HasInstancingVariant").AsBool,
                                "Instanced mesh program is disabled on the pass");
                            if (first.Instanced)
                            {
                                var ordinary = AuthoredKey(
                                    vertexProgram.Keywords.Where(k => k != "INSTANCING_ON").OrderBy(k => k, StringComparer.Ordinal),
                                    vertexProgram.LocalKeywords.OrderBy(k => k, StringComparer.Ordinal));
                                Require(vs.ContainsKey(ordinary), "Instanced mesh is missing its ordinary selector");
                            }
                        }
                        var pixelProgram = ReadProgram(draw, table, Name, p, (int)vertexProgram.ProgramType + 2);
                        var vertex = OriginalSpiPipelineSourceLayout.Read(v, Name, 1, true, instanced, false, vertexProgram.Dxbc);
                        var fragment = OriginalSpiPipelineSourceLayout.Read(p, Name, 0, true, instanced, false, pixelProgram.Dxbc);
                        if (instanced)
                        {
                            instanceProperties ??= ShaderMaterialProperties.ReadOriginal(properties, version);
                            OriginalInstanceSourceProfile.ReadMetadataOrMeasured(v, 1, true, Name, instanceProperties, vertexProgram.Dxbc);
                            OriginalInstanceSourceProfile.ReadMetadataOrMeasured(p, 0, true, Name, instanceProperties, pixelProgram.Dxbc);
                        }
                        ValidateUnlitStage(draw, v, vertexProgram, vertex, 1, instanced, Name, fields, false, orderedMesh: true);
                        ValidateUnlitStage(draw, p, pixelProgram, fragment, 0, instanced, Name, fields, false, orderedMesh: true);
                        CheckLink(vertexProgram, vertex, pixelProgram, fragment);
                    }
                    Require(!first.Instanced || instanceCount * 2 == vs.Count,
                        "Ordered mesh material requests missing instanced selectors");
                }
                if (pending != null) table.Write(pending);
                SetOrderedPassModes(first);
            }
        }
    }
}
