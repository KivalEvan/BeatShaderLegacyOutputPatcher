using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;

namespace ShaderConversion.Unity
{
    // Scratch metadata projection only. No archive addition, Unity object,
    // registration, variant choice, buffer upload or renderer pass is created.
    internal sealed class PreviewOriginalOpaqueDepthPrograms
    {
        internal byte[] ShaderBytes;
        internal string SourceShaderSha256, SourceMaterialSha256, SourcePassSha256, SourceStateSha256, DerivedShaderSha256;
        internal string SourceVertexSha256, SourcePixelSha256, DepthPixelSha256, SourceAssociationSha256;
        internal string DerivedVertexSha256;
        internal OriginalOpaqueDepthNativeStereoReceipt NativeStereo;
        internal int SourceSubshader, SourcePass, PrivatePass, SourceVertex, SourcePixel, HardwareTier;
        internal int SourceMaterialCustomRenderQueue;
        internal string SourceLightMode;
        internal IReadOnlyDictionary<string, float> EffectiveRasterState;
        internal bool NativeQueueAndRoleSchedulingQualified => false;
        internal OriginalSpiPipelineStagePlan VertexPlan;
        internal IReadOnlyList<OriginalSpsSourceBuffer> VertexBuffers;
        internal IReadOnlyList<PreviewOriginalOpaqueDepthUnobservableInput> UnobservableInputs;
        internal IReadOnlyList<PreviewRetainedMonoShadowBufferAlias> BufferAliases;
        internal IReadOnlyDictionary<string, bool> RequiredGlobalStates, RequiredLocalStates;
        internal bool RequiresCompatibilityKeywordDisabled => true;
        internal bool NativeDepthParticipationQualified => false;
        internal bool RuntimeAdmissionAllowed => false;
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal const string OriginalOpaqueDepthTag = "ShaderConversionOriginalOpaqueDepth";

