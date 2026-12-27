using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;

namespace ShaderConversion
{
    /// <summary>Validated original-MONO metadata and executable facts. Only the backend creates this descriptor; no native object or admission decision is stored.</summary>
    public sealed class MonoToSpiDescriptor
    {
        internal MonoToSpiDescriptor(string version, IEnumerable<MonoToSpiVariant> variants, MonoToSpiPassState pass, bool nativeTextureSprite = false)
        { SourceVersion = version; Variants = Array.AsReadOnly(variants.ToArray()); Pass = pass; NativeTextureSprite = nativeTextureSprite; }
        /// <summary>Exact source serialized-file Unity version. The current rule validates the 2019.3 schema.</summary>
        public string SourceVersion { get; }
        /// <summary>True: the rule validated original MONO-only metadata without instancing/stereo markers.</summary>
        public bool OriginalMonoOnly => true;
        /// <summary>Original selectors and validated layouts for every added stage, in vertex then fragment order.</summary>
        public IReadOnlyList<MonoToSpiVariant> Variants { get; }
        /// <summary>Original single-pass state, before optional URP tag insertion.</summary>
        public MonoToSpiPassState Pass { get; }
        internal bool NativeTextureSprite { get; }
    }

    /// <summary>One validated source stage selector and its added SPI program contract. Registers are slot indices; sizes and offsets are bytes unless marked otherwise.</summary>
    public sealed class MonoToSpiVariant
    {
        internal MonoToSpiVariant(bool vertex, uint model, int tier, IEnumerable<string> global, IEnumerable<string> local,
            int objectSlot, int objectBytes, int frameSlot, bool discard, MonoToSpiVertexInputs vertexInputs = null, bool materialOnlyFragment = true, bool fragmentProgramUnchanged = true)
        {
            Vertex = vertex; VersionToken = model; HardwareTier = tier;
            GlobalKeywords = Array.AsReadOnly(global.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            LocalKeywords = Array.AsReadOnly(local.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            ObjectToWorldSlot = objectSlot; ObjectBufferBytes = objectBytes; ViewProjectionSlot = frameSlot; UsesFragmentDiscard = discard;
            VertexInputs = vertexInputs;
            MaterialOnlyFragment = !vertex && materialOnlyFragment;
            FragmentProgramUnchanged = !vertex && fragmentProgramUnchanged;
        }
        /// <summary>True for VS; false for PS.</summary>
        public bool Vertex { get; }
        /// <summary>Validated original and output DXBC model token, including stage.</summary>
        public uint VersionToken { get; }
        /// <summary>Serialized hardware-tier selector, 0 through 3.</summary>
        public int HardwareTier { get; }
        /// <summary>Copied, sorted original global feature selector, excluding newly added keywords.</summary>
        public IReadOnlyList<string> GlobalKeywords { get; }
        /// <summary>Copied, sorted original local feature selector.</summary>
        public IReadOnlyList<string> LocalKeywords { get; }
        /// <summary>Validated static MOV/MUL/MAD/ADD object/VP matrix-pair reads for VS; false for PS. Additional particle V reads are reported by unfulfilled particle binding requirements.</summary>
        public bool StaticMatrixPair => Vertex;
        /// <summary>Original native UnityPerDraw register, or -1 for PS.</summary>
        public int ObjectToWorldSlot { get; }
        /// <summary>Original UnityPerDraw size, or 0 for PS.</summary>
        public int ObjectBufferBytes { get; }
        /// <summary>Object-to-world float4x4 byte offset (0); -1 for PS.</summary>
        public int ObjectMatrixOffset => Vertex ? 0 : -1;
        /// <summary>Repurposed UnityPerFrame/UnityStereoViewBuffer register, or -1 for PS.</summary>
        public int ViewProjectionSlot { get; }
        /// <summary>Original UnityPerFrame byte size (368); 0 for PS.</summary>
        public int SourceFrameBytes => Vertex ? 368 : 0;
        /// <summary>Original non-array VP float4x4 byte offset (272); -1 for PS.</summary>
        public int SourceViewProjectionOffset => Vertex ? 272 : -1;
        /// <summary>Target UnityStereoViewBuffer byte size (1056); 0 for PS.</summary>
        public int StereoBufferBytes => Vertex ? 1056 : 0;
        /// <summary>Target two-matrix VP array byte offset (512); -1 for PS.</summary>
        public int StereoViewProjectionOffset => Vertex ? 512 : -1;
        /// <summary>Target VP matrix count (2); 0 for PS.</summary>
        public int EyeCount => Vertex ? 2 : 0;
        /// <summary>True only for a validated fragment using material-owned parameters and authored Texture2D resources. False for vertices and qualified native-time or soft-particle fragments.</summary>
        /// <remarks>This source-derived fact does not fulfill native bindings. Native-time and soft-particle fragments report separate unfulfilled resource requirements.</remarks>
        public bool MaterialOnlyFragment { get; }
        /// <summary>True only when the entire original PS DXBC is byte-identical in its added SPI envelope. False for VS and the qualified soft-particle PS whose depth sample gains an eye slice.</summary>
        public bool FragmentProgramUnchanged { get; }
        /// <summary>Decoded original fragment discard fact; false for VS.</summary>
        public bool UsesFragmentDiscard { get; }
        /// <summary>Copied original VS signature/declaration/read and serialized channel facts; null for PS or unavailable/older input metadata. Not native qualification.</summary>
        public MonoToSpiVertexInputs VertexInputs { get; }
    }

    /// <summary>Original VS input facts. Channel codes remain serialized numeric values, not inferred Unity enum mappings.</summary>
    public sealed class MonoToSpiVertexInputs
    {
        internal MonoToSpiVertexInputs(IEnumerable<StageInput> inputs, int sourceMap, IEnumerable<MonoToSpiChannel> channels)
        { Inputs = Array.AsReadOnly(inputs.ToArray()); SourceMap = sourceMap; Channels = Array.AsReadOnly(channels.ToArray()); }
        /// <summary>Immutable original DXBC inputs, including signature-only unused elements, before generated instance-ID insertion.</summary>
        public IReadOnlyList<StageInput> Inputs { get; }
        /// <summary>Original signed 32-bit m_Channels.m_SourceMap, without reinterpretation.</summary>
        public int SourceMap { get; }
        /// <summary>Original signed-byte source/target channel pairs in serialized order.</summary>
        public IReadOnlyList<MonoToSpiChannel> Channels { get; }
    }

    /// <summary>One original serialized m_Channels pair; codes are not DXBC register indices.</summary>
    public sealed class MonoToSpiChannel
    {
        internal MonoToSpiChannel(sbyte source, sbyte target) { Source = source; Target = target; }
        /// <summary>Original serialized source code.</summary>
        public sbyte Source { get; }
        /// <summary>Original serialized target code.</summary>
        public sbyte Target { get; }
    }

    /// <summary>Copied original raster state. Named state properties are not treated as fixed numeric state.</summary>
    public sealed class MonoToSpiPassState
    {
        internal MonoToSpiPassState(string mode, bool lighting, bool separateBlend, int fogMode, IEnumerable<MonoToSpiStateValue> values)
        { LightMode = mode; Lighting = lighting; SeparateBlend = separateBlend; FogMode = fogMode; Values = Array.AsReadOnly(values.ToArray()); }
        /// <summary>Validated single executable subshader index.</summary>
        public int SubShaderIndex => 0;
        /// <summary>Validated single executable pass index, with no UsePass, capture, or procedural instancing.</summary>
        public int PassIndex => 0;
        /// <summary>Original authored LightMode, or empty.</summary>
        public string LightMode { get; }
        /// <summary>Original lighting state.</summary>
        public bool Lighting { get; }
        /// <summary>Original separate-render-target blending state.</summary>
        public bool SeparateBlend { get; }
        /// <summary>Original serialized fog mode.</summary>
        public int FogMode { get; }
        /// <summary>All eight render-target blend states plus depth, raster, alpha-to-mask and stencil state.</summary>
        public IReadOnlyList<MonoToSpiStateValue> Values { get; }
    }

    /// <summary>One serialized numeric raster-state field and its optional property binding.</summary>
    public sealed class MonoToSpiStateValue
    {
        internal MonoToSpiStateValue(string field, float value, string property) { Field = field; Value = value; Property = property; }
        /// <summary>Schema field path, not diagnostic prose.</summary>
        public string Field { get; }
        /// <summary>Original serialized value.</summary>
        public float Value { get; }
        /// <summary>Original property name, including the schema's noninitialized sentinel for fixed state.</summary>
        public string Property { get; }
    }
}
