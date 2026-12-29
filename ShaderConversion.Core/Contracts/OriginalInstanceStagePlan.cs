using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Closed measured read profiles for original two-element Unity instance arrays.</summary>
    public enum OriginalInstanceArrayProfile
    {
        /// <summary>Two 128-byte matrix elements; all object-to-world columns and three normal-transform columns are read.</summary>
        ObjectMatrices,
        /// <summary>The same matrix elements; only the four object-to-world columns are read.</summary>
        ObjectToWorld,
        /// <summary>Two 112-byte SH elements; B vectors and C.rgb are read.</summary>
        ShL2,
        /// <summary>Two 112-byte SH elements; all polynomial coefficients except C.w are read.</summary>
        Sh9,
        /// <summary>Two 112-byte SH elements; A vectors and original per-instance baked occlusion in C.w are read.</summary>
        ShL0L1Occlusion,
        /// <summary>Two 112-byte SH elements; only A vectors are read.</summary>
        ShL0L1,
        /// <summary>Two 16-byte lightmap-transform elements; all four components are read.</summary>
        LightmapTransform,
        /// <summary>Two 48-byte authored material elements; scalar controls, Color.rgb and four trailing controls are read.</summary>
        MaterialColorControls,
        /// <summary>Two 16-byte authored material elements; only the Float32 Glow scalar is read.</summary>
        MaterialGlow,
        /// <summary>Two 32-byte native SpriteRenderer elements; renderer Color.rgba and Flip.xy are read.</summary>
        SpriteRenderer,
        /// <summary>Two 128-byte matrix elements; all object-to-world columns and four normal-transform columns are read.</summary>
        ObjectMatricesFourNormalRows,
        /// <summary>Original fixed rows0..3 of element0; all 256 interleaved bytes remain owned by the original object producer.</summary>
        FixedFirstObjectToWorld,
        /// <summary>Two128-byte matrix elements; only WorldToObject xy in rows4..7 is read by the original fragment.</summary>
        WorldToObjectXYFourRows,
        /// <summary>The same original fragment array; only WorldToObject y in rows4..7 is read.</summary>
        WorldToObjectYFourRows,
        /// <summary>Two16-byte authored scalar elements; only the declared Float32 x field is read.</summary>
        AuthoredScalar,
        /// <summary>Two128-byte matrix elements; original fragment object-to-world rows0/1 read rgb only.</summary>
        ObjectToWorldTwoRowsRgb,
        /// <summary>Two112-byte SH elements; only the original per-instance baked occlusion SHC.w is read.</summary>
        ShOcclusion,
        /// <summary>Two144-byte matrix/LODFade elements; original vertex transforms read four object columns and three normal columns.</summary>
        ObjectMatricesLodFade,
        /// <summary>The same coupled original elements; vertex reads only object-to-world columns.</summary>
        ObjectToWorldLodFade,
        /// <summary>The same coupled original elements; fragment reads only LODFade.x in row8.</summary>
        LodFade,
        /// <summary>Two80-byte authored elements: two texture ST vectors, Color.rgb, four scalar controls and two trailing scalars.</summary>
        AuthoredTextureColorControls,
        /// <summary>Two32-byte authored elements: Color.rgba is read and the original texture ST vector remains unread.</summary>
        AuthoredColorTextureTransform,
        /// <summary>Two 32-byte authored elements: Color fields at offsets 0 and 16 read RGB; both alpha words remain untouched.</summary>
        AuthoredColorPair,
        /// <summary>Two elements whose Float32 member occupancy, original stride and exact compiled reads are derived from typed metadata.</summary>
        MetadataDerived
    }

    /// <summary>An exact original constant-buffer array and its closed or metadata-derived read profile, not a padding-zero layout.</summary>
    /// <remarks>Preserve every original bit, including unreported lanes and rows. Core requires exact declaration and read-mask agreement.</remarks>
    public sealed class OriginalInstanceArrayBinding
    {
        /// <summary>Creates one immutable binding from the closed layout set.</summary>
        /// <remarks>MetadataDerived requires D3D11OriginalInstanceMetadataContract.Describe and cannot be constructed from an enum alone.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">The register or profile is unsupported.</exception>
        public OriginalInstanceArrayBinding(int register, OriginalInstanceArrayProfile profile)
        {
            if (register < 0 || register >= 15 || !Enum.IsDefined(typeof(OriginalInstanceArrayProfile), profile)
                || profile == OriginalInstanceArrayProfile.MetadataDerived) throw new ArgumentOutOfRangeException();
            Register = register; Profile = profile;
            int[] masks;
            switch (profile)
            {
                case OriginalInstanceArrayProfile.ObjectMatrices: masks = new[] { 15, 15, 15, 15, 7, 7, 7, 0 }; DeclaredRows = 15; break;
                case OriginalInstanceArrayProfile.ObjectMatricesFourNormalRows: masks = new[] { 15, 15, 15, 15, 7, 7, 7, 7 }; DeclaredRows = 16; break;
                case OriginalInstanceArrayProfile.ObjectToWorld: masks = new[] { 15, 15, 15, 15, 0, 0, 0, 0 }; DeclaredRows = 12; break;
                case OriginalInstanceArrayProfile.FixedFirstObjectToWorld: masks = new[] { 15, 15, 15, 15, 0, 0, 0, 0 }; DeclaredRows = 4; break;
                case OriginalInstanceArrayProfile.WorldToObjectXYFourRows: masks = new[] { 0, 0, 0, 0, 3, 3, 3, 3 }; DeclaredRows = 16; break;
                case OriginalInstanceArrayProfile.WorldToObjectYFourRows: masks = new[] { 0, 0, 0, 0, 2, 2, 2, 2 }; DeclaredRows = 16; break;
                case OriginalInstanceArrayProfile.AuthoredScalar: masks = new[] { 1 }; DeclaredRows = 2; break;
                case OriginalInstanceArrayProfile.ObjectToWorldTwoRowsRgb: masks = new[] { 7, 7, 0, 0, 0, 0, 0, 0 }; DeclaredRows = 10; break;
                case OriginalInstanceArrayProfile.ObjectMatricesLodFade: masks = new[] { 15, 15, 15, 15, 7, 7, 7, 0, 0 }; DeclaredRows = 18; break;
                case OriginalInstanceArrayProfile.ObjectToWorldLodFade: masks = new[] { 15, 15, 15, 15, 0, 0, 0, 0, 0 }; DeclaredRows = 18; break;
                case OriginalInstanceArrayProfile.LodFade: masks = new[] { 0, 0, 0, 0, 0, 0, 0, 0, 1 }; DeclaredRows = 18; break;
                case OriginalInstanceArrayProfile.AuthoredTextureColorControls: masks = new[] { 15, 15, 7, 15, 3 }; DeclaredRows = 10; break;
                case OriginalInstanceArrayProfile.AuthoredColorTextureTransform: masks = new[] { 15, 0 }; DeclaredRows = 3; break;
                case OriginalInstanceArrayProfile.AuthoredColorPair: masks = new[] { 7, 7 }; DeclaredRows = 4; break;
                case OriginalInstanceArrayProfile.ShOcclusion: masks = new[] { 0, 0, 0, 0, 0, 0, 8 }; DeclaredRows = 14; break;
                case OriginalInstanceArrayProfile.ShL2: masks = new[] { 0, 0, 0, 15, 15, 15, 7 }; DeclaredRows = 14; break;
                case OriginalInstanceArrayProfile.Sh9: masks = new[] { 15, 15, 15, 15, 15, 15, 7 }; DeclaredRows = 14; break;
                case OriginalInstanceArrayProfile.ShL0L1Occlusion: masks = new[] { 15, 15, 15, 0, 0, 0, 8 }; DeclaredRows = 14; break;
                case OriginalInstanceArrayProfile.ShL0L1: masks = new[] { 15, 15, 15, 0, 0, 0, 0 }; DeclaredRows = 14; break;
                case OriginalInstanceArrayProfile.MaterialColorControls: masks = new[] { 7, 7, 15 }; DeclaredRows = 6; break;
                case OriginalInstanceArrayProfile.MaterialGlow: masks = new[] { 1 }; DeclaredRows = 2; break;
                case OriginalInstanceArrayProfile.SpriteRenderer: masks = new[] { 15, 3 }; DeclaredRows = 4; break;
                default: masks = new[] { 15 }; DeclaredRows = 2; break;
            }
            ElementStrideBytes = masks.Length * 16;
            ReadableMasks = Array.AsReadOnly(masks.Concat(profile == OriginalInstanceArrayProfile.FixedFirstObjectToWorld ? Enumerable.Repeat(0, masks.Length) : masks).ToArray());
        }
        internal OriginalInstanceArrayBinding(OriginalInstanceArrayMetadata metadata, int declaredRows, int[] observed, bool usesStaticIndices = false)
        {
            Register = metadata.Register; Profile = OriginalInstanceArrayProfile.MetadataDerived; Metadata = metadata;
            ElementStrideBytes = metadata.ElementStrideBytes; DeclaredRows = declaredRows;
            ReadableMasks = Array.AsReadOnly((int[])observed.Clone());
            UsesStaticIndices = usesStaticIndices;
        }
        /// <summary>Original typed member occupancy for a metadata-derived binding; null for existing closed profiles.</summary>
        /// <remarks>The descriptor grants no index, source ownership, native producer or draw proof.</remarks>
        public OriginalInstanceArrayMetadata Metadata { get; }
        /// <summary>True only for a descriptor-proved original fragment array whose every source address is static and whose optional instance carrier is unconsumed.</summary>
        /// <remarks>Retain the exact observed rows and complete original array bits. This grants no instance/base relation, producer or runtime admission.
        /// Json.NET omits the default false value through ShouldSerializeUsesStaticIndices; other serializers may expose the additive property.</remarks>
        public bool UsesStaticIndices { get; }
        /// <summary>Omits the additive static-address flag from existing Json.NET reports when absent.</summary>
        public bool ShouldSerializeUsesStaticIndices() => UsesStaticIndices;
        /// <summary>Original constant-buffer register.</summary>
        public int Register { get; }
        /// <summary>Exact observed layout and consumed fields.</summary>
        public OriginalInstanceArrayProfile Profile { get; }
        /// <summary>Original declared prefix, in sixteen-byte rows. It can be smaller than the metadata extent.</summary>
        public int DeclaredRows { get; }
        /// <summary>Two metadata elements, never a native count or flexible capacity.</summary>
        public int ElementCount => 2;
        /// <summary>Original interleaved element stride in bytes.</summary>
        public int ElementStrideBytes { get; }
        /// <summary>Original metadata extent in bytes, all of which must be preserved.</summary>
        public int ByteSize => ElementStrideBytes * ElementCount;
        /// <summary>Consumed lanes in original row order. Zero does not authorize zeroing stored bits.</summary>
        public IReadOnlyList<int> ReadableMasks { get; }
    }

    /// <summary>Conditional entry and stage contract for original scalar UInt32 instance carriers and two-element arrays.</summary>
    /// <remarks>Vertex input is original V in MONO and physical P=2*V+E in paired stereo. The unchanged flat fragment carrier is always V.
    /// A fixed-first-element vertex has no original instance/base input and keeps element0; its fresh SPI input supplies eye only.
    /// For indexed layouts preserve B in {0,1}; nonempty S,N require widened S+N-1 &lt;= 1-B. Zero instances read nothing.
    /// Metadata counts and unread unity_InstanceCount do not establish native count, capacity or StartInstanceLocation.
    /// Core proves original uses and array index lifetimes. The caller must additionally prove every allowed producer/consumer link.
    /// This immutable descriptor supplies no original buffer, native ownership, producer, eye correspondence or draw permission.</remarks>
    public sealed class OriginalInstanceStagePlan
    {
        /// <summary>Creates a vertex or fragment contract. Collections are copied. A null base with arrays is limited to the fixed element0 vertex; other null-base stages have no arrays.</summary>
        /// <exception cref="ArgumentOutOfRangeException">Stage, mode or base register is unsupported.</exception>
        /// <exception cref="ArgumentException">Bindings overlap or their stage/layout combination is unsupported.</exception>
        /// <exception cref="ArgumentNullException">The array collection is null.</exception>
        public OriginalInstanceStagePlan(int stage, OriginalObjectInstanceMode mode, int? baseBufferRegister, IEnumerable<OriginalInstanceArrayBinding> arrays)
            : this(stage, mode, baseBufferRegister, arrays, true) { }

        /// <summary>Creates a closed-profile or metadata-derived array contract with an explicitly present or absent flat stage carrier.</summary>
        /// <remarks>A false transfer flag requires no instance signature in vertex outputs or fragment inputs; indexed vertices retain their genuine input; the fixed element0 vertex must have no original instance input.</remarks>
        /// <exception cref="ArgumentException">A fragment without a carrier has instance arrays, or the bindings are unsupported.</exception>
        /// <exception cref="ArgumentOutOfRangeException">A stage, mode or register is unsupported.</exception>
        /// <exception cref="ArgumentNullException">The array collection is null.</exception>
        public OriginalInstanceStagePlan(int stage, OriginalObjectInstanceMode mode, int? baseBufferRegister, IEnumerable<OriginalInstanceArrayBinding> arrays, bool transfersInstanceId)
            : this(stage, mode, baseBufferRegister, arrays, transfersInstanceId, false) { }

        /// <summary>Creates a closed-profile or metadata-derived stage contract, with optional loops limited to the existing fragment transform/occlusion profile.</summary>
        /// <remarks>Only original fragment object-to-world first-two-row rgb reads, optionally with SHC.w, can opt in.
        /// Full proof rejects every instance/base/array use within loops and invalidates every preheader index lane written in any loop path.
        /// The unchanged loop body and its native termination/draw conditions remain original source behavior.</remarks>
        /// <exception cref="ArgumentException">The loop permission is used by another stage/profile or bindings differ.</exception>
        public OriginalInstanceStagePlan(int stage, OriginalObjectInstanceMode mode, int? baseBufferRegister,
            IEnumerable<OriginalInstanceArrayBinding> arrays, bool transfersInstanceId, bool allowInstanceIndependentFragmentLoops)
            : this(stage, mode, baseBufferRegister, arrays, transfersInstanceId, allowInstanceIndependentFragmentLoops, false) { }

        private OriginalInstanceStagePlan(int stage, OriginalObjectInstanceMode mode, int? baseBufferRegister,
            IEnumerable<OriginalInstanceArrayBinding> arrays, bool transfersInstanceId, bool independentLoops, bool identityOnlyVertex,
            bool staticInstanceArrays = false, uint? constantCarrierValue = null, bool packedMesh = false)
        {
            if (constantCarrierValue.HasValue && constantCarrierValue.Value != 0) throw new ArgumentOutOfRangeException(nameof(constantCarrierValue));
            if (constantCarrierValue.HasValue && (identityOnlyVertex || staticInstanceArrays))
                throw new ArgumentException("Constant carrier binding requires a complete indexed source contract");
            if ((stage != 0 && stage != 1) || !Enum.IsDefined(typeof(OriginalObjectInstanceMode), mode)
                || baseBufferRegister.HasValue && (baseBufferRegister < 0 || baseBufferRegister >= 15)) throw new ArgumentOutOfRangeException();
            var bindings = (arrays ?? throw new ArgumentNullException(nameof(arrays))).ToArray();
            if (identityOnlyVertex || staticInstanceArrays)
            {
                if (stage != 1 || baseBufferRegister.HasValue || transfersInstanceId || independentLoops
                    || identityOnlyVertex && (staticInstanceArrays || bindings.Length != 0)
                    || staticInstanceArrays && (bindings.Length == 0 || bindings.Length > 14 || bindings.Any(binding => binding?.Metadata == null || !binding.UsesStaticIndices)
                        || bindings.Select(binding => binding.Register).Distinct().Count() != bindings.Length))
                    throw new ArgumentException("Static original vertices require qualified arrays without a base or flat carrier");
                Stage = stage; Mode = mode; Arrays = Array.AsReadOnly(bindings);
                UsesIdentityOnlyVertex = identityOnlyVertex; UsesStaticInstanceArrays = staticInstanceArrays;
                return;
            }
            bool fixedFirst = stage == 1 && !transfersInstanceId && !baseBufferRegister.HasValue && bindings.Length == 1
                && bindings[0]?.Profile == OriginalInstanceArrayProfile.FixedFirstObjectToWorld;
            bool vertexScalar = stage == 1 && baseBufferRegister.HasValue && bindings.Length == 2
                && bindings.Count(b => b?.Profile == OriginalInstanceArrayProfile.AuthoredScalar) == 1
                && bindings.Count(b => b?.Profile == OriginalInstanceArrayProfile.ObjectToWorld) == 1;
            bool metadataDerived = bindings.Any(binding => binding?.Metadata != null);
            if (metadataDerived)
            {
                if (bindings.Length == 0 || bindings.Length > 14 || bindings.Any(binding => binding?.Metadata == null || binding.UsesStaticIndices)
                    || !baseBufferRegister.HasValue || stage == 0 && !transfersInstanceId && !constantCarrierValue.HasValue
                    || independentLoops && !packedMesh
                    || bindings.Select(binding => binding.Register).Distinct().Count() != bindings.Length
                    || bindings.Any(binding => binding.Register == baseBufferRegister))
                    throw new ArgumentException("Invalid metadata-derived original instance stage bindings");
            }
            else if (bindings.Any(b => b == null) || bindings.Select(b => b.Register).Distinct().Count() != bindings.Length
                || bindings.Any(b => b.Register == baseBufferRegister)
                || bindings.Length > 2 && !(stage == 0 && bindings.Length == 3
                    && bindings.Count(b => b.Profile == OriginalInstanceArrayProfile.LodFade) == 1
                    && bindings.Count(b => b.Profile == OriginalInstanceArrayProfile.AuthoredTextureColorControls) == 1
                    && bindings.Count(b => b.Profile == OriginalInstanceArrayProfile.ShL0L1 || b.Profile == OriginalInstanceArrayProfile.ShL0L1Occlusion) == 1)
                || !fixedFirst && baseBufferRegister.HasValue != (bindings.Length != 0)
                || !fixedFirst && bindings.Any(b => b.Profile == OriginalInstanceArrayProfile.FixedFirstObjectToWorld)
                || bindings.Any(b => b.Profile == OriginalInstanceArrayProfile.MaterialColorControls || b.Profile == OriginalInstanceArrayProfile.MaterialGlow) && (stage != 0 || bindings.Length != 1)
                || bindings.Any(b => b.Profile == OriginalInstanceArrayProfile.AuthoredScalar) && !vertexScalar && (stage != 0 || bindings.Length != 1)
                || bindings.Any(b => b.Profile == OriginalInstanceArrayProfile.WorldToObjectXYFourRows || b.Profile == OriginalInstanceArrayProfile.WorldToObjectYFourRows) && (stage != 0 || bindings.Length != 1)
                || bindings.Any(b => b.Profile == OriginalInstanceArrayProfile.ObjectToWorldTwoRowsRgb) && stage != 0
                || bindings.Any(b => b.Profile == OriginalInstanceArrayProfile.AuthoredTextureColorControls)
                    && (stage != 0 || bindings.Any(b => b.Profile != OriginalInstanceArrayProfile.AuthoredTextureColorControls && b.Profile != OriginalInstanceArrayProfile.LodFade && b.Profile != OriginalInstanceArrayProfile.ShL0L1 && b.Profile != OriginalInstanceArrayProfile.ShL0L1Occlusion))
                || bindings.Any(b => b.Profile == OriginalInstanceArrayProfile.AuthoredColorTextureTransform || b.Profile == OriginalInstanceArrayProfile.AuthoredColorPair) && (stage != 0 || bindings.Length != 1)
                || bindings.Any(b => b.Profile == OriginalInstanceArrayProfile.LodFade) && stage != 0
                || stage == 0 && !transfersInstanceId && !constantCarrierValue.HasValue && bindings.Length != 0
                || (stage == 1 ? bindings.Count(b => b.ElementStrideBytes == 128 || b.Profile == OriginalInstanceArrayProfile.ObjectMatricesLodFade || b.Profile == OriginalInstanceArrayProfile.ObjectToWorldLodFade) != 1 : bindings.Any(b => b.ElementStrideBytes != 112 && b.Profile != OriginalInstanceArrayProfile.MaterialColorControls && b.Profile != OriginalInstanceArrayProfile.MaterialGlow && b.Profile != OriginalInstanceArrayProfile.AuthoredScalar
                    && b.Profile != OriginalInstanceArrayProfile.WorldToObjectXYFourRows && b.Profile != OriginalInstanceArrayProfile.WorldToObjectYFourRows && b.Profile != OriginalInstanceArrayProfile.ObjectToWorldTwoRowsRgb
                    && b.Profile != OriginalInstanceArrayProfile.LodFade && b.Profile != OriginalInstanceArrayProfile.AuthoredTextureColorControls && b.Profile != OriginalInstanceArrayProfile.AuthoredColorTextureTransform && b.Profile != OriginalInstanceArrayProfile.AuthoredColorPair)))
                throw new ArgumentException("Unqualified original instance stage bindings");
            if (independentLoops && !(packedMesh && metadataDerived && stage == 1) && (stage != 0 || !transfersInstanceId
                || !metadataDerived && (!bindings.Any(b => b.Profile == OriginalInstanceArrayProfile.ObjectToWorldTwoRowsRgb)
                    || bindings.Any(b => b.Profile != OriginalInstanceArrayProfile.ObjectToWorldTwoRowsRgb && b.Profile != OriginalInstanceArrayProfile.ShOcclusion))))
                throw new ArgumentException("Original instance-independent loops require the measured fragment transform/occlusion profile");
            AllowsInstanceIndependentLoops = independentLoops;
            Stage = stage; Mode = mode; BaseBufferRegister = baseBufferRegister; Arrays = Array.AsReadOnly(bindings);
            TransfersInstanceId = transfersInstanceId; ConstantCarrierValue = constantCarrierValue;
        }
        // Only the typed packed mesh descriptor opts in, after proving every loop is instance independent.
        internal static OriginalInstanceStagePlan PackedMesh(int stage, OriginalObjectInstanceMode mode, int baseRegister,
            IEnumerable<OriginalInstanceArrayBinding> bindings, bool transfersInstanceId, bool independentLoops)
            => new OriginalInstanceStagePlan(stage, mode, baseRegister, bindings, transfersInstanceId,
                independentLoops, false, packedMesh: true);

        internal OriginalInstanceStagePlan PairPackedMesh()
            => PackedMesh(Stage, OriginalObjectInstanceMode.PairedStereo, BaseBufferRegister.Value,
                Arrays, TransfersInstanceId, AllowsInstanceIndependentLoops);

        internal OriginalInstanceStagePlan WithConstantCarrier(uint value)
        {
            if (value != 0) throw new ArgumentOutOfRangeException(nameof(value), "The qualified base-only carrier is literal UInt32 zero");
            return new OriginalInstanceStagePlan(Stage, Mode, BaseBufferRegister, Arrays, false,
                AllowsInstanceIndependentFragmentLoops, UsesIdentityOnlyVertex, UsesStaticInstanceArrays, value);
        }
        /// <summary>Literal UInt32 zero supplied by every qualified flat-carrier producer, or null for the ordinary instance contract.</summary>
        /// <remarks>This preservation-only cohort binding is not a genuine instance transfer. Fragment indexed arrays use the proved unchanged base B;
        /// genuine vertex geometry retains its separate B+V bounds. Whole-source companion proof and native delivery remain unfulfilled.</remarks>
        public uint? ConstantCarrierValue { get; }
        /// <summary>Omits the additive constant-carrier binding from legacy reports when absent.</summary>
        public bool ShouldSerializeConstantCarrierValue() => ConstantCarrierValue.HasValue;

        internal static OriginalInstanceStagePlan IdentityOnlyVertex(OriginalObjectInstanceMode mode)
            => new OriginalInstanceStagePlan(1, mode, null, new OriginalInstanceArrayBinding[0], false, false, true);
        internal static OriginalInstanceStagePlan StaticVertexArrays(OriginalObjectInstanceMode mode, IEnumerable<OriginalInstanceArrayBinding> arrays)
            => new OriginalInstanceStagePlan(1, mode, null, arrays, false, false, false, true);
        /// <summary>True for a preservation-only original vertex whose complete typed arrays are read at proved static source addresses.</summary>
        /// <remarks>No native instance/base input, dynamic array address or flat carrier is admitted. Complete original-source and static stereo derivative proofs remain required.</remarks>
        public bool UsesStaticInstanceArrays { get; }
        /// <summary>Omits the additive static-array flag from existing Json.NET reports when absent.</summary>
        public bool ShouldSerializeUsesStaticInstanceArrays() => UsesStaticInstanceArrays;
        /// <summary>True for an explicitly qualified original vertex with no instance arrays, base or flat instance transfer.</summary>
        /// <remarks>This preservation-only profile grants no identity-use proof. The complete original-source validator must prove every input use and stereo routing; generic instance retargeting rejects it.</remarks>
        public bool UsesIdentityOnlyVertex { get; }
        /// <summary>Omits the additive preservation-only flag from existing Json.NET reports when absent.</summary>
        public bool ShouldSerializeUsesIdentityOnlyVertex() => UsesIdentityOnlyVertex;
        /// <summary>True only for the explicitly qualified fragment profile whose loop body has no instance/base/array use.</summary>
        /// <remarks>Loop entry facts survive only when no path writes their register lanes; no new loop-local fact escapes.</remarks>
        public bool AllowsInstanceIndependentFragmentLoops => Stage == 0 && AllowsInstanceIndependentLoops;
        internal bool AllowsInstanceIndependentLoops { get; }
        /// <summary>Original vertex (1) or fragment (0) stage.</summary>
        public int Stage { get; }
        /// <summary>Original-to-physical draw relation. A constant-carrier fragment retains its original literal operations instead of gaining an instance input.</summary>
        public OriginalObjectInstanceMode Mode { get; }
        /// <summary>Original scalar Int32 base at byte zero of a preserved 16-byte buffer, or null for an unread fragment carrier or the fixed element0 vertex.</summary>
        public int? BaseBufferRegister { get; }
        /// <summary>Exact original arrays. No binding authorizes repacking or replacing their producers.</summary>
        public IReadOnlyList<OriginalInstanceArrayBinding> Arrays { get; }
        /// <summary>Whether the original vertex writes a flat logical instance ID for its fragment stage.</summary>
        public bool TransfersInstanceId { get; }
        /// <summary>True only for the proved static element0 profile, whose original vertex has no instance or base input.</summary>
        public bool UsesFixedFirstObjectElement => Arrays.Count == 1 && Arrays[0].Profile == OriginalInstanceArrayProfile.FixedFirstObjectToWorld;
        /// <summary>Whether the indexed-array proof requires a genuine input. Fixed-element and preservation-only identity profiles supply no indexed-array input.</summary>
        public bool RequiresGenuineVertexInstanceId => Stage == 1 && !UsesFixedFirstObjectElement && !UsesIdentityOnlyVertex && !UsesStaticInstanceArrays;
        /// <summary>Original UInt32 carrier semantic. Its index is zero and its mask is scalar x.</summary>
        public string CarrierSemantic => "SV_InstanceID";
        /// <summary>Checks only the supplied shader-entry sequence relation, not native draw arguments or delivery.</summary>
        /// <remarks>Starts and counts use shader-entry instance units. For fixed element0 and identity-only layouts originalBase must be0 as an API sentinel, not a source field or native base.
        /// Identity-only and statically addressed layouts impose no instance-indexed array capacity. True never grants runtime admission or proves native arguments, buffer bits or eye correspondence.</remarks>
        public bool ContainsDraw(int originalBase, uint originalFirst, uint originalCount, uint physicalFirst, uint physicalCount)
        {
            if (UsesFixedFirstObjectElement || UsesIdentityOnlyVertex || UsesStaticInstanceArrays ? originalBase != 0 : originalBase < 0 || originalBase > 1
                || !(Stage == 0 && ConstantCarrierValue.HasValue) && originalCount != 0
                    && (ulong)originalFirst + originalCount - 1 > (ulong)(1 - originalBase)) return false;
            uint factor = Mode == OriginalObjectInstanceMode.PairedStereo ? 2u : 1u;
            return (ulong)originalFirst * factor == physicalFirst && (ulong)originalCount * factor == physicalCount
                && (originalCount == 0 || ((ulong)originalFirst + originalCount - 1) * factor + factor - 1 <= uint.MaxValue);
        }
    }
}
