using System;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    /// <summary>An owned immutable artifact snapshot shared by material-family metadata readers.</summary>
    /// <remarks>Create once per converted archive and reuse for its families. The source array can be changed after
    /// Create returns without changing this snapshot or any family. Readers retain their existing exact report,
    /// stored-owner and selector checks; this snapshot grants no native rendering admission. Families keep the
    /// snapshot alive until their owner releases them. Do not mutate reports while reading or resolving families.</remarks>
    public sealed partial class PreviewMaterialArtifactSnapshot
    {
        private readonly byte[] bytes;
        private readonly PreparationArchive archive;
        private PreviewMaterialArtifactSnapshot(PreparationArchive archive) { this.archive = archive; }
        internal static PreviewMaterialArtifactSnapshot FromArchive(PreparationArchive archive) => new PreviewMaterialArtifactSnapshot(archive);
        internal PreparationArchive Archive => archive ?? (PreparationArchive)bytes;
        internal void AccountForStorage(Action<byte[]> add)
        {
            if (archive == null) add(bytes);
            else archive.AccountForStorage(add);
        }
        private PreviewMaterialArtifactSnapshot(byte[] bytes) { this.bytes = (byte[])bytes.Clone(); }
        private PreviewMaterialArtifactSnapshot(PreparedSourceArchiveSnapshot source) { bytes = source.Snapshot; }
        internal byte[] Bytes => bytes ?? archive.Packed;

        internal static PreviewMaterialArtifactSnapshot FromPreparedSource(PreparedSourceArchiveSnapshot source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            return new PreviewMaterialArtifactSnapshot(source);
        }

        /// <summary>Size of the private artifact snapshot in bytes.</summary>
        public int ByteLength => Bytes.Length;

        /// <summary>Copies caller-owned artifact bytes into an independent private snapshot.</summary>
        /// <param name="bytes">Converted artifact bytes; do not mutate them while this call copies them.</param>
        /// <returns>A snapshot with no public mutable-byte accessor. No native resources are allocated.</returns>
        /// <exception cref="ArgumentNullException">The source is null.</exception>
        public static PreviewMaterialArtifactSnapshot Create(byte[] bytes)
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            return new PreviewMaterialArtifactSnapshot(bytes);
        }

        /// <summary>Reads the existing material-dependent camera-pass profile from this snapshot.</summary>
        /// <remarks>Uses the same report validation and errors as PreviewMonoShaderContract.ReadMaterialCameraPassFamily.</remarks>
        public PreviewMaterialPassFamily ReadMaterialCameraPassFamily(ShaderConversionReport report)
            => PreviewMonoShaderContract.ReadMaterialCameraPassFamily(bytes, report, this);

        /// <summary>Reads the existing single-pass native-input profile from this snapshot.</summary>
        /// <remarks>Uses the same report validation and errors as PreviewMonoShaderContract.ReadSinglePassNativeInputFamily.</remarks>
        public PreviewMaterialPassFamily ReadSinglePassNativeInputFamily(ShaderConversionReport report)
            => PreviewMonoShaderContract.ReadSinglePassNativeInputFamily(bytes, report, this);

        /// <summary>Reads the existing ordered camera-capture profile from this snapshot.</summary>
        /// <remarks>Uses the same report validation and errors as PreviewMonoShaderContract.ReadCameraCaptureFamily.</remarks>
        public PreviewMaterialPassFamily ReadCameraCaptureFamily(ShaderConversionReport report)
            => PreviewMonoShaderContract.ReadCameraCaptureFamily(bytes, report, this);

        /// <summary>Reads an Original-2021 named capture producer with complete immutable graph consumer scope.</summary>
        /// <remarks>Retains the exact checks and current-camera limitations of PreviewMonoShaderContract.ReadOriginal2021CameraCaptureFamily.</remarks>
        public PreviewMaterialPassFamily ReadOriginal2021CameraCaptureFamily(ShaderConversionReport report, OriginalUnadmittedShaderGraphResult graph)
            => PreviewMonoShaderContract.ReadOriginal2021CameraCaptureFamily(bytes, report, PreviewOriginalCaptureScope.Read(graph), this);

        /// <summary>Reads a separate exact-source static array family requiring affirmative XR producer verification.</summary>
        /// <remarks>Uses the same source proof and errors as PreviewMonoShaderContract.ReadXrNativeGlobalArrayMaterialFamily.</remarks>
        public PreviewMaterialPassFamily ReadXrNativeGlobalArrayMaterialFamily(ShaderConversionReport report)
            => PreviewMonoShaderContract.ReadNativeMaterialGlobalsFamily(bytes, report, this, xrArrays: true);

        /// <summary>Reads the existing typed native material-global profile from this snapshot.</summary>
        /// <remarks>Uses the same report validation and errors as PreviewMonoShaderContract.ReadNativeMaterialGlobalsFamily.</remarks>
        public PreviewMaterialPassFamily ReadNativeMaterialGlobalsFamily(ShaderConversionReport report)
            => PreviewMonoShaderContract.ReadNativeMaterialGlobalsFamily(bytes, report, this);

        /// <summary>Tries explicit whole-group native retention for compiled Int32 controls with unchanged legacy Float property storage.</summary>
        /// <remarks>Uses complete structural occurrence, source/output ABI and stored-owner proofs. No values are converted;
        /// exact native Material/Shader getters, static slot delivery and unchanged property-block precedence remain required.</remarks>
        public bool TryReadRetainedNativeMaterialGroupsFamily(ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => PreviewMonoShaderContract.TryReadRetainedNativeMaterialGroupsFamily(bytes, report, out family, this);

        /// <summary>Reads an explicit native static-renderer family of complete authored Material buffers under their original names.</summary>
        /// <remarks>Retains the source, selector, typing and renderer restrictions of PreviewMonoShaderContract.ReadNativeAuthoredMaterialGroupsFamily.</remarks>
        public PreviewMaterialPassFamily ReadNativeAuthoredMaterialGroupsFamily(ShaderConversionReport report)
            => PreviewMonoShaderContract.ReadNativeAuthoredMaterialGroupsFamily(bytes, report, this);

        /// <summary>Reads complete native authored groups with exact feature selection and deferred inactive depth qualification.</summary>
        /// <remarks>Every source cohort remains checked; selected depth, native owner and renderer delivery guards remain unchanged.</remarks>
        public PreviewMaterialPassFamily ReadNativeAuthoredMaterialFeatureFamily(ShaderConversionReport report)
            => PreviewMonoShaderContract.ReadNativeAuthoredMaterialFeatureFamily(bytes, report, this);

        /// <summary>Tries complete native authored $Globals retention for the default reader's sole ordinary camera pass.</summary>
        /// <remarks>Uses the exact selected-pass proof and errors of PreviewMonoShaderContract.TryReadNativeRendererAuthoredMaterialGroupsFamily.
        /// Other authored passes and deferred services remain unchanged; exact local native ownership and static slot delivery are separate.</remarks>
        public bool TryReadNativeRendererAuthoredMaterialGroupsFamily(ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => PreviewMonoShaderContract.TryReadNativeRendererAuthoredMaterialGroupsFamily(bytes, report, out family, this);

        /// <summary>Tries a separately certified native material-group family for complete nullable static slots.</summary>
        /// <param name="report">Exact converted Shader report with complete source/added occurrence provenance.</param>
        /// <param name="family">Selector-guarded native family, or null for an unsupported profile.</param>
        /// <returns>True for the existing authored route or an exact typed native group with unchanged original layouts and local storage.</returns>
        /// <remarks>Resolve with the original Material owning getter and retain all owners through release. This supplies no numeric values;
        /// native word delivery and complete nullable renderer ownership remain separate runtime requirements.</remarks>
        /// <exception cref="ArgumentNullException">The report is absent.</exception>
        /// <exception cref="System.IO.InvalidDataException">Source, report, program, selector, layout or storage identity differs.</exception>
        public bool TryReadNativeNullableStaticMaterialGroupsFamily(ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => PreviewMonoShaderContract.TryReadNativeNullableStaticMaterialGroupsFamily(bytes, report, out family, this);

        /// <summary>Tries a separate complete typed native family for one initial named capture and its sole nullable static continuation.</summary>
        /// <param name="report">Exact converted Shader report associated with this immutable snapshot.</param>
        /// <param name="family">Preparation-only family, or null for another supported topology.</param>
        /// <returns>True after validating every stored cohort, local Material owner, capture lineage and native group.</returns>
        /// <remarks>Resolve on Unity's main thread with the exact stored Material/Shader getter and keep all borrowed owners alive through release.
        /// This does not admit drawing: complete original arrays, native null/overlay behavior, source ordering, named-capture consumer closure,
        /// current frame/eye textures and a separate native stock-list owner remain required. The old noncapture nullable reader is unchanged.</remarks>
        /// <exception cref="ArgumentNullException">The report is absent.</exception>
        /// <exception cref="System.IO.InvalidDataException">Exact report, source, buffer, selector, capture or stored-owner provenance differs.</exception>
        public bool TryReadNativeNullableStaticCaptureFamily(ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => PreviewMonoShaderContract.TryReadNativeNullableStaticCaptureFamily(bytes, report, out family, out _, this);

        /// <summary>Reads the existing native StarNest material profile from this snapshot.</summary>
        /// <remarks>Uses the same report validation and errors as PreviewMonoShaderContract.ReadNativeStarNestMaterialFamily.</remarks>
        public PreviewMaterialPassFamily ReadNativeStarNestMaterialFamily(ShaderConversionReport report)
            => PreviewMonoShaderContract.ReadNativeStarNestMaterialFamily(bytes, report, this);

        /// <summary>Tries the separate unchanged original-SPS native material-group profile from this snapshot.</summary>
        /// <remarks>Uses the same proof, ownership requirements and errors as PreviewMonoShaderContract.TryReadOriginalSpsNativeGlobalsFamily.</remarks>
        public bool TryReadOriginalSpsNativeGlobalsFamily(ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => PreviewMonoShaderContract.TryReadOriginalSpsNativeGlobalsFamily(bytes, report, out family, this);

        /// <summary>Tries the explicitly reported bounded-camera repair with exact stored/native ownership.</summary>
        /// <remarks>Uses the source replay, ownership and compatibility limits of TryReadArrayBoundsRepairCameraFamily.</remarks>
        public bool TryReadArrayBoundsRepairCameraFamily(ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => PreviewMonoShaderContract.TryReadArrayBoundsRepairCameraFamily(bytes, report, out family, this);

        /// <summary>Tries the complete-source original-SPI non-object-instanced controlled camera family.</summary>
        /// <param name="report">Complete conversion report for the exact Shader in this immutable artifact.</param>
        /// <param name="family">Qualified exact-owner camera family, or null.</param>
        /// <returns>True when the independent original-SPI source replay and current-input ownership qualify.</returns>
        /// <remarks>Uses the source, selector, ownership and error contract of PreviewMonoShaderContract.TryReadOriginalSpiCameraFamily.</remarks>
        public bool TryReadOriginalSpiCameraFamily(ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => PreviewMonoShaderContract.TryReadOriginalSpiCameraFamily(bytes, report, out family, this);

        /// <summary>Tries the separate unchanged genuine-SPI native $Globals profile from this snapshot.</summary>
        /// <remarks>Uses the exact source, ownership and optional-decline contract of PreviewMonoShaderContract.TryReadOriginalSpiNativeGlobalsFamily.</remarks>
        public bool TryReadOriginalSpiNativeGlobalsFamily(ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => PreviewMonoShaderContract.TryReadOriginalSpiNativeGlobalsFamily(bytes, report, out family, this);

        /// <summary>Tries whole native scalar/vector retention for exact original-SPI camera programs with live Int32 controls.</summary>
        /// <remarks>Uses the complete source, unscheduled-pass, ownership and error contract of PreviewMonoShaderContract.TryReadOriginalSpiScalarNativeGlobalsFamily.</remarks>
        public bool TryReadOriginalSpiScalarNativeGlobalsFamily(ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => PreviewMonoShaderContract.TryReadOriginalSpiScalarNativeGlobalsFamily(bytes, report, out family, this);

        /// <summary>Tries complete native mixed groups for an independently owned native particle camera pass.</summary>
        /// <remarks>Uses PreviewMonoShaderContract.TryReadDiagnosticNativeMixedParticleMaterialGroupsFamily with its full source, owner and error contract.</remarks>
        public bool TryReadDiagnosticNativeMixedParticleMaterialGroupsFamily(ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => PreviewMonoShaderContract.TryReadDiagnosticNativeMixedParticleMaterialGroupsFamily(bytes, report, out family, this);

        /// <summary>Tries the existing original-MONO material-feature profile using this snapshot.</summary>
        /// <remarks>Uses the same eligibility, report validation and errors as PreviewMonoShaderContract.TryReadSinglePassMonoMaterialFeatureFamily.</remarks>
        public bool TryReadSinglePassMonoMaterialFeatureFamily(ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => PreviewMonoShaderContract.TryReadSinglePassMonoMaterialFeatureFamily(bytes, report, out family, this);

        /// <summary>Tries the generic one-camera selector-only family with complete original/output program associations.</summary>
        /// <remarks>Retains every source feature dimension and input guard; exact native Material ownership and effective selectors are resolved later.</remarks>
        public bool TryReadAssociatedCameraMaterialFeatureFamily(ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => PreviewMonoShaderContract.TryReadAssociatedCameraMaterialFeatureFamily(bytes, report, out family, this);

        /// <summary>Tries the existing original-source material-feature profile using this snapshot.</summary>
        /// <remarks>Uses the same eligibility, report validation and errors as PreviewMonoShaderContract.TryReadSinglePassMaterialFeatureFamily.</remarks>
        public bool TryReadSinglePassMaterialFeatureFamily(ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => PreviewMonoShaderContract.TryReadSinglePassMaterialFeatureFamily(bytes, report, out family, this);

        /// <summary>Tries the separate selector-dependent Original-2021 player family for an executable default-union lighting blocker.</summary>
        /// <remarks>Uses the exact source proofs and errors of PreviewMonoShaderContract.TryReadOriginal2021MaterialFeatureFamily. Native owner resolution and input providers remain separate.</remarks>
        public bool TryReadOriginal2021MaterialFeatureFamily(ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => PreviewMonoShaderContract.TryReadOriginal2021MaterialFeatureFamily(bytes, report, out family, this);

        /// <summary>Tries a separate generated-SPI MONO feature family with proved current camera/depth inputs.</summary>
        /// <remarks>Original MONO producers remain deferred. Actual effective selectors, native owners and current resource lifetime are validated separately.</remarks>
        public bool TryReadCurrentSpiMonoDepthFeatureFamily(ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => PreviewMonoShaderContract.TryReadCurrentSpiMonoDepthFeatureFamily(bytes, report, out family, this);

        /// <summary>Tries an explicit typed-MONO feature family for stored native LineRenderer owners.</summary>
        /// <remarks>Selected compiled inputs, native geometry, Material ownership and input delivery remain independently guarded.</remarks>
        public bool TryReadNativeLineMaterialFeatureFamily(ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => PreviewMonoShaderContract.TryReadNativeLineMaterialFeatureFamily(bytes, report, out family, this);

        /// <summary>Tries the explicit four-stage tessellation current-input family using this exact artifact snapshot.</summary>
        public bool TryReadTessellationMaterialFeatureFamily(ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => PreviewMonoShaderContract.TryReadTessellationMaterialFeatureFamily(bytes, report, out family, this);

        /// <summary>Tries an exact native Sprite selector family for engine renderer fields or lighting-disabled normals.</summary>
        /// <remarks>Uses the exact metadata and errors of PreviewMonoShaderContract.TryReadNativeSpriteMaterialFeatureFamily; native owner and renderer input checks remain separate.</remarks>
        public bool TryReadNativeSpriteMaterialFeatureFamily(ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => PreviewMonoShaderContract.TryReadNativeSpriteMaterialFeatureFamily(bytes, report, out family, this);
    }
}