        // One explicitly associated original tuple per private Shader. The caller
        // must enforce the full receipt selector maps/tier on a distinct owned
        // Material. A native fallback to this tuple is never authorized.
        internal static PreviewOriginalOpaqueDepthPrograms BuildOriginalOpaqueDepthPrograms(
            AssetTypeValueField source, AssetTypeValueField material, ShaderConversionReport report,
            string version, int subshaderIndex, int passIndex, int vertexIndex, int pixelIndex,
            string expectedShaderSha256, string expectedMaterialSha256, string associationSha256,
            string privateName, bool bigEndian, bool useNativeStereoViewBuffer = false)
        {
            if (source == null || material == null || report == null || version == null || privateName == null)
                throw new ArgumentNullException();
            byte[] originalShader = source.WriteToByteArray(bigEndian), originalMaterial = material.WriteToByteArray(bigEndian);
            Require(PreviewCameraCaptureArtifact.Hash(originalShader) == expectedShaderSha256
                && PreviewCameraCaptureArtifact.Hash(originalMaterial) == expectedMaterialSha256,
                "Opaque depth projection lost its exact original Shader/Material payload association.");
            var pointer = Get(material, "m_Shader");
            Require(Number(pointer, "m_FileID") == 0 && Get(pointer, "m_PathID").AsLong == report.ShaderPathId
                && !Get(material, "m_EnableInstancingVariants").AsBool,
                "Opaque depth projection requires its local original non-object-instanced Material owner.");
            var schema = ReadSerializationSchema(source);
            Require(!schema.IsPlayer && schema.HasLocalKeywordArrays && schema.EntrySize == 12,
                "Opaque depth projection is bounded to the existing flat local-keyword envelope writer.");
            var subs = Items(Get(source, "m_ParsedForm"), "m_SubShaders");
            Require(subshaderIndex >= 0 && subshaderIndex < subs.Count, "Opaque depth source subshader is absent.");
            var passes = Items(subs[subshaderIndex], "m_Passes");
            Require(passIndex >= 0 && passIndex < passes.Count && passes.Count < 64, "Opaque depth source pass is absent or over budget.");
            var selected = passes[passIndex];
            Require(Number(selected, "m_Type") == 0 && Number(selected, "m_ProgramMask") == 6
                && new[] { "progGeometry", "progHull", "progDomain" }.All(stage => Items(Get(selected, stage), "m_SubPrograms").Count == 0),
                "Opaque depth projection requires the original ordinary vertex/pixel pass.");
            var state = Get(selected, "m_State");
            var raster = RequireOpaqueDepthRaster(source, state, material);
            var modes = Items(Get(state, "m_Tags"), "tags").Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
            Require(modes.Length == 1 && !string.IsNullOrEmpty(privateName)
                && privateName != Get(Get(source, "m_ParsedForm"), "m_Name").AsString,
                "Opaque depth projection requires one exact source role and a distinct private Shader name.");
            Require(subs.SelectMany(sub => Items(sub, "m_Passes")).All(pass =>
                Get(Get(pass, "m_State"), "m_Name").AsString != OriginalOpaqueDepthTag
                && !Items(Get(Get(pass, "m_State"), "m_Tags"), "tags").Any(tag => Get(tag, "second").AsString == OriginalOpaqueDepthTag)),
                "Opaque depth private pass identity collides with an authored pass.");
            var names = Items(selected, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            var backend = typeof(ShaderConversionReport).Assembly;
            var layout = ShaderMetadataAccess.ReadLayout(source, schema.EntrySize, version, true, false);
            Require(!layout.IsMixed, "Opaque depth projection requires the existing complete D3D11 table writer.");
            var programs = layout.TargetPrograms.ToArray();
            Require(programs.Length == report.OutputProgramCount && vertexIndex >= 0 && pixelIndex >= 0
                && vertexIndex < report.OriginalProgramCount && pixelIndex < report.OriginalProgramCount,
                "Opaque depth projection requires retained original program indices and the complete converted prefix.");
            AssetTypeValueField Record(string stage, int index) => Items(Get(selected, stage), "m_SubPrograms")
                .Single(record => Number(record, "m_BlobIndex") == index);
            var vertexRecord = Record("progVertex", vertexIndex); var pixelRecord = Record("progFragment", pixelIndex);
            Require(Number(vertexRecord, "m_ShaderHardwareTier") == Number(pixelRecord, "m_ShaderHardwareTier"),
                "Opaque depth source stage tiers differ.");
            var vertexEnvelope = ReadTessellationEnvelope(programs[vertexIndex], vertexRecord, names, false, schema);
            var pixelEnvelope = ReadTessellationEnvelope(programs[pixelIndex], pixelRecord, names, false, schema);
            byte[] vertex = vertexEnvelope.Dxbc, pixel = pixelEnvelope.Dxbc;
            string VertexHash = OriginalDepthStageHash(report, vertexIndex, "Vertex");
            string PixelHash = OriginalDepthStageHash(report, pixelIndex, "Fragment");
            Require(PreviewCameraCaptureArtifact.Hash(vertex) == VertexHash && PreviewCameraCaptureArtifact.Hash(pixel) == PixelHash,
                "Opaque depth exact original stage hashes differ from the append report.");
            var sources = report.RuntimeRequirements.Where(requirement => requirement.SubShaderIndex == subshaderIndex
                && requirement.PassIndex == passIndex && requirement.OriginalSpiSource != null).Select(requirement => requirement.OriginalSpiSource).ToArray();
            var vertexSource = sources.Single(item => item.OriginalProgramIndex == vertexIndex);
            var pixelSource = sources.Single(item => item.OriginalProgramIndex == pixelIndex);
            Require(vertexSource.LinkedOriginalProgramIndices.Contains(pixelIndex) && pixelSource.LinkedOriginalProgramIndices.Contains(vertexIndex),
                "Opaque depth source pair lacks reciprocal original report linkage.");
            var globalStates = OriginalDepthSelectorStates(selected, report, names, vertexRecord, pixelRecord, "m_GlobalKeywordIndices");
            var localStates = OriginalDepthSelectorStates(selected, report, names, vertexRecord, pixelRecord, "m_LocalKeywordIndices");
            Require(globalStates.TryGetValue("STEREO_INSTANCING_ON", out bool stereo) && stereo,
                "Opaque depth projection retains only its actual original SPI selector.");
            var nativeType = backend.GetType("ShaderConversion.OriginalSpiPipelineSourceLayout", true);
            var nativeVertex = InvokeProof(nativeType, "Read", vertexRecord, (Func<long, string>)(key => names[key]), 1, true, false, false, vertex);
            var nativePixel = InvokeProof(nativeType, "Read", pixelRecord, (Func<long, string>)(key => names[key]), 0, true, false, false, pixel);
            var vertexPlan = (OriginalSpiPipelineStagePlan)ProofMember(nativeVertex, "Plan");
            var pixelPlan = (OriginalSpiPipelineStagePlan)ProofMember(nativePixel, "Plan");
            var buffers = ((IEnumerable)ProofMember(nativeVertex, "Buffers")).Cast<OriginalSpsSourceBuffer>().ToArray();
            Require(buffers.Select(buffer => buffer.Register + ":" + buffer.Layout.LayoutId).SequenceEqual(
                vertexSource.Buffers.Select(buffer => buffer.Register + ":" + buffer.Layout.LayoutId)),
                "Opaque depth complete original vertex typed input layouts differ from the report.");
            var projectionType = typeof(D3D11ProgramValidator).Assembly.GetType("ShaderConversion.Core.DxbcOriginalOpaqueDepthProjection", true);
            var projection = InvokeProof(projectionType, "Create", vertex, pixel, vertexPlan, pixelPlan, VertexHash, PixelHash, associationSha256);
            var depthPixel = (byte[])projection.GetType().GetMethod("CopyPixel", ProofMembers).Invoke(projection, null);
            Require(((byte[])projection.GetType().GetMethod("CopyVertex", ProofMembers).Invoke(projection, null)).SequenceEqual(vertex),
                "Opaque depth Core projection did not retain the entire original vertex container.");

            var derived = source.Clone(); var privatePass = selected.Clone();
            var privateState = Get(privatePass, "m_State");
            Get(privateState, "m_Name").AsString = OriginalOpaqueDepthTag;
            Get(Items(Get(privateState, "m_Tags"), "tags").Single(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)), "second").AsString = OriginalOpaqueDepthTag;
            var output = programs.Select(program => (byte[])program.Clone()).ToList();
            var addedVertex = vertexRecord.Clone(); Get(addedVertex, "m_BlobIndex").AsInt = output.Count;
            var privateBuffers = useNativeStereoViewBuffer
                ? buffers.Where(buffer => buffer.Layout.SourceBufferName != "UnityStereoGlobals").ToArray() : buffers;
            RequireFreshRetainedShadowAliases(source, RetainedShadowBufferAliases(privateBuffers));
            var aliases = AliasRetainedShadowBindings(privatePass, vertexRecord, addedVertex, vertexEnvelope, privateBuffers);
            OriginalOpaqueDepthNativeStereoReceipt nativeStereo = null;
            if (useNativeStereoViewBuffer)
                nativeStereo = RebaseOriginalOpaqueDepthStereo(privatePass, addedVertex, vertexEnvelope, vertex, vertexPlan,
                    buffers, vertexIndex, associationSha256, schema);
            else Require(vertexEnvelope.Dxbc.SequenceEqual(vertex), "Opaque depth private bank aliases changed vertex DXBC.");
            var emittedVertex = vertexEnvelope.Dxbc;
            string derivedVertexHash = PreviewCameraCaptureArtifact.Hash(emittedVertex);
            string depthPixelHash = PreviewCameraCaptureArtifact.Hash(depthPixel);
            var unobservableInputs = PreviewOriginalOpaqueDepthUnobservableInput.Prepare(vertex, emittedVertex, depthPixel,
                buffers, VertexHash, derivedVertexHash, depthPixelHash, associationSha256);
            output.Add(EncodeTessellationEnvelope(vertexEnvelope));
            SetOriginalDepthRecords(privatePass, "progVertex", new[] { addedVertex });
            var addedPixel = pixelRecord.Clone(); Get(addedPixel, "m_BlobIndex").AsInt = output.Count;
            foreach (string bank in new[] { "m_VectorParams", "m_MatrixParams", "m_TextureParams", "m_BufferParams", "m_ConstantBuffers", "m_ConstantBufferBindings", "m_UAVParams", "m_Samplers" })
                SetOriginalDepthArray(Get(addedPixel, bank), new AssetTypeValueField[0]);
            Require(Number(Get(addedPixel, "m_Channels"), "m_SourceMap") == 0
                && Items(Get(addedPixel, "m_Channels"), "m_Channels").Count == 0,
                "Opaque depth pixel template has an unqualified native channel map.");
            pixelEnvelope.Dxbc = depthPixel;
            Require(pixelEnvelope.Version == 201806140,
                "Opaque depth empty native bindings are qualified only for the existing local-keyword envelope schema.");
            var emptyBindings = new byte[32];
            System.Buffer.BlockCopy(pixelEnvelope.Bindings, 0, emptyBindings, 0, 4); // Preserve the opaque source-map word.
            System.Buffer.BlockCopy(BitConverter.GetBytes(1), 0, emptyBindings, 8, 4); // One empty loose-parameter group; zero channels/bindings/structures.
            pixelEnvelope.Bindings = emptyBindings;
            var pixelBytes = EncodeTessellationEnvelope(pixelEnvelope);
            var privateNames = Items(privatePass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            ReadTessellationEnvelope(pixelBytes, addedPixel, privateNames, false, schema); // Existing checked empty-binding parser, no new native writer.
            output.Add(pixelBytes); SetOriginalDepthRecords(privatePass, "progFragment", new[] { addedPixel });
            var normalizedState = privateState.Clone(); Get(normalizedState, "m_Name").AsString = Get(state, "m_Name").AsString;
            Get(Items(Get(normalizedState, "m_Tags"), "tags").Single(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)), "second").AsString = Get(modes[0], "second").AsString;
            Require(normalizedState.WriteToByteArray(bigEndian).SequenceEqual(state.WriteToByteArray(bigEndian)),
                "Opaque depth projection changed authored raster state beyond the private role/name.");
            var targetPasses = Get(Items(Get(derived, "m_ParsedForm"), "m_SubShaders")[subshaderIndex], "m_Passes");
            SetOriginalDepthArray(targetPasses, passes.Select(pass => pass.Clone()).Concat(new[] { privatePass }).ToArray());
            Get(derived, "m_Name").AsString = privateName; Get(Get(derived, "m_ParsedForm"), "m_Name").AsString = privateName;
            var outputLayout = ShaderMetadataAccess.ReadLayout(derived, schema.EntrySize, version, true, false);
            ShaderMetadataAccess.WritePrograms(outputLayout, output.ToArray());
            byte[] result = derived.WriteToByteArray(bigEndian);
            // Removing only the private pass/programs/names must recover every source Shader byte.
            SetOriginalDepthArray(targetPasses, passes.Select(pass => pass.Clone()).ToArray());
            Get(derived, "m_Name").AsString = Get(source, "m_Name").AsString;
            Get(Get(derived, "m_ParsedForm"), "m_Name").AsString = Get(Get(source, "m_ParsedForm"), "m_Name").AsString;
            var restore = ShaderMetadataAccess.ReadLayout(derived, schema.EntrySize, version, true, false);
            ShaderMetadataAccess.WritePrograms(restore, programs);
            Require(derived.WriteToByteArray(bigEndian).SequenceEqual(originalShader)
                && source.WriteToByteArray(bigEndian).SequenceEqual(originalShader)
                && material.WriteToByteArray(bigEndian).SequenceEqual(originalMaterial),
                "Opaque depth projection cannot independently recover the complete source Shader/Material.");
            return new PreviewOriginalOpaqueDepthPrograms
            {
                ShaderBytes = result, SourceShaderSha256 = expectedShaderSha256, SourceMaterialSha256 = expectedMaterialSha256,
                SourcePassSha256 = PreviewCameraCaptureArtifact.Hash(selected.WriteToByteArray(bigEndian)),
                SourceStateSha256 = PreviewCameraCaptureArtifact.Hash(state.WriteToByteArray(bigEndian)), DerivedShaderSha256 = PreviewCameraCaptureArtifact.Hash(result),
                SourceVertexSha256 = VertexHash, SourcePixelSha256 = PixelHash, DepthPixelSha256 = depthPixelHash,
                DerivedVertexSha256 = derivedVertexHash, NativeStereo = nativeStereo, UnobservableInputs = unobservableInputs,
                SourceAssociationSha256 = associationSha256, SourceSubshader = subshaderIndex, SourcePass = passIndex, PrivatePass = passes.Count,
                SourceVertex = vertexIndex, SourcePixel = pixelIndex, HardwareTier = Number(vertexRecord, "m_ShaderHardwareTier"),
                VertexPlan = vertexPlan, VertexBuffers = Array.AsReadOnly(buffers), BufferAliases = Array.AsReadOnly(aliases),
                RequiredGlobalStates = globalStates, RequiredLocalStates = localStates, EffectiveRasterState = raster,
                SourceMaterialCustomRenderQueue = Number(material, "m_CustomRenderQueue"), SourceLightMode = Get(modes[0], "second").AsString
            };
        }

