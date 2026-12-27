using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AssetsTools.NET;
using ShaderConversion.Core;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    /// <summary>Typed, replayable rebase of one archived original SPI vertex program to the pinned native stereo bank.</summary>
    /// <remarks>This receipt supplies no buffers or runtime admission. Original programs remain archived; only the appended
    /// private vertex copy changes its metadata-proved VP addresses. Native camera setup and delivery require separate validation.</remarks>
    public sealed class OriginalOpaqueDepthNativeStereoReceipt
    {
        internal OriginalOpaqueDepthNativeStereoReceipt(int register, int originalProgram, int derivedProgram,
            string originalHash, string derivedHash, string association, RuntimeNativeBufferPlan source,
            RuntimeNativeBufferPlan target, IEnumerable<StereoRowMapping> mappings, StageConversionReport report)
        {
            Register = register; OriginalProgramIndex = originalProgram; DerivedProgramIndex = derivedProgram;
            OriginalVertexSha256 = originalHash; DerivedVertexSha256 = derivedHash; SourceAssociationSha256 = association;
            SourceLayout = source; NativeLayout = target; RowMappings = Array.AsReadOnly(mappings.ToArray());
            ChangedInstructionOffsets = Array.AsReadOnly(report.ChangedOriginalInstructionOffsets.ToArray());
        }
        /// <summary>Unchanged original D3D11 constant-buffer register.</summary>
        public int Register { get; }
        /// <summary>Archived original vertex program index.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Appended private vertex program index.</summary>
        public int DerivedProgramIndex { get; }
        /// <summary>SHA-256 of the unchanged original DXBC.</summary>
        public string OriginalVertexSha256 { get; }
        /// <summary>SHA-256 of the appended rebased DXBC.</summary>
        public string DerivedVertexSha256 { get; }
        /// <summary>Exact caller-supplied original tuple association.</summary>
        public string SourceAssociationSha256 { get; }
        /// <summary>Original typed UnityStereoGlobals bank, including its 1088-byte metadata extent.</summary>
        public RuntimeNativeBufferPlan SourceLayout { get; }
        /// <summary>Independently reread 1056-byte UnityStereoViewBuffer metadata.</summary>
        public RuntimeNativeBufferPlan NativeLayout { get; }
        /// <summary>Complete bounded source-to-native row mappings, in 16-byte rows.</summary>
        public IReadOnlyList<StereoRowMapping> RowMappings { get; }
        /// <summary>Original instruction offsets whose declaration or row immediates changed; arithmetic and signatures are preserved.</summary>
        public IReadOnlyList<int> ChangedInstructionOffsets { get; }
        /// <summary>Always false; an offline rebase does not prove the selected native executable or late-latched delivery.</summary>
        public bool NativeGpuDeliveryQualified => false;
        /// <summary>Always false; this is an explicit controlled-preview adapter.</summary>
        public bool RuntimeAdmissionAllowed => false;

        internal void Validate(PreviewOriginalOpaqueDepthPrograms programs)
        {
            if (!ReferenceEquals(programs.NativeStereo, this) || programs.SourceVertex != OriginalProgramIndex
                || programs.SourceVertexSha256 != OriginalVertexSha256 || programs.DerivedVertexSha256 != DerivedVertexSha256
                || programs.SourceAssociationSha256 != SourceAssociationSha256
                || programs.VertexBuffers.Count(buffer => buffer.Register == Register && buffer.Layout.LayoutId == SourceLayout.LayoutId) != 1
                || SourceLayout.SourceBufferName != "UnityStereoGlobals" || SourceLayout.ByteSize != 1088
                || NativeLayout.SourceBufferName != PreviewOriginalOpaqueDepthNativeStereoInputs.BufferName || NativeLayout.ByteSize != 1056)
                throw new NotSupportedException("Native depth stereo lost its exact original/derived program and typed bank receipt.");
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        private static OriginalOpaqueDepthNativeStereoReceipt RebaseOriginalOpaqueDepthStereo(AssetTypeValueField pass,
            AssetTypeValueField record, UnityProgram envelope, byte[] original, OriginalSpiPipelineStagePlan originalPlan,
            OriginalSpsSourceBuffer[] buffers, int originalProgram, string association, ShaderSerializationSchema schema)
        {
            Require(originalPlan.Stage == 1 && originalPlan.Stereo && originalPlan.StereoBuffer.HasValue
                && !originalPlan.BaseBuffer.HasValue && !originalPlan.StructuredBufferRegister.HasValue
                && originalPlan.Textures.Count == 0 && originalPlan.Samplers.Count == 0
                && originalPlan.Buffers.All(buffer => buffer.ElementStrideRows == 0 && !buffer.PreserveOriginalView),
                "Native depth stereo requires a complete ordinary original SPI vertex bank plan.");
            var stereo = buffers.Single(buffer => buffer.Register == originalPlan.StereoBuffer.Value);
            Require(!stereo.ContainsAdaptedInt32Eye && stereo.Layout.SourceBufferName == "UnityStereoGlobals"
                && stereo.Layout.ByteSize == 1088 && stereo.Layout.Members.Count == 2
                && stereo.Layout.Members.All(member => !member.IsMaterialProperty),
                "Native depth stereo requires only its exact original VP/camera-position fields.");
            var vp = stereo.Layout.Members.Single(member => member.Parameter.Semantic == "unity_StereoMatrixVP").Parameter;
            var position = stereo.Layout.Members.Single(member => member.Parameter.Semantic == "unity_StereoWorldSpaceCameraPos").Parameter;
            Require(vp.NumericType == UnityShaderNumericType.Float32 && vp.ByteOffset == 384 && vp.ComponentCount == 4
                && vp.MatrixRows == 4 && vp.ArrayCount == 2 && position.NumericType == UnityShaderNumericType.Float32
                && position.ByteOffset == 1024 && position.ComponentCount == 3 && position.MatrixRows == 0 && position.ArrayCount == 2,
                "Native depth stereo source fields differ from the typed original paired layout.");
            int[] expectedMasks = Enumerable.Range(0, 68).Select(row => row >= 24 && row < 32 ? 15 : row == 64 || row == 65 ? 7 : 0).ToArray();
            var bank = originalPlan.Buffers.Single(buffer => buffer.Register == stereo.Register);
            Require(bank.Rows == 68 && bank.ReadableMasks.SequenceEqual(expectedMasks)
                && originalPlan.StereoBanks.Count == 2
                && originalPlan.StereoBanks.Any(map => map.SourceRow == 24 && map.RowCount == 8 && map.TargetRow == 24 && !map.IdentityScaleOffset)
                && originalPlan.StereoBanks.Any(map => map.SourceRow == 64 && map.RowCount == 2 && map.TargetRow == 64 && !map.IdentityScaleOffset),
                "Native depth stereo does not cover every original paired-bank read.");
            var core = typeof(D3D11ProgramValidator).Assembly.GetType("ShaderConversion.Core.DxbcFormat", true);
            string[] tags = ((IEnumerable)InvokeProof(core, "ParseContainer", original)).Cast<object>()
                .Select(section => (string)ProofMember(section, "Tag")).ToArray();
            Require(tags.Length == 4 && tags.Distinct(StringComparer.Ordinal).Count() == 4
                && tags.Contains("ISGN") && tags.Contains("OSGN") && tags.Contains("SFI0")
                && (tags.Contains("SHDR") || tags.Contains("SHEX")),
                "Native depth stereo requires the existing stripped DXBC shape; reflection/debug sections need separate rewriting.");
            var maps = new[] { new StereoRowMapping(24, 8, 32), new StereoRowMapping(64, 2, 64) };
            var plan = new ProgramRetargetingPlan(1, originalPlan.Buffers.Select(buffer =>
                new ConstantBufferSlot(buffer.Register, buffer.Rows, buffer.ReadableMasks)), new TextureSlot[0], new int[0],
                new BufferScalarLocation[0], stereo.Register, maps);
            var converted = D3D11OriginalSpiRetargeter.Convert(original, plan);
            Require(converted.Success && converted.Report.InsertedInstructionCount == 0,
                "Native depth stereo source/eye/address proof failed: " + string.Join("; ", converted.Diagnostics));
            var validated = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(converted.Program);
            Require(validated.Success, "Native depth stereo derived constant-buffer bounds failed: " + string.Join("; ", validated.Diagnostics));

            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            var group = Items(record, "m_ConstantBuffers").Single(value => names[Number(value, "m_NameIndex")] == "UnityStereoGlobals");
            var binding = Items(record, "m_ConstantBufferBindings").Single(value => names[Number(value, "m_NameIndex")] == "UnityStereoGlobals");
            Require(Number(group, "m_Size") == 1088 && Number(binding, "m_Index") == stereo.Register
                && !Items(record, "m_ConstantBuffers").Any(value => names[Number(value, "m_NameIndex")] == PreviewOriginalOpaqueDepthNativeStereoInputs.BufferName),
                "Native depth stereo metadata has an ambiguous native target bank.");
            var bindings = typeof(ShaderConversionReport).Assembly.GetType("ShaderConversion.UnityBindings", true);
            var rewrite = bindings.GetMethod("Rewrite", ProofMembers); var editType = rewrite.GetParameters()[3].ParameterType.GetGenericArguments()[0];
            var edits = Array.CreateInstance(editType, 1); var edit = Activator.CreateInstance(editType, true);
            editType.GetField("SourceName", ProofMembers).SetValue(edit, "UnityStereoGlobals");
            editType.GetField("TargetName", ProofMembers).SetValue(edit, PreviewOriginalOpaqueDepthNativeStereoInputs.BufferName);
            editType.GetField("TargetSize", ProofMembers).SetValue(edit, 1056);
            var offsets = (IDictionary)editType.GetField("ParameterOffsets", ProofMembers).GetValue(edit);
            offsets.Add("unity_StereoMatrixVP", 512); offsets.Add("unity_StereoWorldSpaceCameraPos", 1024); edits.SetValue(edit, 0);
            byte[] rewritten = (byte[])InvokeProof(bindings, "Rewrite", envelope, record, (Func<long, string>)(index => names[index]),
                edits, new HashSet<string>(), null);
            int nativeName = OriginalDepthNativeName(pass, names, PreviewOriginalOpaqueDepthNativeStereoInputs.BufferName);
            Get(group, "m_NameIndex").AsInt = nativeName; Get(group, "m_Size").AsInt = 1056; Get(binding, "m_NameIndex").AsInt = nativeName;
            var matrix = Items(group, "m_MatrixParams").Single(); var vector = Items(group, "m_VectorParams").Single();
            Require(names[Number(matrix, "m_NameIndex")] == "unity_StereoMatrixVP"
                && names[Number(vector, "m_NameIndex")] == "unity_StereoWorldSpaceCameraPos", "Native depth stereo metadata fields differ.");
            Get(matrix, "m_Index").AsInt = 512;
            envelope.Bindings = rewritten;
            envelope.Dxbc = converted.Program;
            var reread = ReadTessellationEnvelope(EncodeTessellationEnvelope(envelope), record, names, false, schema);
            Require(reread.Bindings.SequenceEqual(rewritten)
                && reread.Dxbc.SequenceEqual(converted.Program), "Native depth stereo complete envelope/metadata replay differs.");
            var reader = typeof(ShaderConversionReport).Assembly.GetType("ShaderConversion.OriginalUnadmittedNativeBuffer", true);
            var target = (RuntimeNativeBufferPlan)ProofMember(InvokeProof(reader, "Read", group, (Func<long, string>)(index => names[index])), "Buffer");
            Require(target.SourceBufferName == PreviewOriginalOpaqueDepthNativeStereoInputs.BufferName && target.ByteSize == 1056
                && target.Members.Count == 2 && target.Members[0].Parameter.Semantic == "unity_StereoMatrixVP"
                && target.Members[0].Parameter.ByteOffset == 512 && target.Members[1].Parameter.Semantic == "unity_StereoWorldSpaceCameraPos"
                && target.Members[1].Parameter.ByteOffset == 1024, "Native depth stereo target typed layout replay differs.");
            return new OriginalOpaqueDepthNativeStereoReceipt(stereo.Register, originalProgram, checked((int)Number(record, "m_BlobIndex")),
                PreviewCameraCaptureArtifact.Hash(original), PreviewCameraCaptureArtifact.Hash(converted.Program), association,
                stereo.Layout, target, maps, converted.Report);
        }

        private static int OriginalDepthNativeName(AssetTypeValueField pass, Dictionary<long, string> names, string value)
        {
            long[] existing = names.Where(pair => pair.Value == value).Select(pair => pair.Key).ToArray();
            Require(existing.Length <= 1, "Native depth stereo target name is ambiguous.");
            if (existing.Length == 1) return checked((int)existing[0]);
            int index = checked((int)names.Keys.Max() + 1); var field = Get(pass, "m_NameIndices");
            var array = field.TemplateField.IsArray ? field : Get(field, "Array"); var pair = array.Children[0].Clone();
            Get(pair, "first").AsString = value; Get(pair, "second").AsInt = index; array.Children.Add(pair);
            array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(array.Children.Count)); names.Add(index, value); return index;
        }
    }

    // Uses the installed camera setup/late-latch path, never a second XR recording scope or a private CPU VP buffer.
    internal sealed class PreviewOriginalOpaqueDepthNativeStereoInputs
    {
        internal const string BufferName = "UnityStereoViewBuffer";
        private delegate void SetCameraMatrices(RasterCommandBuffer command, UniversalCameraData camera, bool inverse, bool flipped);
        private static readonly MethodInfo Setup = typeof(ScriptableRenderer).GetMethod("SetCameraMatrices",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null,
            new[] { typeof(RasterCommandBuffer), typeof(UniversalCameraData), typeof(bool), typeof(bool) }, null);
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly PropertyInfo UniversalXr = typeof(UniversalCameraData).GetProperty("xrUniversal", Instance);
        private static readonly PropertyInfo RecordingScope = UniversalXr?.PropertyType.GetProperty("isLateLatchEnabled", Instance);
        private static readonly PropertyInfo CanMark = UniversalXr?.PropertyType.GetProperty("canMarkLateLatch", Instance);
        private static readonly PropertyInfo Marked = UniversalXr?.PropertyType.GetProperty("hasMarkedLateLatch", Instance);
        private readonly SetCameraMatrices setup;
        private readonly PreviewOriginalOpaqueDepthOwner owner;
        private readonly OriginalOpaqueDepthNativeStereoReceipt receipt;
        private int preparations, frame = -1, cameraId;
        private bool flipped, recordingScope, matrixPropertiesMarked;
        internal PreviewOriginalOpaqueDepthNativeStereoInputs(PreviewOriginalOpaqueDepthOwner owner)
        {
            this.owner = owner; receipt = owner.Programs.NativeStereo ?? throw new ArgumentNullException(nameof(owner));
            receipt.Validate(owner.Programs); PinnedUrpContract.Validate();
            if (Setup == null || Setup.ReturnType != typeof(void) || Setup.DeclaringType != typeof(ScriptableRenderer)
                || RecordingScope?.PropertyType != typeof(bool) || CanMark?.PropertyType != typeof(bool) || Marked?.PropertyType != typeof(bool))
                throw new NotSupportedException("The pinned native URP raster camera setup signature is unavailable.");
            setup = (SetCameraMatrices)Delegate.CreateDelegate(typeof(SetCameraMatrices), Setup);
            ValidateMaterial(null);
        }
        internal void ValidateMaterial(Material material)
        {
            receipt.Validate(owner.Programs); owner.Validate();
            if (owner.Renderer.HasPropertyBlock() || owner.DrawRenderer.HasPropertyBlock()
                || owner.Material.HasProperty(BufferName) || !owner.Material.GetConstantBuffer(BufferName).Equals(default(GraphicsBufferHandle))
                || material && (material.shader != owner.DepthShader || material.HasProperty(BufferName)
                    || !material.GetConstantBuffer(BufferName).Equals(default(GraphicsBufferHandle))))
                throw new NotSupportedException("Native depth stereo cannot replace a source/private native-bank or property-block override.");
        }
        internal void ValidateFrame(UniversalCameraData camera, Material material)
        {
            ValidateMaterial(material); PinnedUrpContract.Validate();
            if (camera == null || !camera.camera || !camera.camera.isActiveAndEnabled || !camera.camera.stereoEnabled
                || camera.renderType != CameraRenderType.Base || !camera.xr.enabled || !camera.xr.singlePassEnabled
                || camera.xr.viewCount != 2 || camera.xr.supportsFoveatedRendering || SystemInfo.supportsMultiview)
                throw new NotSupportedException("Native depth stereo requires the actual current uniform paired-camera producer.");
            PinnedUrpContract.ValidateRenderer(camera.renderer, true, true);
        }
        internal void PrepareRaster(RasterCommandBuffer command, UniversalCameraData camera, bool actualDepthTargetFlipped, Material material)
        {
            ValidateFrame(camera, material);
            object xr = UniversalXr.GetValue(camera, null);
            if (xr == null) throw new NotSupportedException("Native depth stereo lost the current pinned URP XR pass.");
            // URP performs both PushBuiltinShaderConstantsXR and native late-latch marking for this exact target orientation.
            setup(command, camera, true, actualDepthTargetFlipped);
            if (!ReferenceEquals(xr, UniversalXr.GetValue(camera, null)))
                throw new NotSupportedException("Native depth stereo XR pass changed during camera setup.");
            recordingScope = (bool)RecordingScope.GetValue(xr, null); matrixPropertiesMarked = (bool)Marked.GetValue(xr, null);
            // These bits witness URP command preparation, not native support or physical matrix delivery.
            if (recordingScope && (!(bool)CanMark.GetValue(xr, null) || !matrixPropertiesMarked))
                throw new NotSupportedException("The current URP recording scope did not retain its native matrix-property marks for depth submission.");
            frame = Time.frameCount; cameraId = camera.camera.GetInstanceID(); flipped = actualDepthTargetFlipped; preparations++;
        }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object> {
            ["Receipt"] = receipt, ["Provider"] = "Pinned URP ScriptableRenderer.SetCameraMatrices raster path",
            ["NativeSetupCommandsRecorded"] = preparations, ["Frame"] = frame, ["CameraId"] = cameraId, ["DepthTargetFlipped"] = flipped,
            ["UrpRecordingScope"] = recordingScope, ["UrpMatrixPropertiesMarked"] = matrixPropertiesMarked,
            ["PrivateStereoBufferAllocated"] = false, ["ExtraXrRecordingCalls"] = 0,
            ["NativeLateLatchDeliveryQualified"] = false, ["RuntimeAdmissionAllowed"] = false
        };
    }
}
