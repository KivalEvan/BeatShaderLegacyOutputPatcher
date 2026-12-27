using System.Collections.Generic;

namespace ShaderConversion.Core
{
    /// <summary>Distinguishes unsupported program features from failed safety checks.</summary>
    public enum ProgramRejectionKind
    {
        /// <summary>No rejection.</summary>
        None,
        /// <summary>A feature or layout has no verified conversion rule.</summary>
        Unsupported,
        /// <summary>A known-format structure is malformed or inconsistent.</summary>
        InvalidData,
        /// <summary>A converter resource budget was exceeded.</summary>
        ResourceLimit
    }

    /// <summary>The outcome of one bounded conversion; rejection never returns the source as a successful result.</summary>
    /// <remarks>The program and diagnostic arrays belong to the caller. The report is read-only. Concurrent calls have no shared mutable state.</remarks>
    public sealed class ConversionResult
    {
        internal ConversionResult(byte[] program, ConversionReport report, string[] diagnostics,
            ProgramRejectionKind rejectionKind = ProgramRejectionKind.Unsupported)
        {
            Program = program;
            Report = report;
            Diagnostics = diagnostics;
            RejectionKind = program != null ? ProgramRejectionKind.None : rejectionKind;
        }

        /// <summary>True only when the conversion completed, including checksum validation and serialization.</summary>
        public bool Success => Program != null;
        /// <summary>A new, caller-owned DXBC container, or null on rejection. Never aliases the supplied source.</summary>
        public byte[] Program { get; }
        /// <summary>Caller-owned diagnostics. Empty on success; explains the first unsupported or malformed condition on rejection.</summary>
        public string[] Diagnostics { get; }
        /// <summary>Typed rejection category, or None on success. Diagnostic text is not a machine-readable category.</summary>
        public ProgramRejectionKind RejectionKind { get; }
        /// <summary>Read-only structural evidence on success, or null on rejection. Not evidence of Unity or device compatibility.</summary>
        public ConversionReport Report { get; }
    }

    /// <summary>Deterministic evidence and binding requirements for a successful token conversion.</summary>
    /// <remarks>Instruction offsets/counts include declarations, as in the verified prototype. Offsets are DWORD indices in the original SHDR chunk.</remarks>
    public sealed class ConversionReport
    {
        internal ConversionReport() { }

        /// <summary>Original shader profile.</summary>
        public string ShaderModelBefore => "vs_4_0";
        /// <summary>Retained shader profile; no recompilation or model upgrade is performed.</summary>
        public string ShaderModelAfter => "vs_4_0";
        /// <summary>Original SM4 version token.</summary>
        public uint VersionTokenBefore => 0x00010040;
        /// <summary>Unchanged SM4 version token.</summary>
        public uint VersionTokenAfter => 0x00010040;
        /// <summary>Original SHDR length in DWORDs, including its two-word header.</summary>
        public int TokenCountBefore { get; internal set; }
        /// <summary>Patched SHDR length in DWORDs, including its two-word header.</summary>
        public int TokenCountAfter { get; internal set; }
        /// <summary>New SV_InstanceID input register.</summary>
        public int InputRegister { get; internal set; }
        /// <summary>New SV_RenderTargetArrayIndex output register.</summary>
        public int OutputRegister { get; internal set; }
        /// <summary>New temporary holding SV_InstanceID &amp; 1.</summary>
        public int EyeTemporaryRegister { get; internal set; }
        /// <summary>Structurally inferred original eye cbuffer slot. The bundle adapter must verify this against binding metadata.</summary>
        public int EyeBufferRegister { get; internal set; }
        /// <summary>True: the original, now-unused eye cbuffer declaration is retained.</summary>
        public bool EyeBufferDeclarationRetained => true;
        /// <summary>Structurally inferred stereo cbuffer slot. The bundle adapter must verify and relocate its binding metadata.</summary>
        public int StereoBufferRegister { get; internal set; }
        /// <summary>Original VP bank rows, sorted in ascending order.</summary>
        public IReadOnlyList<int> ViewProjectionRowsBefore { get; internal set; }
        /// <summary>Target VP bank rows, sorted in ascending order.</summary>
        public IReadOnlyList<int> ViewProjectionRowsAfter { get; internal set; }
        /// <summary>Original declared stereo-buffer length in float4 vectors.</summary>
        public int StereoBufferVectorsBefore { get; internal set; }
        /// <summary>Target declared stereo-buffer length in float4 vectors.</summary>
        public int StereoBufferVectorsAfter { get; internal set; }
        /// <summary>Original feature flags; only zero is accepted.</summary>
        public ulong ShaderFeatureFlagsBefore => 0;
        /// <summary>Patched SFI0 flags requiring vertex-stage render-target array indexing.</summary>
        public ulong ShaderFeatureFlagsAfter => 0x2000;
        /// <summary>DWORD offsets of changed original instructions, in original program order.</summary>
        public IReadOnlyList<int> ChangedOriginalInstructionOffsets { get; internal set; }
        /// <summary>Number of byte-identical original instructions retained, including declarations and ret.</summary>
        public int UnchangedOriginalInstructionCount { get; internal set; }
        /// <summary>Four inserted instructions: two declarations, eye AND, and eye output MOV.</summary>
        public int InsertedInstructionCount => 4;
        /// <summary>Identifies the managed serializer independently of any native verification library.</summary>
        public string SerializerVersion => "ShaderConversion.Core managed DXBC 1";
        /// <summary>Required Windows D3D11 feature-query capability; the caller must check the actual device.</summary>
        public string RequiredD3D11Capability => "D3D11_OPTIONS3.VPAndRTArrayIndexFromAnyShaderFeedingRasterizer";
        /// <summary>Always false: this library performs no device or Unity runtime validation.</summary>
        public bool RuntimeDeviceVerified => false;
        /// <summary>True when the guarded camera lookup and its arithmetic were retained with an instance-derived eye selector.</summary>
        public bool StereoCameraPositionPreserved { get; internal set; }
        /// <summary>Original DWORD offset of the rewritten camera eye MOV, or null when no camera rule was needed.</summary>
        public int? CameraEyeInstructionOffset { get; internal set; }
    }
}
