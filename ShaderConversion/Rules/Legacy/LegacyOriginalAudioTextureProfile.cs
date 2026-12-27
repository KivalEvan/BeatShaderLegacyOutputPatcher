using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using D = ShaderConversion.Core.DxbcFormat;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // The retained compiled programs use an externally owned ordinary Float32
    // SRV through integer LD coordinates. No audio content/provider is inferred
    // from the resource name, and no sampler or eye-array conversion is added.
    internal sealed class LegacyOriginalAudioTextureProfile
    {
        internal const string Semantic = "_AudioTexture";
        private readonly int stage, slot;
        private readonly RuntimeNativeTexturePlan texture;
        private bool validated, queriesDimensions;
        private static readonly HashSet<string> NativeNames = new HashSet<string>(StringComparer.Ordinal)
            { Semantic, Semantic + "_ST", Semantic + "_TexelSize" };

        private LegacyOriginalAudioTextureProfile(string version, int sourceStage, int sourceSlot)
        {
            stage = sourceStage; slot = sourceSlot;
            texture = new RuntimeNativeTexturePlan(Semantic, 2,
                "UNFULFILLED exact original Unity " + version + " externally owned " + Semantic + " Float32 Texture2D SRV at t"
                + slot.ToString(CultureInfo.InvariantCulture) + ". Preserve the original non-MS ordinary view, all four returned Float32 words, content/encoding, dimensions, mip allocation and contents, integer XY texel coordinates and W mip index, origin/orientation, native binding/renderer/global override precedence, ownership, update ordering, synchronization and lifetime. Retain the source direct LD instructions and every source integer coordinate word unchanged, including Immediate32 literals; no coordinate normalization, rescaling, range inference, filtering, eye-array view or sampler is introduced. "
                + "Preserve original source-eye correspondence and original material/pass/draw scheduling. The required original resource/content/layout/mip and update producer is not supplied. No audio generator, host texture, default image, guessed resource meaning, provider service or runtime admission is supplied; a generic native-resource provider or a matching name/dimension cannot fulfill this conditional original-source contract.");
        }

        internal RuntimeNativeTexturePlan Texture
        {
            get { Require(validated, "Original audio texture lacks its complete compiled resource/read proof"); return texture; }
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("OriginalAudioTextureResource", Semantic, Texture.RequiredValue
                + (queriesDimensions ? " Preserve every original RESINFO dimensions/mip query, return representation, scalar mip source and resource swizzle unchanged; original view extents, mip availability and query results remain producer obligations. " : "")
                + " Preserve every original program, stage record, selector, native group and unread word, property/default/renderer override, dependency, fallback, capability flag, capture and pass state. This resource contract fulfills no independent capture/lighting/draw producer, object instancing or renderer service; runtime registration remains rejected until every obligation is fulfilled.", subshader, pass);

        internal static LegacyOriginalAudioTextureProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            if ((version != "2019.3.2f1" && version != "2019.3.15f1") || (stage != 0 && stage != 1)) return null;
            var textures = Items(record, "m_TextureParams");
            var native = textures.Where(t => name(Number(t, "m_NameIndex")) == Semantic).ToArray();
            if (native.Length == 0) return null;
            RequireValid(native.Length == 1 && textures.Select(t => Number(t, "m_Index")).Distinct().Count() == textures.Count
                && textures.Select(t => name(Number(t, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == textures.Count,
                "Duplicate original audio texture declaration/binding");
            Require(Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17)
                && !cubemap && Number(record, "m_ShaderHardwareTier") == 3 && Number(pass, "m_Type") == 0
                && Number(pass, "m_ProgramMask") == 6 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && !Field(pass, "m_HasProceduralInstancingVariant").AsBool && Items(record, "m_Samplers").Count == 0,
                "Unqualified original audio texture stage/pass/capability");
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second").ToUpperInvariant()).ToArray();
            RequireValid(modes.Length <= 1, "Duplicate original audio texture pass mode");
            var global = Items(record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            var local = Items(record, "m_LocalKeywordIndices").Select(k => name(Number(k))).ToArray();
            RequireValid(global.Concat(local).Distinct(StringComparer.Ordinal).Count() == global.Length + local.Length,
                "Duplicate original audio texture selector");
            Require(global.Contains("UNITY_SINGLE_PASS_STEREO") == stereo && !local.Contains("UNITY_SINGLE_PASS_STEREO"),
                "Original audio texture stereo selector/record differs");
            var view = native[0]; int slot = checked((int)Number(view, "m_Index"));
            Require(slot >= 0 && slot < 128 && Number(view, "m_Dim") == 2 && Number(view, "m_SamplerIndex") == -1
                && !Field(view, "m_MultiSampled").AsBool, "Original audio texture requires its native non-MS unsampled Texture2D metadata");
            Require(!properties.Keys.Any(NativeNames.Contains), "Original audio texture or its companions cannot be authored material values");
            foreach (var buffer in Items(record, "m_ConstantBuffers"))
                foreach (string fields in new[] { "m_VectorParams", "m_MatrixParams", "m_StructParams" })
                    Require(!Items(buffer, fields).Any(p => NativeNames.Contains(name(Number(p, "m_NameIndex")))),
                        "Original audio texture has an unqualified native transform/texel companion");
            return new LegacyOriginalAudioTextureProfile(version, stage, slot);
        }

        internal void ValidateProgram(byte[] originalDxbc)
        {
            validated = false; queriesDimensions = false;
            RequireValid(originalDxbc != null, "Missing original audio texture program");
            var validation = D3D11ProgramValidator.Validate(originalDxbc);
            RequireProgram(validation.RejectionKind, "Original audio texture program: " + string.Join("; ", validation.Diagnostics));
            var sections = D.ParseContainer(originalDxbc);
            var shader = D.DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            Require(shader.Version == ((uint)stage << 16 | 0x40u), "Original audio texture requires its measured SM4 stage");
            var declarations = shader.Instructions.Where(i => i.Opcode == 88 && i.Operands.Length == 1
                && D.IsRegister(i.Operands[0], D.Resource, (uint)slot)).ToArray();
            Require(declarations.Length == 1 && declarations[0].Words.SequenceEqual(new[] { 0x4001858u, 0x107000u, (uint)slot, 0x5555u }),
                "Original audio texture declaration differs from its ordinary Float32 Texture2D SRV");
            int reads = 0;
            foreach (var instruction in shader.Instructions.Where(i => !D.IsDeclaration(i.Opcode)))
                foreach (var resource in instruction.Operands.SelectMany(o => o.Walk()).Where(o => o.Kind == D.Resource))
                {
                    Require(resource.Indices.Length == 1 && resource.Indices[0].Relative == null && resource.Words.Length == 2,
                        "Original audio texture proof requires direct static resource operands");
                    if (resource.Indices[0].Immediate != slot) continue;
                    var operands = instruction.Operands;
                    if (instruction.Opcode == D.ResInfo && operands.Length == 3 && ReferenceEquals(operands[2], resource))
                    {
                        // The shared decoder proves the direct resource, masked result, scalar mip and query representation.
                        queriesDimensions = true;
                        continue;
                    }
                    Require(instruction.Opcode == 45 && operands.Length == 3 && ReferenceEquals(operands[2], resource)
                        && resource.Words.SequenceEqual(new[] { 0x107e46u, (uint)slot })
                        && operands[0].Words.Length == 2 && operands[0].Words[0] == 0x1000f2u
                        && D.IsRegister(operands[0], D.Temp), "Original audio texture requires its exact direct LD Float4 result/resource operands");
                    var coordinate = operands[1];
                    bool temporary = coordinate.Words.Length == 2 && coordinate.Words[0] == 0x100e46u && D.IsRegister(coordinate, D.Temp);
                    bool literal = coordinate.Kind == D.Immediate32 && coordinate.Indices.Length == 0 && coordinate.Literals.Length == 4
                        && coordinate.Words.Length == 5 && coordinate.Words[0] == 0x4002u;
                    Require(temporary || literal, "Original audio texture requires unmodified direct temporary or four-word Immediate32 coordinates");
                    Require(instruction.Words[0] == (temporary ? 0x700002du : 0xa00002du)
                        && instruction.Words.Length == (temporary ? 7 : 10) && instruction.Suffix.Length == 0,
                        "Original audio LD has an unqualified extension, modifier or operand/index chain");
                    reads++;
                }
            Require(reads > 0, "Original audio texture metadata lacks its measured direct LD consumer");
            validated = true;
        }
    }
}