        private static string OriginalDepthStageHash(ShaderConversionReport report, int index, string stage)
        {
            var hashes = report.StageConversions.Where(item => item.OriginalProgramIndex == index && item.Stage == stage)
                .Select(item => item.OriginalProgramSha256).Distinct(StringComparer.Ordinal).ToArray();
            Require(hashes.Length == 1 && hashes[0] != null, "Opaque depth source stage has no unique original DXBC hash.");
            return hashes[0];
        }

        private static IReadOnlyDictionary<string, bool> OriginalDepthSelectorStates(AssetTypeValueField pass,
            ShaderConversionReport report, Dictionary<long, string> names, AssetTypeValueField vertex, AssetTypeValueField pixel, string scope)
        {
            var vertices = Items(Get(pass, "progVertex"), "m_SubPrograms").Where(record => Number(record, "m_BlobIndex") < report.OriginalProgramCount);
            var pixels = Items(Get(pass, "progFragment"), "m_SubPrograms").Where(record => Number(record, "m_BlobIndex") < report.OriginalProgramCount);
            string[] Keys(AssetTypeValueField record) => Items(record, scope).Select(key => names[(long)key.AsInt]).ToArray();
            var vd = new HashSet<string>(vertices.SelectMany(Keys), StringComparer.Ordinal);
            var pd = new HashSet<string>(pixels.SelectMany(Keys), StringComparer.Ordinal);
            var vk = new HashSet<string>(Keys(vertex), StringComparer.Ordinal); var pk = new HashSet<string>(Keys(pixel), StringComparer.Ordinal);
            Require(vk.Where(pd.Contains).OrderBy(key => key, StringComparer.Ordinal).SequenceEqual(pk.Where(vd.Contains).OrderBy(key => key, StringComparer.Ordinal)),
                "Opaque depth original stage keyword scopes disagree.");
            return new ReadOnlyDictionary<string, bool>(vd.Concat(pd).Distinct(StringComparer.Ordinal)
                .ToDictionary(key => key, key => vk.Contains(key) || pk.Contains(key), StringComparer.Ordinal));
        }

