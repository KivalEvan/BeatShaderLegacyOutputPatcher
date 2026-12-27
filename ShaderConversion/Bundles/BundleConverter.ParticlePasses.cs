using System;
using System.Collections.Generic;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class DirectionalLightingPlan
        {
            private const string ProceduralKeyword = "PROCEDURAL_INSTANCING_ON";
            private const string ParticleInstances = "unity_ParticleInstanceData";
            private enum ParticleRoute { None, Ordered, Procedural }

            private static readonly string[] ParticleStereo = { ProceduralKeyword, "STEREO_INSTANCING_ON" };

            private static bool NativeParticleField(RuntimeBufferParameter field, Dictionary<string, AssetTypeValueField> properties)
            {
                if (field.Semantic is not ("unity_ParticleUVShiftData" or "unity_ParticleUseMeshColors")) return false;
                int components = field.Semantic == "unity_ParticleUVShiftData" ? 4 : 1;
                Require(!properties.ContainsKey(field.Semantic) && field.NumericType == UnityShaderNumericType.Float32 &&
                    field.ComponentCount == components && field.ArrayCount == 0 && field.MatrixRows == 0,
                    "Particle vertex data must retain its native UV and color bindings");
                return true;
            }

            // A depth/stencil or alpha prepass can take the only default slot,
            // hiding every RGB pass. Reassign the family together in source order.
            private bool TryRecordParticlePasses(long id, AssetTypeValueField shader,
                ShaderSerializationSchema schema, List<AssetTypeValueField> passes)
            {
                if (passes.Count < 2 || passes.Count > ForwardModes.Length) return false;
                Candidate first = null, last = null;
                for (int i = 0; i < passes.Count; ++i)
                {
                    var pass = passes[i];
                    if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") is not (6 or 14) ||
                        !pass["m_Tags"].IsDummy && Items(Field(pass, "m_Tags"), "tags").Count != 0) return false;
                    var state = Field(pass, "m_State");
                    var mask = Field(Field(state, "rtBlend0"), "colMask");
                    if (Text(mask, "name") is not ("" or "<noninit>")) return false;
                    float channels = Field(mask, "val").AsFloat;
                    if (i == 0 ? channels is not (0 or 1) : channels is not (14 or 15)) return false;
                    AssetTypeValueField mode = null;
                    foreach (var tag in Items(Field(state, "m_Tags"), "tags"))
                    {
                        if (!IsLightMode(tag)) continue;
                        if (mode != null || !Text(tag, "second").Equals("Always", StringComparison.OrdinalIgnoreCase)) return false;
                        mode = Field(tag, "second");
                    }
                    if (first != null && (first.Mode == null) != (mode == null)) return false;
                    var names = Items(pass, "m_NameIndices");
                    if (ShaderSerializationSchema.ProceduralInstancing(pass) || HasName(names, ProceduralKeyword) ||
                        HasName(names, ParticleInstances) || !HasName(names, StereoOnly[0]) ||
                        HasName(names, Lighting) && (HasName(names, LightColor) || HasName(names, Direction))) return false;
                    var draw = new Candidate { Shader = shader, Schema = schema, Pass = pass, Mode = mode,
                        Particle = ParticleRoute.Ordered, Unlit = true, TargetMode = ForwardModes[i] };
                    if (first == null) first = draw;
                    else last.Next = draw;
                    last = draw;
                }
                candidates.Add(id, first);
                return true;
            }

            private static void RouteParticlePasses(Candidate first, string version)
            {
                var layout = ShaderProgramLayout.Read(first.Shader, first.Schema.EntrySize, version, true);
                for (var draw = first; draw != null; draw = draw.Next)
                {
                    var pass = draw.Pass;
                    var names = ReadPassNames(pass);
                    string Name(long index) => ResolveName(names, index);
                    int stages = Number(pass, "m_ProgramMask") == 14 ? 3 : 2;
                    var vertex = IndexAuthoredStages(layout, pass, "progVertex", Name, null, requireStereoCoverage: true);
                    Require(vertex.Count != 0, "Particle pass has no stereo variants");
                    for (int i = 0; i < GraphicsStages.Length; ++i)
                    {
                        string stage = GraphicsStages[i];
                        if (i >= stages)
                        {
                            Require(ShaderSerializationSchema.IsProgramStageEmpty(pass, stage), "Unexpected particle stage");
                            continue;
                        }
                        var records = i == 0 ? vertex : IndexAuthoredStages(layout, pass, stage, Name, null, requireStereoCoverage: true);
                        Require(records.Count == vertex.Count, "Particle stage selector counts disagree");
                        foreach (var pair in vertex)
                        {
                            Require(records.TryGetValue(pair.Key, out var record) && record != null,
                                "Particle stage has no unique matching stereo variant");
                            Require(Number(record, "m_ShaderRequirements") == Number(pair.Value, "m_ShaderRequirements"),
                                "Particle stages require different shader capabilities");
                            int model = i == 0 ? 0 : checked((int)Number(pair.Value, "m_GpuProgramType") + i * 2);
                            ReadProgram(draw, layout, Name, record, model);
                        }
                    }
                }
                for (var draw = first; draw != null; draw = draw.Next)
                {
                    if (draw.Mode != null) draw.Mode.AsString = draw.TargetMode;
                    else AppendPair(Array(Field(Field(Field(draw.Pass, "m_State"), "m_Tags"), "tags")),
                        "LIGHTMODE", draw.TargetMode);
                }
            }
        }
    }
}
