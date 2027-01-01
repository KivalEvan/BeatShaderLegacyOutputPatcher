using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;
using Dxbc = ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion
{
    internal static partial class PackedStereoBlitRule
    {
        internal static AssetTypeValueField AppendMeshEyes(AssetTypeValueField source, string version,
            HashSet<string> saved, bool exclusiveMeshMaterials)
        {
            try { return AppendMeshEyesCore(source, version, saved, exclusiveMeshMaterials); }
            catch (UnsupportedProgramException error)
            {
                const string prefix = "Packed scene DXBC: ";
                throw error.Kind switch
                {
                    ProgramRejectionKind.InvalidData => new ShaderValidationException(prefix + error.Message, ShaderValidationFailure.InvalidData, error),
                    ProgramRejectionKind.ResourceLimit => new ShaderValidationException(prefix + error.Message, ShaderValidationFailure.ResourceLimit, error),
                    _ => new UnsupportedShaderException(prefix + error.Message, error, System.Array.Empty<ShaderRuleAttempt>()),
                };
            }
        }

        private static AssetTypeValueField AppendMeshEyesCore(AssetTypeValueField source, string version,
            HashSet<string> saved, bool exclusiveMeshMaterials)
        {
            Require(saved != null, "Packed scene requires the properties of its material owners");
            Require(version == "2021.3.16f1", "Packed scene validation targets the Unity 2021.3.16f1 player form");
            var tree = source.Clone();
            ShaderDependencyRequirements.RequireStandalone(tree, version);
            var schema = ShaderSerializationSchema.Read(tree);
            var form = Field(tree, "m_ParsedForm");
            var subshaders = Items(form, "m_SubShaders");
            Require(subshaders.Count == 1 && Items(subshaders[0], "m_Passes").Count == 1,
                "Packed scene requires a single pass");
            var info = Unity2021ShaderSchema.Inspect(tree, out var programLayout);
            var pass = Pass(tree);
            Require(info.StageCounts.SequenceEqual(new long[] { 2 }), "Packed scene requires a vertex and fragment pass");
            var properties = new Dictionary<string, AssetTypeValueField>(StringComparer.Ordinal);
            foreach (var property in Items(Field(form, "m_PropInfo"), "m_Props"))
            {
                string name = Text(property, "m_Name");
                RequireValid(!properties.ContainsKey(name), "Duplicate packed mesh material property");
                properties.Add(name, property);
            }
            void RequireUnowned(string name) => Require(!properties.ContainsKey(name) && !saved.Contains(name),
                "Packed scene material shadows an engine binding");
            RequireUnowned(NativeView);
            var nonModifiableTextures = ShaderSerializationSchema.NonModifiableTextures(tree);
            bool IsAuthorableTexture(string name) => BundleConverter.IsPackedMeshUserGlobal(name) &&
                properties.TryGetValue(name, out var property) && Number(property, "m_Type") == 4 &&
                Number(Field(property, "m_DefTexture"), "m_TexDim") == 2;
            bool HasFixedTexture(string name)
            {
                for (int i = 0; i < nonModifiableTextures.Count; i++)
                    if (Text(nonModifiableTextures[i], "first") == name) return true;
                return false;
            }
            var names = ReadNames(pass);
            int spi = System.Array.IndexOf(info.KeywordNames, Spi);
            Require(spi >= 0 && info.KeywordFlags[spi] == 0 && !names.ContainsValue(NativeView), "Packed scene requires an unused global SPI binding");
            int instancing = System.Array.IndexOf(info.KeywordNames, "INSTANCING_ON");
            bool passAllowsInstances = Field(pass, "m_HasInstancingVariant").AsBool;
            foreach (string stage in new[] { "progVertex", "progFragment" })
                Require(PlayerKeywordSelection.Read(pass, stage, schema, info.KeywordNames.Length).Contains(spi),
                    "Original player stage does not select SPI");
            var vertices = new Dictionary<string, Unity2021PlayerVariant>(StringComparer.Ordinal);
            var pixels = new Dictionary<string, Unity2021PlayerVariant>(StringComparer.Ordinal);
            foreach (var variant in info.Variants)
            {
                Require(variant.IsTierIndependent && variant.StageName is "progVertex" or "progFragment",
                    "Packed scene requires a tier-independent vertex and fragment pair");
                var keys = info.Programs[variant.ProgramIndex].Keywords;
                foreach (var key in keys)
                    Require(key == "INSTANCING_ON" ? passAllowsInstances && instancing >= 0 && info.KeywordFlags[instancing] == 0 :
                        key is not ("UNITY_SINGLE_PASS_STEREO" or "STEREO_MULTIVIEW_ON" or "STEREO_CUBEMAP_RENDER_ON") &&
                        key.IndexOf("INSTANCING", StringComparison.Ordinal) < 0, "Unsupported packed scene engine selector");
                var selector = string.Join(" ", keys.OrderBy(k => k, StringComparer.Ordinal));
                var stage = variant.StageName == "progVertex" ? vertices : pixels;
                Require(!stage.ContainsKey(selector), "Ambiguous packed scene selector");
                stage.Add(selector, variant);
            }
            Require(vertices.Count > 0 && vertices.ContainsKey("") && vertices.Keys.All(pixels.ContainsKey) && vertices.Count == pixels.Count,
                "Packed scene selector pairs are incomplete");
            RequireLimit(info.Entries.Count <= UnityProgramTable.MaximumOutputProgramCount - vertices.Count * 4, "Packed scene append exceeds the program-table limit");
            var programs = new List<byte[]>(info.Entries.Count + vertices.Count * 4);
            programs.AddRange(info.Entries);
            foreach (var vertex in vertices)
            {
                var vs = vertex.Value;
                var ps = pixels[vertex.Key];
                var vertexType = info.Programs[vs.ProgramIndex].ProgramType;
                Require(vertexType is 15 or 16 && info.Programs[ps.ProgramIndex].ProgramType == vertexType + 2 &&
                    Number(vs.Record, "m_ShaderRequirements") == Number(ps.Record, "m_ShaderRequirements"),
                    "Packed scene requires paired D3D11 SM4 or SM5 program metadata and requirements");
                var v = Prepare(vs, 1);
                var p = Prepare(ps, 0);
                var link = v.originalPlan.InstanceStage != null
                    ? p.originalPlan.InstanceStage != null
                        ? D3D11ProgramRetargeter.ValidateOriginalInstanceLink(v.original, v.originalPlan, p.original, p.originalPlan)
                        : D3D11ProgramRetargeter.ValidatePackedMeshVertexInstanceStaticFragmentLink(v.original, v.originalPlan, p.original, p.originalPlan)
                    : v.vertexId
                        ? D3D11ProgramRetargeter.ValidatePackedMeshVertexIdLink(v.original, v.originalPlan, p.original, p.originalPlan)
                        : D3D11ProgramRetargeter.ValidateOriginalSourceStaticLink(v.original, v.originalPlan, p.original, p.originalPlan);
                VerifyResult(link, "Original packed scene pair");
                VerifyResult(D3D11Unity2021MonoSource.ValidatePackedMeshInterface(v.code, p.code), "Packed scene derivative link");
                VerifyResult(D3D11MonoToSpiRetargeter.ValidateNativeFieldEyeLink(v.code, p.code), "Packed scene rasterizer eye link");
                Add(vs, v.settings, v.code);
                Add(ps, p.settings, p.code);
            }
            programLayout.Write(programs);
            var written = Unity2021ShaderSchema.Inspect(tree, out _, converted: true);
            RequirePreserved(written.Entries.Count == programs.Count && written.Variants.Count == info.Variants.Count + vertices.Count * 2,
                "Packed scene derivative table did not round trip");
            for (int i = 0; i < programs.Count; i++)
                RequirePreserved(written.Entries[i].SequenceEqual(programs[i]), "Packed scene derivative payload did not round trip");
            return tree;

            (ProgramRetargetingPlan originalPlan, byte[] settings, byte[] code, byte[] original, bool vertexId) Prepare(Unity2021PlayerVariant variant, int stage)
            {
                var original = info.Programs[variant.ProgramIndex];
                byte[] body = original.Dxbc;
                var sections = Dxbc.ParseContainer(body);
                Dxbc.ValidateChecksum(body);
                var input = sections.FirstOrDefault(part => part.Tag == "ISGN");
                Dxbc.RequireValid(input != null && sections.Any(part => part.Tag == "OSGN"), "Packed mesh source requires both DXBC signatures");
                DxbcProgramModel.ShaderSection(sections);
                original.RequireMetadataModel();
                bool vertexId = stage == 1 && Dxbc.DecodeSignature(input.Data).Any(row => row.SystemValue == 6);
                var settings = info.Parameters[variant.ParameterIndex];
                Require(!settings.Groups.Any(g => g.Name == NativeView) && !settings.Bindings.Any(b => b.Name == NativeView),
                    "Original program already owns the native stereo view bank");
                bool instanced = original.Keywords.Contains("INSTANCING_ON");
                var layout = Unity2021OriginalSourceLayout.ReadWithSource(settings, variant.CommonParameters, names, stage, false, original.Dxbc, allowMaterialArrays: instanced);
                var plan = layout.Plan;
                Require(!plan.Stereo && !plan.StructuredBufferRegister.HasValue && !layout.UsesStaticInstanceArrays,
                    "Packed scene proof requires original ordinary mesh resources");
                if (instanced && stage == 1 && !plan.BaseBuffer.HasValue)
                    body = D3D11OriginalSignatureOnlyInstanceSource.ProjectUnusedMeshInstanceTail(body);
                OriginalInstanceStagePlan instances = null;
                if (plan.BaseBuffer.HasValue)
                {
                    Require(instanced && !vertexId, "Unqualified object instance carrier");
                    try
                    {
                        var arrays = layout.Buffers.Where(bank => bank.Fields.Any(f => f.StructureName != null)).Select(bank =>
                            new OriginalInstanceArrayMetadata(bank.Register, bank.Fields[0].StructureStrideBytes,
                                bank.Fields.Select(f => new OriginalInstanceArrayField(f.ByteOffset, f.Columns, f.Rows == 1 ? 0 : f.Rows))));
                        instances = D3D11OriginalInstanceMetadataContract.DescribeMeshEyes(body, stage, OriginalObjectInstanceMode.OriginalMono,
                            plan.BaseBuffer.Value, arrays, plan.Textures);
                    }
                    catch (ArgumentException error)
                    {
                        throw new ShaderValidationException("Invalid packed mesh instance metadata: " + error.Message,
                            ShaderValidationFailure.InvalidData, error);
                    }
                }
                var buffers = new ConstantBufferSlot[plan.Buffers.Count];
                for (int index = 0; index < buffers.Length; index++)
                {
                    var buffer = plan.Buffers[index];
                    var array = instances?.Arrays.FirstOrDefault(a => a.Register == buffer.Register);
                    buffers[index] = new ConstantBufferSlot(buffer.Register, buffer.Rows, array?.ReadableMasks ?? buffer.ReadableMasks);
                }
                var sourcePlan = new ProgramRetargetingPlan(stage, buffers, plan.Textures, plan.Samplers,
                    [], null, [], false, false, null, [], null, instances);
                foreach (var texture in layout.Textures)
                {
                    string name = texture.BindingName;
                    // A fullscreen source and an ordinary mesh can both be named _MainTex.
                    // Only the latter has a proven material binding here.
                    bool independent = IsAuthorableTexture(name) && (name != "_MainTex" || exclusiveMeshMaterials && !HasFixedTexture(name));
                    bool audio = name == LegacyOriginalAudioTextureProfile.Semantic && !properties.ContainsKey(name) && !HasFixedTexture(name);
                    Require(texture.UnityDimension == 2 && (independent || audio), "Unqualified packed scene texture: " + name);
                }
                var mappings = new List<MonoNativeStereoField>();
                var camera = new List<Unity2021Parameters.Parameter>();
                foreach (var binding in layout.Buffers)
                {
                    bool engine = binding.BindingName is "UnityPerFrame" or "UnityPerCamera" or "UnityPerDraw"
                        or "UnityDrawCallInfo" or "UnityInstancing_PerDraw0";
                    if (engine) RequireUnowned(binding.BindingName);
                    Require(engine || IsSceneGlobals(binding) || IsAuthoredBank(binding),
                        "Unqualified packed scene buffer: " + binding.BindingName);
                    foreach (var field in binding.Fields)
                    {
                        if (engine) RequireUnowned(field.BindingName);
                        (string Name, int Row) mapped = (binding.BindingName, field.BindingName) switch
                        {
                            ("UnityPerFrame", "unity_MatrixVP") => ("unity_StereoMatrixVP", 32),
                            ("UnityPerFrame", "unity_MatrixV") => ("unity_StereoMatrixV", 16),
                            ("UnityPerFrame", "glstate_matrix_projection") => ("unity_StereoMatrixP", 0),
                            ("UnityPerCamera", "_WorldSpaceCameraPos") => ("unity_StereoWorldSpaceCameraPos", 64),
                            _ => (null, 0),
                        };
                        if (mapped.Name == null)
                        {
                            Require(binding.BindingName != "UnityPerFrame" && (binding.BindingName != "UnityPerCamera" ||
                                field.BindingName is "_Time" or "_SinTime" or "_CosTime" or "unity_DeltaTime"),
                                "Unqualified packed scene camera input: " + field.BindingName);
                            continue;
                        }
                        RequireUnowned(mapped.Name);
                        mappings.Add(new MonoNativeStereoField(binding.Register, field.ByteOffset / 16, field.Rows, mapped.Row));
                        camera.Add(new Unity2021Parameters.Parameter { Name = mapped.Name, Type = 0, Rows = field.Rows,
                            Columns = field.Columns, Matrix = field.Rows == 4 ? 1 : 0, ArraySize = 2, Offset = mapped.Row * 16 });
                    }
                }
                Require(stage == 0 || camera.Count > 0, "Packed scene vertex has no original camera transform");
                int slot = FreshSlot(sourcePlan);
                var converted = D3D11MonoToSpiRetargeter.ConvertNativeMeshFields(body, sourcePlan, mappings, slot, vertexId);
                RequireProgram(converted.RejectionKind, "Packed scene eye conversion: " + string.Join("; ", converted.Diagnostics));
                byte[] parameterBytes = info.Entries[variant.ParameterIndex];
                if (camera.Count > 0)
                {
                    settings = Unity2021Parameters.Parse(parameterBytes);
                    settings.Groups.Add(new Unity2021Parameters.Group { Name = NativeView, Size = 1056, Structures = [], Parameters = camera });
                    settings.Bindings.Add(new Unity2021Parameters.Binding { Name = NativeView, Kind = 1, Slot = slot });
                    parameterBytes = settings.Encode();
                }
                return (sourcePlan, parameterBytes, converted.Program, body, vertexId);
            }

            bool IsSceneGlobals(Original2021SourceBuffer buffer)
            {
                if (buffer.BindingName != "$Globals") return false;
                foreach (var field in buffer.Fields)
                {
                    if (field.Rows == 1 && field.ArrayElements == 0 && BundleConverter.IsPackedMeshUserGlobal(field.BindingName)) continue;
                    // A mixed globals bank can contain material controls alongside global values.
                    // Only the material declaration can establish their shape and ownership.
                    if (exclusiveMeshMaterials && (field.BindingName is "_Alpha" or "_Bloom" or "_Cutout" or "_Color") &&
                        field.Rows == 1 && field.ArrayElements == 0 && field.UnityNumericType == 0 && field.StructureName == null &&
                        field.Columns == (field.BindingName == "_Color" ? 4 : 1))
                    {
                        CurrentUrpForwardAdapterProof.RequireAuthoredField(new RuntimeBufferParameter(field.BindingName,
                            field.ByteOffset, field.Columns), properties, allowPackedVector: false);
                        continue;
                    }
                    if (!IsMaterialTextureTransform(field)) return false;
                }
                return true;
            }

            bool IsMaterialTextureTransform(Original2021SourceField field)
            {
                string name = field.BindingName;
                const string suffix = "_ST";
                if (!exclusiveMeshMaterials || !name.EndsWith(suffix, StringComparison.Ordinal) ||
                    field.ByteOffset % 16 != 0 || field.StructureName != null || properties.ContainsKey(name) || saved.Contains(name)) return false;
                string texture = name.Substring(0, name.Length - suffix.Length);
                if (!IsAuthorableTexture(texture) || HasFixedTexture(texture)) return false;
                CurrentUrpForwardAdapterProof.RequireAuthoredField(new RuntimeBufferParameter(name, field.ByteOffset, field.Columns,
                    field.Rows == 1 ? 0 : field.Rows, field.ArrayElements, (UnityShaderNumericType)field.UnityNumericType),
                    properties, allowPackedVector: false);
                return true;
            }

            bool IsAuthoredBank(Original2021SourceBuffer buffer)
            {
                const string prefix = "UnityInstancing_";
                string bank = buffer.BindingName;
                bool instanced = bank.StartsWith(prefix, StringComparison.Ordinal);
                if (instanced) bank = bank.Substring(prefix.Length);
                if (!BundleConverter.IsPackedMeshUserGlobal(bank) || bank.StartsWith("PerDraw", StringComparison.Ordinal) ||
                    buffer.Fields.Count == 0) return false;
                foreach (var field in buffer.Fields)
                {
                    string name = field.BindingName;
                    if (field.Rows != 1 || field.ArrayElements != 0 || field.UnityNumericType != 0 ||
                        instanced != (field.StructureName != null) ||
                        !(name is "_Color" or "_Cutout" || BundleConverter.IsPackedMeshUserGlobal(name))) return false;
                    CurrentUrpForwardAdapterProof.RequireAuthoredField(new RuntimeBufferParameter(name, field.ByteOffset, field.Columns),
                        properties, allowPackedVector: true);
                }
                return true;
            }

            void Add(Unity2021PlayerVariant variant, byte[] settings, byte[] code)
            {
                var keys = Items(variant.Record, "m_KeywordIndices");
                var indices = new ushort[keys.Count + 1];
                for (int index = 0; index < keys.Count; index++)
                    indices[index] = checked((ushort)Number(keys[index]));
                indices[keys.Count] = checked((ushort)spi);
                System.Array.Sort(indices);
                AppendVariant(pass, programs, info, variant, settings, code, indices);
            }
        }
    }
}