        // Metadata depth equivalence only. The caller still owns effective native
        // queue/subshader/pass selection and pre-collector scheduling; RenderType
        // or an Inspector mode property cannot establish those contracts.
        private static IReadOnlyDictionary<string, float> RequireOpaqueDepthRaster(
            AssetTypeValueField source, AssetTypeValueField state, AssetTypeValueField material)
        {
            var parsed = Get(source, "m_ParsedForm");
            var properties = ReadNativeMaterialPropertyTypes(parsed);
            var declarations = Items(Get(parsed, "m_PropInfo"), "m_Props")
                .GroupBy(property => Get(property, "m_Name").AsString, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            var saved = Get(material, "m_SavedProperties");
            var savedValues = new Dictionary<string, List<Tuple<string, AssetTypeValueField>>>(StringComparer.Ordinal);
            foreach (string bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }
                .Where(name => saved.Children.Any(child => child.FieldName == name)))
            foreach (var entry in Items(saved, bank))
            {
                string name = Get(entry, "first").AsString;
                if (!savedValues.TryGetValue(name, out var entries))
                    savedValues.Add(name, entries = new List<Tuple<string, AssetTypeValueField>>());
                entries.Add(Tuple.Create(bank, Get(entry, "second")));
            }
            var effective = new Dictionary<string, float>(StringComparer.Ordinal);
            float Scalar(string path, AssetTypeValueField value)
            {
                Require(value.TemplateField.Type == "SerializedShaderFloatValue"
                    && Get(value, "val").TemplateField.ValueType == AssetValueType.Float,
                    "Opaque depth requires the exact serialized scalar raster-state schema: " + path);
                string name = Get(value, "name").AsString;
                float result;
                if (string.IsNullOrEmpty(name) || name == "<noninit>") result = Get(value, "val").AsFloat;
                else
                {
                    Require(properties.TryGetValue(name, out int type) && (type == 2 || type == 3),
                        "Opaque depth named raster state requires its declared Float/Range property: " + name);
                    if (savedValues.TryGetValue(name, out var entries))
                    {
                        Require(entries.Count == 1 && entries[0].Item1 == "m_Floats"
                            && entries[0].Item2.TemplateField.ValueType == AssetValueType.Float
                            && entries[0].Item2.Children.Count == 0,
                            "Opaque depth named raster state has ambiguous or incompatible saved storage: " + name);
                        result = entries[0].Item2.AsFloat;
                    }
                    else result = Get(declarations[name], "m_DefValue[0]").AsFloat;
                }
                Require(!float.IsNaN(result) && !float.IsInfinity(result), "Opaque depth raster state is not finite: " + path);
                effective.Add(path, result); return result;
            }
            Require(Items(material, "disabledShaderPasses").Count == 0,
                "Opaque depth projection requires its original enabled Material pass state.");
            for (int target = 0; target < 8; target++)
            {
                string prefix = "rtBlend" + target;
                var blend = Get(state, prefix);
                var expectedBlend = new Dictionary<string, float> { ["srcBlend"] = 1, ["destBlend"] = 0,
                    ["srcBlendAlpha"] = 1, ["destBlendAlpha"] = 0, ["blendOp"] = 0, ["blendOpAlpha"] = 0, ["colMask"] = 15 };
                Require(expectedBlend.All(pair => Scalar(prefix + "." + pair.Key, Get(blend, pair.Key)) == pair.Value),
                    "Opaque depth requires effective One/Zero Add color/alpha blend state and a complete color mask: " + prefix);
            }
            var expected = new Dictionary<string, float> { ["zWrite"] = 1, ["zTest"] = 4, ["zClip"] = 1,
                ["culling"] = 2, ["alphaToMask"] = 0, ["offsetFactor"] = 0, ["offsetUnits"] = 0 };
            Require(expected.All(pair => Scalar(pair.Key, Get(state, pair.Key)) == pair.Value),
                "Opaque depth raster state is outside the already qualified opaque projection cohort.");
            foreach (string face in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
            {
                var value = Get(state, face);
                Require(Scalar(face + ".pass", Get(value, "pass")) == 0 && Scalar(face + ".fail", Get(value, "fail")) == 0
                    && Scalar(face + ".zFail", Get(value, "zFail")) == 0 && Scalar(face + ".comp", Get(value, "comp")) == 8,
                    "Opaque depth projection cannot repeat a stencil effect or infer an earlier stencil input.");
            }
            return new ReadOnlyDictionary<string, float>(effective);
        }

        private static void SetOriginalDepthRecords(AssetTypeValueField pass, string stage, AssetTypeValueField[] records)
            => SetOriginalDepthArray(Get(Get(pass, stage), "m_SubPrograms"), records);
        private static void SetOriginalDepthArray(AssetTypeValueField field, AssetTypeValueField[] records)
        {
            var array = field.TemplateField.IsArray ? field : Get(field, "Array");
            array.Children = records.ToList(); array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(records.Length));
        }
    }
}
