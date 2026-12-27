using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMaterialPassSet
    {
        /// <summary>Selects a private retained-MONO five-stage directional caster for this exact resolved camera owner.</summary>
        /// <param name="artifact">Unmodified full private artifact and its original report-bound receipt.</param>
        /// <param name="featureStates">Complete original shadow feature domain, explicitly selecting SHADOWS_DEPTH.</param>
        /// <param name="hardwareTier">Exact retained native tier annotation; no tier is inferred.</param>
        /// <param name="getMemberObject">The same exact serialized-member getter used to resolve this camera family.</param>
        /// <returns>A borrowed selection to attach explicitly to this camera registration and its original Mesh/slot.</returns>
        /// <remarks>Does not change the camera set, source Material, Shader or renderer. Retain the artifact, member getter,
        /// original/private Shader, Material and Mesh until registration IsReleased. Only actual one-through-four-cascade directional
        /// zero-effective-bias scheduling is supported. Native words, workload, patch delivery and pixels remain unverified.</remarks>
        /// <exception cref="ArgumentNullException">The artifact, states or getter is null.</exception>
        /// <exception cref="InvalidDataException">Receipt, selected tuple or exact native owners disagree.</exception>
        /// <exception cref="NotSupportedException">The camera family or a required input lacks this producer.</exception>
        public PreviewRetainedMonoTessellationShadowCasterSelection SelectRetainedMonoTessellationShadowCaster(
            PreviewRetainedMonoTessellationShadowArtifact artifact, IReadOnlyDictionary<string, bool> featureStates,
            int hardwareTier, Func<long, UnityEngine.Object> getMemberObject)
            => new PreviewRetainedMonoTessellationShadowCasterSelection(this, artifact, featureStates, hardwareTier, getMemberObject);
    }

    /// <summary>Exact report/tuple/private Shader association sharing an existing five-stage camera registration.</summary>
    /// <remarks>Borrowed owners remain live through registration release. This supplies current preview semantics and
    /// a bytecode-bound ProjectionParams.x permission, never historical native buffer words or general admission.</remarks>
    public sealed class PreviewRetainedMonoTessellationShadowCasterSelection
    {
        internal readonly PreviewMaterialPassSet CameraPasses;
        internal readonly PreviewRetainedMonoTessellationShadowMetadata Metadata;
        internal readonly Func<long, UnityEngine.Object> Getter;
        internal readonly Shader OriginalShader, PrivateShader;
        internal readonly long MaterialPathId;
        internal readonly string SourceLightMode;
        internal readonly string[] SelectedKeywords, LocalKeywords, GlobalKeywords;
        internal PreviewRetainedMonoTessellationShadowCasterSelection(PreviewMaterialPassSet passes,
            PreviewRetainedMonoTessellationShadowArtifact artifact, IReadOnlyDictionary<string, bool> states,
            int hardwareTier, Func<long, UnityEngine.Object> getter)
        {
            if (artifact == null || states == null || getter == null) throw new ArgumentNullException();
            if (passes?.Contracts.Length != 1 || !passes.Source || !passes.Contracts[0].UsesTessellationGeometry
                || !Equals(passes.Contracts[0].TessellationGeometryGetter, getter))
                throw new NotSupportedException("Retained-MONO tessellation shadows require the exact resolved five-stage camera family and member getter.");
            var contract = passes.Contracts[0]; contract.MaterialPassSelection.Validate(passes.Source);
            contract.ValidateTessellationGeometryOwner(passes.Source);
            if (!states.TryGetValue("SHADOWS_DEPTH", out bool depth) || !depth
                || !states.TryGetValue("SHADOWS_CUBE", out bool cube) || cube)
                throw new NotSupportedException("Retained-MONO tessellation scheduling requires explicit directional SHADOWS_DEPTH without SHADOWS_CUBE.");
            CameraPasses = passes; Receipt = artifact.Receipt; Getter = getter;
            byte[] bytes = artifact.CopyBytes(); Receipt.ValidateArchive(bytes, contract.Report);
            Programs = Receipt.SelectPrograms(states, hardwareTier);
            var original = getter(Receipt.ShaderPathId) as Shader; var native = getter(Receipt.DerivedShaderPathId) as Shader;
            var owner = contract.NativeMaterialOwner(passes.Source);
            if (!owner.HasValue || !Receipt.SourceMaterialSha256.ContainsKey(owner.Value)
                || getter(owner.Value) != passes.Source || !original || original != passes.Source.shader || !native || native == original)
                throw new InvalidDataException("Retained-MONO tessellation shadows lost their exact original/private Shader or stored Material owner.");
            MaterialPathId = owner.Value; OriginalShader = original; PrivateShader = native;
            SourceLightMode = contract.NativePassLayouts[0][Receipt.PassIndex].LightMode;
            Metadata = PreviewMonoShaderContract.ReadRetainedMonoTessellationShadowMetadata(bytes, contract, Receipt, Programs);
            LocalKeywords = Receipt.Stages.SelectMany(stage => stage.LocalKeywords).Distinct(StringComparer.Ordinal).ToArray();
            GlobalKeywords = Receipt.Stages.SelectMany(stage => stage.GlobalKeywords).Distinct(StringComparer.Ordinal).ToArray();
            SelectedKeywords = Programs.Stages.SelectMany(stage => stage.GlobalKeywords.Concat(stage.LocalKeywords))
                .Concat(new[] { SupportContract.Keyword }).Distinct(StringComparer.Ordinal).ToArray();
            ValidateOwners();
        }
        /// <summary>Exact full-archive source/private lineage; composition retains this receipt separately.</summary>
        public PreviewRetainedMonoTessellationShadowReceipt Receipt { get; }
        /// <summary>Complete unique retained-MONO VS/HS/DS/GS/PS tuple for the explicit selectors and tier.</summary>
        public PreviewRetainedMonoShadowTuple Programs { get; }
        /// <summary>True after complete repaired-chain read coverage restricts ProjectionParams to x.</summary>
        public bool ProjectionParamsXOnly => true;
        /// <summary>Always false; native patch execution and original buffer words remain separate obligations.</summary>
        public bool RuntimeAdmissionAllowed => false;

        internal void ValidateOwners()
        {
            var contract = CameraPasses.Contracts[0];
            contract.MaterialPassSelection.Validate(CameraPasses.Source); contract.ValidateTessellationGeometryOwner(CameraPasses.Source);
            if (!OriginalShader || !PrivateShader || !CameraPasses.Source || CameraPasses.Source.shader != OriginalShader
                || Getter(Receipt.ShaderPathId) != OriginalShader || Getter(Receipt.DerivedShaderPathId) != PrivateShader
                || Getter(MaterialPathId) != CameraPasses.Source || contract.NativeMaterialOwner(CameraPasses.Source) != MaterialPathId
                || PrivateShader.name != Receipt.NativeShaderName || !PrivateShader.isSupported
                || contract.NativePassLayouts.Length != 1 || PrivateShader.subshaderCount != 1
                || PrivateShader.GetPassCountInSubshader(0) != Receipt.OriginalPassCount || PrivateShader.passCount != Receipt.OriginalPassCount)
                throw new NotSupportedException("Retained-MONO tessellation shadow native owners or complete primary pass layout changed.");
            var tag = new ShaderTagId("LightMode");
            for (int pass = 0; pass < Receipt.OriginalPassCount; pass++)
            {
                string expected = pass == Receipt.PassIndex ? Receipt.NativeLightMode
                    : contract.NativePassLayouts[0][pass].LightMode;
                if (!string.Equals(PrivateShader.FindPassTagValue(0, pass, tag).name ?? "", expected, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(PrivateShader.FindPassTagValue(pass, tag).name ?? "", expected, StringComparison.OrdinalIgnoreCase))
                    throw new NotSupportedException("Retained-MONO tessellation shadow lost its complete native primary/active pass sequence.");
            }
        }
    }

    internal sealed class PreviewRetainedMonoTessellationShadowMetadata
    {
        internal PreviewRetainedMonoShadowMetadata.Buffer[] Buffers;
        internal IReadOnlyDictionary<string, string[]> BindingNames;
        internal HashSet<string> NativeMaterialGroups;
        internal int[] Channels;
        internal IReadOnlyDictionary<int, PreviewVertexInputLivenessProof.Evidence> UnconsumedChannels;
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal static PreviewRetainedMonoTessellationShadowMetadata ReadRetainedMonoTessellationShadowMetadata(byte[] bytes,
            PreviewMonoShaderContract camera, PreviewRetainedMonoTessellationShadowReceipt receipt, PreviewRetainedMonoShadowTuple tuple)
        {
            var manager = new AssetsManager();
            try
            {
                var raw = OriginalContentArchive.Read(bytes, 256 * 1024 * 1024, 4096);
                int index = raw.FindIndex(member => member.Name == receipt.SerializedFile);
                var bundle = manager.LoadBundleFile(new MemoryStream(bytes, false), "retained-mono-shadow-inputs", true);
                var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                var tree = manager.GetBaseField(assets, assets.file.GetAssetsOfType(AssetClassID.Shader).Single(info => info.PathId == receipt.ShaderPathId));
                var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
                Require(HasNoNonModifiableTextures(tree) && tuple.Stages.All(stage => stage.NativeTextures.Count == 0 && stage.InlineSamplers.Count == 0),
                    "Retained-MONO tessellation shadow requires a texture-free complete stage tuple without immutable overrides.");
                Require(tuple.Stages.Select(stage => stage.Stage).SequenceEqual(new[] { 1, 3, 4, 2, 0 })
                    && tuple.Stages.All(stage => !stage.Plan.Stereo && stage.Plan.StereoBuffer == null && stage.Plan.BaseBuffer == null
                        && stage.Plan.StructuredBufferRegister == null && stage.Plan.Buffers.All(buffer => !buffer.PreserveOriginalView && buffer.ElementStrideRows == 0)),
                    "Retained-MONO tessellation shadow requires unchanged bounded native groups without view/instance services.");
                var buffers = new List<PreviewRetainedMonoShadowMetadata.Buffer>(); var materialGroups = new HashSet<string>(StringComparer.Ordinal);
                foreach (var group in tuple.Stages.SelectMany(stage => stage.NativeBuffers).GroupBy(buffer => buffer.Layout.SourceBufferName, StringComparer.Ordinal))
                {
                    int size = group.First().Layout.ByteSize;
                    Require(size > 0 && size <= 65536 && size % 16 == 0 && group.All(buffer => buffer.Layout.ByteSize == size && !buffer.ContainsAdaptedInt32Eye),
                        "Retained-MONO tessellation native stage groups disagree in extent or contain adapted eyes.");
                    var fields = group.SelectMany(buffer => buffer.Layout.Members).Select(member => member.Parameter)
                        .GroupBy(field => field.Semantic, StringComparer.Ordinal).Select(duplicates => {
                            var first = duplicates.First();
                            Require(duplicates.All(field => SameRetainedShadowField(first, field)), "Retained-MONO tessellation field layouts disagree across stages.");
                            return first;
                        }).OrderBy(field => field.ByteOffset).ToArray();
                    var material = new Buffer { Name = group.Key, Bytes = size, Fields = fields.Select(field => new Field {
                        Name = field.Semantic, Offset = field.ByteOffset, Components = field.ComponentCount, Rows = field.MatrixRows,
                        ArraySize = field.ArrayCount, Count = Math.Max(1, field.ArrayCount), Type = (int)field.NumericType }).ToArray() };
                    if (IsNativeAuthoredMaterialGroup(material, properties)) materialGroups.Add(group.Key);
                    else Require(fields.Length != 0 && fields.All(field => !properties.ContainsKey(field.Semantic)
                        && (SupportedRetainedShadowField(group.Key, size, field, properties)
                            || group.Key == "UnityPerCamera" && size == 144 && field.Semantic == "_ProjectionParams"
                                && field.ByteOffset == 80 && field.ComponentCount == 4 && field.MatrixRows == 0
                                && field.ArrayCount == 0 && field.NumericType == UnityShaderNumericType.Float32)),
                        "Retained-MONO tessellation shadow has no current input producer for " + group.Key + ".");
                    Require(fields.Zip(fields.Skip(1), (left, right) => left.ByteOffset + 4 * left.ComponentCount * Math.Max(1, left.MatrixRows) <= right.ByteOffset).All(value => value),
                        "Retained-MONO tessellation native field union overlaps.");
                    buffers.Add(new PreviewRetainedMonoShadowMetadata.Buffer { Name = group.Key, Bytes = size, Fields = fields });
                }
                Require(materialGroups.Count != 0 && materialGroups.All(camera.RetainsNativeMaterialBuffer),
                    "Retained-MONO tessellation shadow lost the camera family's exact Unity-owned authored native groups.");
                var supplied = new HashSet<string>(buffers.Where(buffer => !materialGroups.Contains(buffer.Name)).SelectMany(buffer => buffer.Fields)
                    .Select(field => field.Semantic), StringComparer.Ordinal);
                var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Where(info => receipt.SourceMaterialSha256.ContainsKey(info.PathId))
                    .Select(info => manager.GetBaseField(assets, info)).ToArray();
                RequireStoredUnexposedInputAbsence(owners, supplied);

                // Full-chain replay binds the permission to exact selected executable bytes, including all Hull phases.
                // Only ProjectionParams.x is supplied; no near/far meaning is assigned to unread lanes.
                var constrained = tuple.Stages.Select(stage => {
                    var plan = stage.Plan;
                    var masks = stage.NativeBuffers.Where(buffer => buffer.Layout.SourceBufferName == "UnityPerCamera")
                        .SelectMany(buffer => buffer.Layout.Members.Where(member => member.Parameter.Semantic == "_ProjectionParams")
                            .Select(member => new { buffer.Register, Row = member.Parameter.ByteOffset / 16 })).ToArray();
                    var native = plan.Buffers.Select(buffer => new Original2021Buffer(buffer.Register, buffer.Rows,
                        buffer.ReadableMasks.Select((mask, row) => masks.Any(field => field.Register == buffer.Register && field.Row == row) ? mask & 1 : mask),
                        buffer.ElementStrideRows, buffer.PreserveOriginalView));
                    return new OriginalSpiPipelineStagePlan(plan.Stage, plan.Stereo, native, plan.Textures, plan.Samplers,
                        plan.StereoBuffer, plan.StereoBanks, plan.BaseBuffer, plan.StructuredBufferRegister, plan.StructuredBufferByteStride);
                }).ToArray();
                var coverage = D3D11OriginalSpiPipelineSource.ValidateLink(tuple.Stages.Select(stage => stage.DerivedCode).ToArray(), constrained, out var reports);
                Require(coverage.Success, "Retained-MONO tessellation shadow ProjectionParams.x coverage cannot replay: " + string.Join("; ", coverage.Diagnostics));
                var vertex = tuple.Stages[0];
                var channels = Items(Get(vertex.Record, "m_Channels"), "m_Channels").Select(channel => Number(channel, "source")).Distinct().ToArray();
                var unconsumed = PreviewVertexInputLivenessProof.ReadTessellation(vertex.OriginalCode, vertex.Record,
                    reports[1].OriginalInputs, reports[2].OriginalInputs, tuple.Stages.Select(stage => new {
                        stage.Stage, stage.OriginalProgramIndex, stage.SourceDxbcSha256, stage.DerivedDxbcSha256 }).ToArray(), geometry: true);
                return new PreviewRetainedMonoTessellationShadowMetadata { Buffers = buffers.ToArray(), NativeMaterialGroups = materialGroups,
                    BindingNames = buffers.Where(buffer => !materialGroups.Contains(buffer.Name)).ToDictionary(buffer => buffer.Name,
                        buffer => RetainedShadowBindingNames(tuple.Stages.SelectMany(stage => stage.BufferAliases), buffer), StringComparer.Ordinal),
                    Channels = channels, UnconsumedChannels = unconsumed };
            }
            finally { manager.UnloadAll(); }
        }
    }

    public sealed partial class PreviewMonoShaderRegistration
    {
        /// <summary>Attaches a selected five-stage retained-MONO caster to its existing exact static camera draw.</summary>
        /// <param name="selection">Receipt-bound shadow selection created from this registration's resolved camera set.</param>
        /// <param name="renderer">Exact existing camera MeshRenderer; authored slots and cast state stay unchanged.</param>
        /// <param name="mesh">Its unchanged original Mesh, with consumed control-point channels and triangle submesh.</param>
        /// <param name="materialSlot">Exact original Material-array slot.</param>
        /// <param name="submesh">Exact existing camera draw submesh; no Mesh or patch stream is generated.</param>
        /// <remarks>Call outside rendering on the creating thread. Two owned Materials and separate slice buffers are retired
        /// with this registration; retain borrowed archive/native owners until IsReleased. This does not bound shader-driven workload.</remarks>
        /// <exception cref="ArgumentNullException">The selection, renderer or Mesh is null.</exception>
        /// <exception cref="InvalidOperationException">The registration is disposed, the slot is already attached, or rendering is active.</exception>
        /// <exception cref="NotSupportedException">Exact camera/renderer/slot/Mesh ownership or native input support differs.</exception>
        public void AttachRetainedMonoTessellationShadowCaster(PreviewRetainedMonoTessellationShadowCasterSelection selection,
            MeshRenderer renderer, Mesh mesh, int materialSlot, int submesh)
        {
            if (selection == null || !renderer || !mesh) throw new ArgumentNullException();
            if (selection.Receipt.UsesNativeBuiltInBindings)
                throw new NotSupportedException("Native built-in artifacts require AttachNativeTessellationShadowCaster.");
            owner.CheckMutation();
            if (disposed) throw new ObjectDisposedException(nameof(PreviewMonoShaderRegistration));
            var passes = selection.CameraPasses;
            var selected = draws.Where(draw => draw.Renderer == renderer && draw.Slot == materialSlot && draw.Submesh == submesh
                && draw.Source == passes.Source && ReferenceEquals(draw.Bindings?.Contract, passes.Contracts[0])).ToArray();
            if (!diagnosticInputs || selected.Length != 1 || selected[0].State.Mesh != mesh)
                throw new NotSupportedException("Retained-MONO tessellation shadow requires the exact registered camera draw, original Mesh, Material slot and submesh.");
            if (retainedMonoShadows.Any(shadow => shadow.CameraDraw == selected[0]))
                throw new InvalidOperationException("This exact registered camera slot already owns a retained-MONO shadow caster.");
            owner.ValidateTessellationDevice(geometryRasterizer: true);
            var inputs = new PreviewRetainedMonoTessellationShadowInputs(selection, selected[0], owner);
            retainedMonoShadows.Add(inputs);
            try { inputs.Initialize(); owner.RetainedMonoShadowAttached(this); }
            catch { inputs.Retire(); owner.OwnRetiredShadow(inputs); retainedMonoShadows.Remove(inputs); throw; }
        }

        /// <summary>Attaches an exact complete original single-Material renderer to URP's native shadow scheduling.</summary>
        /// <param name="selection">Native-built-in artifact selected by this registration's existing camera family.</param>
        /// <param name="renderer">Unmodified original complete MeshRenderer.</param>
        /// <param name="mesh">Its unchanged original single-submesh Mesh.</param>
        /// <remarks>Call outside rendering on the creating thread. One owned ShadowsOnly companion and Material are retired
        /// with this registration. Retain borrowed source/archive/getter owners until IsReleased. Unsupported actual lighting
        /// disables the companion while preserving the camera registration. No original draw, bounds or receive state changes.</remarks>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="InvalidOperationException">The registration is disposed, already attached, or rendering is active.</exception>
        /// <exception cref="NotSupportedException">The exact full original renderer or native-built-in association differs.</exception>
        public void AttachNativeTessellationShadowCaster(PreviewRetainedMonoTessellationShadowCasterSelection selection,
            MeshRenderer renderer, Mesh mesh)
        {
            if (selection == null || !renderer || !mesh) throw new ArgumentNullException();
            owner.CheckMutation();
            if (disposed) throw new ObjectDisposedException(nameof(PreviewMonoShaderRegistration));
            var passes = selection.CameraPasses;
            var selected = draws.Where(draw => draw.Renderer == renderer && draw.Slot == 0 && draw.Submesh == 0
                && draw.Source == passes.Source && ReferenceEquals(draw.Bindings?.Contract, passes.Contracts[0])).ToArray();
            if (!diagnosticInputs || !selection.Receipt.UsesNativeBuiltInBindings || selected.Length != 1
                || selected[0].State.Mesh != mesh || mesh.subMeshCount != 1 || renderer.sharedMaterials.Length != 1)
                throw new NotSupportedException("Native shadows require the complete registered original single-Material MeshRenderer and exact camera association.");
            if (retainedMonoShadows.Any(shadow => shadow.CameraDraw == selected[0]))
                throw new InvalidOperationException("This complete renderer already owns a retained-MONO caster.");
            owner.ValidateTessellationDevice(geometryRasterizer: true);
            var inputs = new PreviewNativeTessellationShadowInputs(selection, selected[0], owner);
            retainedMonoShadows.Add(inputs);
            try { inputs.Initialize(); owner.RetainedMonoShadowAttached(this); }
            catch { inputs.Retire(); owner.OwnRetiredShadow(inputs); retainedMonoShadows.Remove(inputs); throw; }
        }

    }
}
