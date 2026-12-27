using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // SPI-only append. Shared parameter blocks are immutable: only a wholly
    // variant-owned stereo group can be renamed. No flattened common aliases.
    internal static class Unity2021OriginalSpiRule
    {
        private const string Spi = "STEREO_INSTANCING_ON", Marker = "ASSET_PIPELINE_COMPATIBILITY";
        private const string SourceBuffer = "UnityStereoGlobals", TargetBuffer = "UnityStereoViewBuffer";

        internal static ShaderRewrite Patch(AssetTypeValueField tree, bool addTags)
        {
            var inspection = Unity2021ShaderSchema.Inspect(tree);
            ShaderDependencyRequirements.RequireStandalone(tree, "2021.3.16f1");
            Require(!addTags, "2021 original SPI append preserves all existing tags");
            var form = Field(tree, "m_ParsedForm"); var subshaders = Items(form, "m_SubShaders");
            Require(subshaders.Count == 1 && Items(subshaders[0], "m_Passes").Count == 1,
                "2021 original SPI append requires one executable pass");
            var pass = Items(subshaders[0], "m_Passes")[0];
            Require(Number(pass, "m_Type") == 0 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && !Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                "2021 original SPI append excludes capture, UsePass and object/procedural instancing");
            var platforms = Field(Field(pass, "m_Platforms"), "Array");
            Require(Number(pass, "m_ProgramMask") == 6 && inspection.StageCounts.SequenceEqual(new long[] { 2 })
                && platforms.Value.ValueType == AssetValueType.ByteArray && platforms.AsByteArray.SequenceEqual(new byte[] { 4 }),
                "2021 original SPI append requires the two-stage D3D11 player layout");
            Require(!inspection.KeywordNames.Contains(Marker), "Already-converted 2021 keyword table");
            RequireLimit(inspection.KeywordNames.Length < 256, "Compatibility keyword exceeds the 2021 keyword limit");
            var spiIndex = System.Array.IndexOf(inspection.KeywordNames, Spi);
            Require(spiIndex >= 0 && inspection.KeywordFlags[spiIndex] == 0, "Original SPI keyword must be global");
            var mask = Items(pass, "m_SerializedKeywordStateMask");
            RequireValid(mask.Select(Number).Distinct().Count() == mask.Count
                && mask.All(f => Number(f) >= 0 && Number(f) < inspection.KeywordNames.Length), "Invalid 2021 pass keyword mask");
            Require(mask.Any(f => Number(f) == spiIndex), "Original SPI keyword is absent from the pass mask");
            var names = new Dictionary<long, string>(); var values = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in Items(pass, "m_NameIndices"))
            {
                var index = Number(pair, "second"); var name = Text(pair, "first");
                RequireValid(index >= 0 && index <= int.MaxValue && !names.ContainsKey(index) && name.Length > 0 && values.Add(name),
                    "Invalid 2021 pass name index");
                names.Add(index, name);
            }
            string Name(AssetTypeValueField f)
            { RequireValid(names.TryGetValue(Number(f, "m_NameIndex"), out var name), "Missing 2021 common-parameter name index"); return name; }

            foreach (var unused in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
            {
                var stage = Field(pass, unused);
                Require(Items(stage, "m_SubPrograms").Count == 0 && Items(stage, "m_PlayerSubPrograms").Count == 0
                    && Items(stage, "m_ParameterBlobIndices").Count == 0, "Unsupported 2021 original SPI stage " + unused);
                Require(Field(stage, "m_CommonParameters").Children.All(f => Array(f).Children.Count == 0),
                    "Unexpected parameters on an absent 2021 stage");
            }
            Require(inspection.Variants.Count == 4, "2021 original SPI append requires one MONO/SPI pair per stage");
            Unity2021PlayerVariant Select(string stageName)
            {
                var stage = inspection.Variants.Where(v => v.StageName == stageName).ToArray();
                Require(stage.Length == 2 && stage.All(v => v.IsTierIndependent), "2021 original SPI append requires collapsed tier-independent pairs");
                var selectors = new HashSet<string>(StringComparer.Ordinal);
                foreach (var variant in stage)
                {
                    var keywords = inspection.Programs[variant.ProgramIndex].Keywords;
                    Require(keywords.Length == 0 || keywords.SequenceEqual(new[] { Spi }), "Unsupported 2021 original SPI feature family");
                    RequireValid(selectors.Add(string.Join(",", keywords)), "Ambiguous duplicate 2021 player selector");
                    var program = inspection.Programs[variant.ProgramIndex];
                    Require(program.ProgramType == (stageName == "progVertex" ? 15 : 17), "2021 original SPI append requires SM4.0 vertex/pixel programs");
                    var validation = D3D11ProgramValidator.Validate(program.Dxbc);
                    RequireProgram(validation.RejectionKind, "2021 original DXBC: " + string.Join("; ", validation.Diagnostics));
                    // The validator proves the directory and single shader section.
                    // Also tie that section's stage/model to this player record.
                    for (var i = 0; i < BitConverter.ToInt32(program.Dxbc, 28); i++)
                    {
                        var offset = BitConverter.ToInt32(program.Dxbc, 32 + 4 * i);
                        var tag = BitConverter.ToUInt32(program.Dxbc, offset);
                        if (tag == 0x52444853 || tag == 0x58454853)
                            RequireValid(BitConverter.ToUInt32(program.Dxbc, offset + 8) == (stageName == "progVertex" ? 0x10040u : 0x40u),
                                "2021 player metadata/DXBC stage or model mismatch");
                    }
                }
                return stage.Single(v => inspection.Programs[v.ProgramIndex].Keywords.Contains(Spi));
            }
            var vertex = Select("progVertex"); var pixel = Select("progFragment");
            var sourceParameters = inspection.Parameters[vertex.ParameterIndex];
            var layout = Unity2021ConstantBufferLayout.Read(sourceParameters, vertex.CommonParameters, names);
            var plan = VertexPlan(sourceParameters, vertex.CommonParameters, layout, Name);
            var pixelPlan = PixelPlan(inspection.Parameters[pixel.ParameterIndex], pixel.CommonParameters, names, form, Name, out var nativeTime);
            var originalPixel = inspection.Programs[pixel.ProgramIndex].Dxbc;
            // No stereo edits are requested. Use the metadata-bound checker for
            // every declaration and read, then discard its byte-identical result.
            var checkedPixel = D3D11ProgramRetargeter.Convert(originalPixel, pixelPlan);
            RequireProgram(checkedPixel.RejectionKind, "2021 original SPI pixel DXBC: " + string.Join("; ", checkedPixel.Diagnostics));
            RequirePreserved(checkedPixel.Program.SequenceEqual(originalPixel), "2021 material-only pixel validation changed the original program");
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(p => Text(p, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(p => Text(p, "second")).ToArray();
            RequireValid(modes.Length <= 1, "Duplicate 2021 pass LightMode");
            var mode = modes.SingleOrDefault() ?? "";
            Require(new[] { "", "FORWARDBASE", "SRPDEFAULTUNLIT", "UNIVERSALFORWARD", "UNIVERSALFORWARDONLY" }.Contains(mode.ToUpperInvariant()),
                "2021 original SPI append excludes lighting and shadow pass routing");

            var envelope = inspection.Programs[vertex.ProgramIndex].Clone();
            bool staticStereoCamera = plan.StereoRows.Any(r => r.SourceRow == 64)
                && !Enumerable.Range(0, BitConverter.ToInt32(envelope.Dxbc, 28))
                    .Any(i => BitConverter.ToUInt32(envelope.Dxbc, BitConverter.ToInt32(envelope.Dxbc, 32 + 4 * i)) == 0x30494653);
            var converted = staticStereoCamera
                ? D3D11MonoToSpiRetargeter.ConvertStaticStereoCamera(envelope.Dxbc, originalPixel,
                    new MonoToSpiStaticStereoCameraVertexPlan(plan.Buffers.Select(b => new ConstantBufferSlot(b.Register, b.Rows,
                        Enumerable.Range(0, b.Rows).Select(row => b.Register == plan.StereoBuffer
                            ? row >= 24 && row < 28 ? 15 : row == 64 ? 7 : 0
                            : row < 4 ? 15 : row < 7 ? 7 : 0)))), pixelPlan)
                : D3D11OriginalSpiRetargeter.Convert(envelope.Dxbc, plan);
            RequireProgram(converted.RejectionKind, "2021 original SPI vertex DXBC: " + string.Join("; ", converted.Diagnostics));
            RequireValid(converted.Report.VersionToken == 0x10040, "2021 vertex metadata/DXBC model mismatch");
            // Both CB slots and their declaration count stay fixed. Preserve the
            // complete original DXDataHeader (including its opaque v2 extension).
            envelope.Dxbc = converted.Program;
            var parameters = Unity2021Parameters.Parse(inspection.Entries[vertex.ParameterIndex]);
            var stereo = parameters.Groups.Single(g => g.Name == SourceBuffer);
            stereo.Name = TargetBuffer; stereo.Size = 1056;
            stereo.Parameters.Single(p => p.Name == "unity_StereoMatrixVP").Offset = 512;
            parameters.Bindings.Single(b => b.Name == SourceBuffer).Name = TargetBuffer;
            var parameterBytes = parameters.Encode();
            Unity2021Parameters.Parse(parameterBytes);

            var output = new List<byte[]>(inspection.Entries);
            RequireLimit(output.Count + 3 <= UnityProgramTable.MaximumOutputProgramCount, "2021 SPI append exceeds the output table limit");
            var parameterIndex = output.Count; output.Add(parameterBytes);
            var markerIndex = inspection.KeywordNames.Length;
            AppendVariant(pass, vertex, envelope, parameterIndex, markerIndex, output);
            // Pixel code, channels, prologue and parameter reference are unchanged.
            AppendVariant(pass, pixel, inspection.Programs[pixel.ProgramIndex].Clone(), pixel.ParameterIndex, markerIndex, output);
            var keywordsArray = Array(Field(form, "m_KeywordNames")); var keyword = keywordsArray.Children[0].Clone(); keyword.AsString = Marker;
            ReplaceArray(keywordsArray, keywordsArray.Children.Concat(new[] { keyword }).ToList());
            var flagField = Field(form, "m_KeywordFlags"); var flags = flagField.TemplateField.IsArray ? flagField : Field(flagField, "Array");
            if (flags.Value.ValueType == AssetValueType.ByteArray) flags.AsByteArray = inspection.KeywordFlags.Concat(new byte[] { 1 }).ToArray();
            else AppendNumber(Array(flagField), 1);
            AppendNumber(Array(Field(pass, "m_SerializedKeywordStateMask")), markerIndex);
            var blob = UnityProgramTable.Encode(output, 12);
            Field(Field(tree, "compressedBlob"), "Array").AsByteArray = blob.Compressed;
            foreach (var value in new[] { Tuple.Create("offsets", 0L), Tuple.Create("compressedLengths", (long)blob.Compressed.Length), Tuple.Create("decompressedLengths", (long)blob.DecompressedLength) })
                SetSingleNumber(Array(Array(Field(tree, value.Item1)).Children[0]), value.Item2);
            var requirements = new List<ShaderRuntimeRequirement>
            {
                new ShaderRuntimeRequirement("Unity2021OriginalSpiNativeBinding", TargetBuffer,
                    "Unverified Unity2021 stored-program selection and common/variant native binding. Select only the appended STEREO_INSTANCING_ON + local ASSET_PIPELINE_COMPATIBILITY pair, prove native 1056-byte UnityStereoViewBuffer delivery at vertex cb"
                    + plan.StereoBuffer + " with unity_StereoMatrixVP[2] at byte 512, retain the original shared UnityPerDraw and material/texture bindings, and "
                    + (staticStereoCamera ? "prove newly added instance parity/layer delivery with paired-eye dispatch and D3D11 OPTIONS3 support" : "prove original instance parity/layer delivery")
                    + " on the pinned target. Original metadata, requirements, common blocks and all old table entries are immutable. No compatibility MONO alias is supplied; do not enable the marker for MONO. Reject runtime registration until these obligations are fulfilled. Offline append/compiler checks do not fulfill them.", 0, 0),
                new ShaderRuntimeRequirement("MaterialKeyword", Marker,
                    "Local keyword for the added SPI-only pair. Enable only on consumer-owned material copies after Unity2021OriginalSpiNativeBinding is fulfilled; original MONO/SPI programs remain unmarked.")
            };
            if (plan.StereoRows.Any(r => r.SourceRow == 64)) requirements.Add(new ShaderRuntimeRequirement("Unity2021OriginalSpiCamera", "OriginalStereoCameraPosition",
                "UNFULFILLED original 2021.3.16f1 per-eye Float32 camera-position xyz at UnityStereoGlobals byte1024/1040, retained at those offsets in UnityStereoViewBuffer. Preserve each original camera value, eye/instance parity and draw lifetime, both complete original object matrices in UnityPerDraw/176, their normal-space convention and all unread words. "
                + (staticStereoCamera ? "The original static first-eye VP/camera reads gain per-eye indexing and fresh instance/layer output only in the appended variant; all source arithmetic remains unchanged. Prove paired-eye dispatch and D3D11 OPTIONS3 vertex layer-output support before drawing. "
                    : "The original relative camera reads and arithmetic remain unchanged. ")
                + "No camera or object-matrix producer, defaults, material/native override substitution or runtime admission is supplied.", 0, 0));
            if (nativeTime) requirements.Add(new ShaderRuntimeRequirement("Unity2021OriginalSpiNativeTime", "OriginalPartialCameraTime",
                "UNFULFILLED original 2021.3.16f1 fragment UnityPerCamera time values and partial constant-buffer composition. Preserve the original common144-byte descriptor, variant-owned128-byte group, bindings and all original parameter bytes; their shared Float32 _Time vec4 at byte0 and original time-scale/pause/frame/lifetime conventions remain unchanged. Retain all128 original variant words and every declared common field. _Time is not authored material data and must not be replaced by a host clock, defaults, padding zeros or a new provider. The added fragment shares its exact original parameter entry and DXBC. Native source-equivalent delivery and runtime admission remain unfulfilled.", 0, 0));
            if (mode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)) requirements.Add(new ShaderRuntimeRequirement("PassRouting", mode,
                "Schedule the preserved original ForwardBase pass explicitly.", 0, 0));
            if (checkedPixel.Report.WritesFragmentDepth)
                requirements.Add(new ShaderRuntimeRequirement("FragmentDepthOutput", "SV_Depth",
                    "Unfulfilled depth-target and scheduling obligation: preserve this original pass's depth convention, depth/stencil attachment (including the correct SPI eye slice), viewport depth range, comparison/write state, draw conditions and timing. The original scalar depth writes, arithmetic and discard/control paths are retained; do not replace them with interpolated position depth or a color-only draw. No native depth-target service or runtime admission is supplied.", 0, 0));
            return new ShaderRewrite { OriginalPrograms = inspection.Entries, OutputPrograms = output,
                Report = new ShaderConversionReport(Text(form, "m_Name"), inspection.Programs.Count, inspection.Programs.Count + 2,
                    new List<ConversionReport>().AsReadOnly(), new List<StageConversionReport> { converted.Report }.AsReadOnly(),
                    runtimeRequirements: requirements.AsReadOnly()) };
        }

        private static ProgramRetargetingPlan VertexPlan(Unity2021Parameters parameters, AssetTypeValueField common,
            Unity2021ConstantBufferLayout layout, Func<AssetTypeValueField, string> name)
        {
            NoLoose(parameters, common);
            Require(Items(common, "m_TextureParams").Count == 0 && Items(common, "m_Samplers").Count == 0,
                "2021 original SPI vertex excludes resources");
            Require(parameters.Groups.Count == 3 && layout.Buffers.Count == 2, "2021 original SPI vertex requires two matrix buffers");
            var shared = Items(common, "m_ConstantBuffers");
            Require(shared.Count == 1 && name(shared[0]) == "UnityPerDraw", "Stereo group must not occur in 2021 common metadata");
            var stereo = parameters.Groups.SingleOrDefault(g => g.Name == SourceBuffer);
            var draw = parameters.Groups.SingleOrDefault(g => g.Name == "UnityPerDraw");
            bool camera = stereo != null && stereo.Parameters.Count == 2;
            Require(stereo != null && stereo.Size == 1088 && stereo.Structures.Count == 0 && (stereo.Parameters.Count == 1 || camera)
                && draw != null && draw.Parameters.Count == 0 && draw.Structures.Count == 0,
                "2021 original SPI stereo bank must be wholly variant-owned");
            Require(parameters.Bindings.Count == (camera ? 2 : 1)
                && parameters.Bindings.All(b => b.Kind == 1 && b.Extra == 0)
                && parameters.Bindings.Select(b => b.Name).SequenceEqual(camera ? new[] { "UnityPerDraw", SourceBuffer } : new[] { SourceBuffer }),
                "2021 original SPI vertex requires its measured variant-owned matrix bindings");
            Matrix(stereo.Parameters[camera ? 1 : 0], "unity_StereoMatrixVP", 384, 2);
            if (camera)
            {
                var position = stereo.Parameters[0];
                Require(position.Name == "unity_StereoWorldSpaceCameraPos" && position.Type == 0 && position.Rows == 1
                    && position.Columns == 3 && position.Matrix == 0 && position.ArraySize == 2 && position.Offset == 1024,
                    "Unqualified 2021 original SPI camera-position bank");
            }
            var composedDraw = layout.Buffers.Single(g => g.Name == "UnityPerDraw");
            Require((camera ? composedDraw.Size == 176 : composedDraw.Size == 160 || composedDraw.Size == 176)
                && composedDraw.Parameters.Count == (camera ? 2 : 1), "2021 original SPI append requires its measured shared object matrices");
            Matrix(composedDraw.Parameters[0], "unity_ObjectToWorld", 0, 0);
            if (camera) Matrix(composedDraw.Parameters[1], "unity_WorldToObject", 64, 0);
            var buffers = layout.Buffers.Select(g => new ConstantBufferSlot(layout.Slots[g.Name], g.Size / 16,
                Enumerable.Range(0, g.Size / 16).Select(row => g.Name == SourceBuffer ? row >= 24 && row < 32 ? 15
                    : camera && row >= 64 && row < 66 ? 7 : 0 : row < (camera ? 8 : 4) ? 15 : 0))).ToArray();
            return new ProgramRetargetingPlan(1, buffers, new TextureSlot[0], new int[0], new BufferScalarLocation[0],
                layout.Slots[SourceBuffer], camera ? new[] { new StereoRowMapping(24, 8, 32), new StereoRowMapping(64, 2, 64) }
                    : new[] { new StereoRowMapping(24, 8, 32) }, stereoInstancing: true);
        }

        private static void Matrix(Unity2021Parameters.Parameter p, string name, int offset, int array)
            => Require(p.Name == name && p.Type == 0 && p.Matrix == 1 && p.Rows == 4 && p.Columns == 4 && p.ArraySize == array && p.Offset == offset,
                "Unsupported 2021 original SPI matrix semantic/layout: " + p.Name);

        private static void NoLoose(Unity2021Parameters parameters, AssetTypeValueField common)
        {
            Require(parameters.Groups[0].Parameters.Count == 0 && parameters.Groups.All(g => g.Structures.Count == 0),
                "2021 original SPI append excludes loose or structured parameters");
            foreach (var kind in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams" })
                Require(Items(common, kind).Count == 0, "2021 original SPI append excludes " + kind);
        }

        private static ProgramRetargetingPlan PixelPlan(Unity2021Parameters parameters, AssetTypeValueField common,
            IReadOnlyDictionary<long, string> names, AssetTypeValueField form, Func<AssetTypeValueField, string> name, out bool nativeTime)
        {
            nativeTime = Items(common, "m_ConstantBuffers").Any(b => name(b) == "UnityPerCamera");
            var layoutCommon = common;
            if (nativeTime)
            {
                var camera = Items(common, "m_ConstantBuffers").Where(b => name(b) == "UnityPerCamera").ToArray();
                var source = parameters.Groups.Where(g => g.Name == "UnityPerCamera").ToArray();
                Require(camera.Length == 1 && source.Length == 1 && Number(camera[0], "m_Size") == 144
                    && Field(camera[0], "m_IsPartialCB").AsBool && source[0].Size == 128 && source[0].Parameters.Count == 0
                    && source[0].Structures.Count == 0 && Items(camera[0], "m_MatrixParams").Count == 0
                    && Items(camera[0], "m_StructParams").Count == 0, "Unqualified 2021 original SPI partial camera group");
                var fields = Items(camera[0], "m_VectorParams");
                Require(fields.Count == 1 && name(fields[0]) == "_Time" && Number(fields[0], "m_Index") == 0
                    && Number(fields[0], "m_Type") == 0 && Number(fields[0], "m_Dim") == 4 && Number(fields[0], "m_ArraySize") == 0,
                    "Unqualified 2021 original SPI partial camera time field");
                Require(!Items(Field(form, "m_PropInfo"), "m_Props").Any(p => Text(p, "m_Name") == "_Time"),
                    "Original 2021 native time cannot be material-owned");
                // This isolated read model uses the stored variant size. Neither
                // the common descriptor nor the original parameter entry is edited.
                layoutCommon = common.Clone();
                SetNumber(Field(Items(layoutCommon, "m_ConstantBuffers").Single(b => name(b) == "UnityPerCamera"), "m_Size"), 128);
            }
            // Check composed ranges before the bounded feature predicates, so a
            // known shared/variant overlap is fatal rather than an opaque skip.
            var layout = Unity2021ConstantBufferLayout.Read(parameters, layoutCommon, names);
            NoLoose(parameters, common);
            Require(parameters.Bindings.Count == 0 && parameters.Groups.Skip(1).All(g => g.Parameters.Count == 0)
                && Items(common, "m_Samplers").Count == 0, "2021 SPI pixel parameters must be wholly shared material bindings");
            var props = Items(Field(form, "m_PropInfo"), "m_Props");
            var properties = ShaderMaterialProperties.ReadOriginal(props, "2021.3.16f1");
            Require(layout.Buffers.Count == (nativeTime ? 2 : 1) && layout.Buffers[0].Name == "$Globals"
                && (!nativeTime || layout.Buffers[1].Name == "UnityPerCamera"), "2021 SPI pixel requires its measured material/native group cohort");
            var buffer = layout.Buffers[0]; var masks = new int[buffer.Size / 16];
            foreach (var p in buffer.Parameters)
            {
                var material = properties.TryGetValue(p.Name, out var prop) && ((Number(prop, "m_Type") == 0 || Number(prop, "m_Type") == 1) && p.Columns == 4
                    || nativeTime && p.Name == "_TexOffset" && Number(prop, "m_Type") == 1 && p.Columns == 2
                    || (Number(prop, "m_Type") == 2 || Number(prop, "m_Type") == 3) && p.Columns == 1);
                var scale = p.Name.EndsWith("_ST", StringComparison.Ordinal) && p.Columns == 4
                    && properties.TryGetValue(p.Name.Substring(0, p.Name.Length - 3), out var texture) && Number(texture, "m_Type") == 4;
                Require((material || scale) && p.Type == 0 && p.Matrix == 0 && p.ArraySize == 0, "Unsupported 2021 SPI non-material pixel field: " + p.Name);
                var mask = ((1 << p.Columns) - 1) << (p.Offset % 16 / 4);
                RequireValid((masks[p.Offset / 16] & mask) == 0, "Overlapping 2021 material fields"); masks[p.Offset / 16] |= mask;
            }
            var textures = Items(common, "m_TextureParams");
            var textureSlots = new List<TextureSlot>(); var samplerSlots = new HashSet<int>();
            RequireValid(textures.Select(t => Number(t, "m_Index")).Distinct().Count() == textures.Count
                && textures.Select(name).Distinct(StringComparer.Ordinal).Count() == textures.Count, "Duplicate 2021 texture bindings");
            foreach (var t in textures)
            {
                Require(properties.TryGetValue(name(t), out var prop) && Number(prop, "m_Type") == 4 && Number(Field(prop, "m_DefTexture"), "m_TexDim") == 2
                    && Number(t, "m_Dim") == 2 && !Field(t, "m_MultiSampled").AsBool, "2021 SPI pixel requires material Texture2D bindings");
                RequireValid(Number(t, "m_Index") >= 0 && Number(t, "m_Index") < 128 && Number(t, "m_SamplerIndex") >= -1 && Number(t, "m_SamplerIndex") < 16,
                    "Invalid 2021 texture/sampler slot");
                textureSlots.Add(new TextureSlot((int)Number(t, "m_Index"), 3));
                var sampler = (int)Number(t, "m_SamplerIndex"); if (sampler >= 0) samplerSlots.Add(sampler);
            }
            return new ProgramRetargetingPlan(0,
                nativeTime ? new[] { new ConstantBufferSlot(layout.Slots[buffer.Name], buffer.Size / 16, masks),
                    new ConstantBufferSlot(layout.Slots["UnityPerCamera"], 8, Enumerable.Range(0, 8).Select(r => r == 0 ? 15 : 0)) }
                    : new[] { new ConstantBufferSlot(layout.Slots[buffer.Name], buffer.Size / 16, masks) },
                textureSlots, samplerSlots, new BufferScalarLocation[0], null, new StereoRowMapping[0], stereoInstancing: false);
        }

        private static void AppendVariant(AssetTypeValueField pass, Unity2021PlayerVariant source, UnityProgram envelope,
            int parameterIndex, int marker, List<byte[]> output)
        {
            envelope.Keywords = envelope.Keywords.Concat(new[] { Marker }).ToArray();
            var record = source.Record.Clone(); SetNumber(Field(record, "m_BlobIndex"), output.Count);
            AppendNumber(Array(Field(record, "m_KeywordIndices")), marker);
            var stage = Field(pass, source.StageName); var records = Array(Items(stage, "m_PlayerSubPrograms")[source.Bucket]);
            ReplaceArray(records, records.Children.Concat(new[] { record }).ToList());
            AppendNumber(Array(Items(stage, "m_ParameterBlobIndices")[source.Bucket]), parameterIndex);
            output.Add(envelope.Encode());
        }

        private static void AppendNumber(AssetTypeValueField array, long value)
        {
            RequireValid(array.Children.Count > 0, "Cannot infer 2021 append element schema");
            var item = array.Children[0].Clone(); SetNumber(item, value);
            ReplaceArray(array, array.Children.Concat(new[] { item }).ToList());
        }
    }
}
