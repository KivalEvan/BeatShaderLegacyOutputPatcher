using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    // Borrowed original getters only. No Material/renderer replacement, enabled
    // state change, native allocation, variant choice or drawing happens here.
    internal sealed class PreviewOriginalOpaqueDepthOwner : IDisposable
    {
        internal readonly PreviewOriginalOpaqueDepthPrograms Programs;
        internal readonly MeshRenderer Renderer;
        internal readonly MeshFilter Filter;
        internal readonly Mesh Mesh;
        internal readonly Material Material;
        internal readonly Shader SourceShader, DepthShader;
        internal readonly int Slot;
        internal readonly KeyValuePair<string, bool>[] RequiredGlobalStates, RequiredLocalStates;
        private readonly Func<long, Object> getter;
        private readonly long rendererId, filterId, meshId, materialId, shaderId, depthShaderId, gameObjectId;
        private readonly GameObject gameObject;
        private readonly Material[] materials;
        private readonly long[] materialIds;
        private readonly LightProbeUsage lightProbeUsage;
        private readonly bool enabled, receiveShadows, active;
        private readonly ShadowCastingMode casting;
        private readonly int layer, queue, rawQueue;
        private readonly uint renderingLayers;
        private readonly VertexAttributeDescriptor[] attributes;
        private readonly SubMeshDescriptor[] submeshes;
        private readonly int vertexCount;
        private readonly IndexFormat indexFormat;
        private readonly string[] storedKeywords;
        private readonly PreviewSourceControlGeometryMesh originalMesh;
        private readonly PreviewNativePassProjection sourcePass, depthPass;
        private readonly IReadOnlyDictionary<string, float> rasterProperties;
        internal readonly PreviewNativeShaderPropertyLookup Properties;
        private bool disposed;
        private PreviewOriginalOpaqueDepthPreviewSource previewSource;
        private PreviewOriginalOpaqueDepthPreview preview;
        internal MeshRenderer DrawRenderer => preview?.Renderer ?? Renderer;
        internal bool AllowsManualRenderer => preview == null ? !Renderer.forceRenderingOff : preview.OwnsSuppressedRenderer(DrawRenderer);
        internal void PreparePreviewSource(PreviewOriginalOpaqueDepthPreviewSource source)
        {
            if (disposed || previewSource != null || source == null || source.SelectedSource != Renderer)
                throw new InvalidOperationException("Original depth preview source is not this exact original owner.");
            source.Validate(); previewSource = source;
        }
        internal PreviewOriginalOpaqueDepthPreview CreatePreview()
        {
            if (disposed || preview != null || previewSource == null)
                throw new InvalidOperationException("Original depth owner has no unused complete preview-source receipt.");
            return new PreviewOriginalOpaqueDepthPreview(previewSource);
        }
        internal void BindPreview(PreviewOriginalOpaqueDepthPreview owned)
        {
            if (disposed || preview != null || owned == null || !ReferenceEquals(owned.Source, previewSource))
                throw new InvalidOperationException("Original depth preview was not created for this exact owner.");
            owned.Validate(); preview = owned;
        }

        internal PreviewOriginalOpaqueDepthOwner(PreviewOriginalOpaqueDepthPrograms programs,
            ShaderConversionReport report, PreviewMonoShaderContract sourceContract, PreviewMonoShaderContract depthContract,
            long gameObjectId, long rendererId, long filterId, long meshId, long materialId, long depthShaderId,
            int slot, long[] authoredMaterialIds, int authoredLightProbeUsage, bool authoredEnabled, bool authoredReceiveShadows, int authoredCasting, bool authoredActive,
            int authoredLayer, uint authoredRenderingLayers, int authoredVertexCount, int authoredSubmeshCount,
            IReadOnlyDictionary<string, float> rasterProperties, string[] storedKeywords, PreviewSourceControlGeometryMesh originalMesh, Func<long, Object> getter)
        {
            if (programs == null || report == null || getter == null) throw new ArgumentNullException();
            Programs = programs; this.getter = getter; Slot = slot; this.originalMesh = originalMesh ?? throw new ArgumentNullException(nameof(originalMesh)); this.rasterProperties = rasterProperties;
            RequiredGlobalStates = programs.RequiredGlobalStates.ToArray();
            RequiredLocalStates = programs.RequiredLocalStates.ToArray();
            this.storedKeywords = (string[])storedKeywords.Clone();
            this.gameObjectId = gameObjectId; this.rendererId = rendererId; this.filterId = filterId; this.meshId = meshId;
            this.materialId = materialId; shaderId = report.ShaderPathId; this.depthShaderId = depthShaderId;
            gameObject = getter(gameObjectId) as GameObject; Renderer = getter(rendererId) as MeshRenderer;
            Filter = getter(filterId) as MeshFilter; Mesh = getter(meshId) as Mesh; Material = getter(materialId) as Material;
            SourceShader = getter(shaderId) as Shader; DepthShader = getter(depthShaderId) as Shader;
            if (!gameObject || !Renderer || !Filter || !Mesh || !Material || !SourceShader || !DepthShader
                || SourceShader == DepthShader || Material.shader != SourceShader || Renderer.gameObject != gameObject
                || Filter.gameObject != gameObject || Filter.sharedMesh != Mesh || Renderer.GetComponent<MeshFilter>() != Filter
                || Renderer.additionalVertexStreams || Renderer.enlightenVertexStream || Renderer.isPartOfStaticBatch
                || Renderer.enabled != authoredEnabled || Renderer.receiveShadows != authoredReceiveShadows
                || (int)Renderer.shadowCastingMode != authoredCasting || gameObject.activeSelf != authoredActive
                || gameObject.layer != authoredLayer || Renderer.renderingLayerMask != authoredRenderingLayers
                || Mesh.vertexCount != authoredVertexCount || Mesh.subMeshCount != authoredSubmeshCount
                || Material.rawRenderQueue != programs.SourceMaterialCustomRenderQueue || Material.enableInstancing)
                throw new NotSupportedException("Depth owner lost an exact original component, Mesh/Material/Shader getter or authored render state.");
            materials = Renderer.sharedMaterials; materialIds = (long[])authoredMaterialIds.Clone();
            lightProbeUsage = (LightProbeUsage)authoredLightProbeUsage;
            if (!materials.SequenceEqual(materialIds.Select(id => id == 0 ? null : getter(id) as Material)) || Renderer.lightProbeUsage != lightProbeUsage)
                throw new NotSupportedException("Depth owner changed a stored Material-array entry or original probe usage.");
            if (slot < 0 || slot >= materials.Length || slot >= Mesh.subMeshCount || materials[slot] != Material
                || !Material.shaderKeywords.OrderBy(name => name, StringComparer.Ordinal).SequenceEqual(this.storedKeywords))
                throw new NotSupportedException("Depth owner differs from the stored complete Material array/slot or keywords.");
            enabled = authoredEnabled; receiveShadows = authoredReceiveShadows; active = authoredActive;
            casting = Renderer.shadowCastingMode; layer = authoredLayer; renderingLayers = authoredRenderingLayers;
            queue = Material.renderQueue; rawQueue = Material.rawRenderQueue;
            if (queue < RenderQueueRange.opaque.lowerBound || queue > RenderQueueRange.opaque.upperBound)
                throw new NotSupportedException("Actual native effective Material queue is outside the opaque depth domain.");
            attributes = Mesh.GetVertexAttributes(); vertexCount = Mesh.vertexCount; indexFormat = Mesh.indexFormat;
            submeshes = Enumerable.Range(0, Mesh.subMeshCount).Select(Mesh.GetSubMesh).ToArray();
            if (submeshes[slot].topology != MeshTopology.Triangles)
                throw new NotSupportedException("Opaque depth owner requires its original triangle submesh.");
            Properties = new PreviewNativeShaderPropertyLookup(SourceShader);
            sourcePass = PreviewNativePassProjection.CreateMetadata(SourceShader, sourceContract);
            try { depthPass = PreviewNativePassProjection.CreateMetadata(DepthShader, depthContract); Validate(); }
            catch { sourcePass.Dispose(); depthPass?.Dispose(); throw; }
        }

        internal void Validate()
        {
            if (disposed || !gameObject || !Renderer || !Filter || !Mesh || !Material || !SourceShader || !DepthShader
                || getter(gameObjectId) != gameObject || getter(rendererId) != Renderer || getter(filterId) != Filter
                || getter(meshId) != Mesh || getter(materialId) != Material || getter(shaderId) != SourceShader
                || getter(depthShaderId) != DepthShader || Material.shader != SourceShader || Filter.sharedMesh != Mesh
                || Renderer.gameObject != gameObject || Filter.gameObject != gameObject || Renderer.GetComponent<MeshFilter>() != Filter
                || !Renderer.sharedMaterials.SequenceEqual(materials) || Renderer.HasPropertyBlock() || Renderer.lightProbeUsage != lightProbeUsage
                || !materials.SequenceEqual(materialIds.Select(id => id == 0 ? null : getter(id) as Material))
                || Renderer.additionalVertexStreams || Renderer.enlightenVertexStream || Renderer.isPartOfStaticBatch
                || Renderer.enabled != enabled || Renderer.receiveShadows != receiveShadows || Renderer.shadowCastingMode != casting
                || gameObject.activeSelf != active || gameObject.layer != layer || Renderer.renderingLayerMask != renderingLayers
                || Material.enableInstancing || Material.renderQueue != queue || Material.rawRenderQueue != rawQueue
                || Mesh.vertexCount != vertexCount || Mesh.indexFormat != indexFormat || Mesh.subMeshCount != submeshes.Length
                || !Mesh.GetVertexAttributes().SequenceEqual(attributes)
                || !Enumerable.Range(0, submeshes.Length).Select(Mesh.GetSubMesh).SequenceEqual(submeshes)
                || !Material.shaderKeywords.OrderBy(name => name, StringComparer.Ordinal).SequenceEqual(storedKeywords))
                throw new NotSupportedException("Original depth owner, complete Mesh/slot, selector or authored renderer state changed.");
            originalMesh.Validate(Renderer, Mesh, Slot, Slot);
            preview?.Validate();
            sourcePass.Validate(); depthPass.Validate();
            int nativeSourcePass = sourcePass.NativePrimaryPass(Programs.SourcePass);
            if (!string.Equals(sourcePass.NativePrimaryMode(nativeSourcePass), Programs.SourceLightMode, StringComparison.OrdinalIgnoreCase)
                || !Material.GetShaderPassEnabled(Programs.SourceLightMode)
                || !Material.GetShaderPassEnabled(Material.GetPassName(nativeSourcePass)))
                throw new NotSupportedException("The exact active original source role is disabled or no longer selected.");
            foreach (var state in rasterProperties)
            {
                int index = Properties.GetIndex(state.Key); var type = SourceShader.GetPropertyType(index);
                if ((type != ShaderPropertyType.Float && type != ShaderPropertyType.Range) || Material.GetFloat(state.Key) != state.Value)
                    throw new NotSupportedException("Actual native raster-state property differs from effective serialized state: " + state.Key);
            }
            foreach (var buffer in Programs.VertexBuffers)
                if (!Material.GetConstantBuffer(buffer.Layout.SourceBufferName).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Depth input adaptation cannot replace an authored native constant-buffer override: " + buffer.Layout.SourceBufferName);
        }

        // Read current effective selectors only; never toggle a source keyword or
        // choose another tuple when native engine feature selection is different.
        internal void ValidateCurrentSelectors()
        {
            Validate();
            foreach (var scope in new[] { Programs.RequiredGlobalStates, Programs.RequiredLocalStates })
            foreach (var item in scope)
            {
                var keyword = SourceShader.keywordSpace.FindKeyword(item.Key);
                bool local = Programs.RequiredLocalStates.ContainsKey(item.Key);
                if (!keyword.isValid || keyword.isOverridable == local
                    || (Material.IsKeywordEnabled(keyword) || keyword.isOverridable && Shader.IsKeywordEnabled(item.Key)) != item.Value)
                    throw new NotSupportedException("Actual native feature selection does not own the exact retained depth tuple: " + item.Key);
            }
            foreach (string name in new[] { SupportContract.Keyword, "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON" })
                if (Material.IsKeywordEnabled(name) || Shader.IsKeywordEnabled(name))
                    throw new NotSupportedException("Depth tuple has an unqualified compatibility/stereo/object selector: " + name);
        }
        internal int NativeDepthPass { get { Validate(); return depthPass.NativePrimaryPass(Programs.PrivatePass); } }
        internal int EffectiveQueue => queue;
        internal bool AuthoredReceiveShadows => receiveShadows;
        internal bool NativeVariantExecutionQualified => false;
        internal bool RuntimeAdmissionAllowed => false;
        public void Dispose() { if (disposed) return; disposed = true; sourcePass.Dispose(); depthPass.Dispose(); preview = null; previewSource = null; }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        // Called by the receipt-aware full-consumer plan after checking its live
        // lease identity. Its getter rechecks that ownership on every access.
        internal static PreviewOriginalOpaqueDepthOwner BindOriginalOpaqueDepthOwner(byte[] originalArtifact,
            ShaderConversionReport report, PreviewOriginalOpaqueDepthPrograms programs, long rendererId, int slot,
            long depthShaderId, long expectedMaterialPathId, Func<long, Object> getStoredOwner)
            => BindOriginalOpaqueDepthOwner(originalArtifact, report, programs, rendererId, slot, depthShaderId, expectedMaterialPathId, getStoredOwner, false);

        internal static PreviewOriginalOpaqueDepthOwner BindOriginalOpaqueDepthOwner(byte[] originalArtifact,
            ShaderConversionReport report, PreviewOriginalOpaqueDepthPrograms programs, long rendererId, int slot,
            long depthShaderId, long expectedMaterialPathId, Func<long, Object> getStoredOwner, bool preparePreview)
            => WithMaterialTree(originalArtifact, report, (tree, assets, manager) =>
            {
                Require(string.Equals(programs.SourceLightMode, "ForwardBase", StringComparison.OrdinalIgnoreCase),
                    "This original depth owner is bound to the existing ForwardBase camera role; other source roles need their own scheduling proof.");
                Require(programs.SourceSubshader == 0 && programs.SourceShaderSha256 == PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness))
                    && programs.DerivedShaderSha256 == PreviewCameraCaptureArtifact.Hash(programs.ShaderBytes),
                    "Depth native owner source/private Shader lineage differs from its exact emitter receipt.");
                AssetTypeValueField ObjectTree(long id, AssetClassID type)
                {
                    var info = assets.file.AssetInfos.SingleOrDefault(item => item.PathId == id);
                    Require(info != null && info.GetTypeId(assets.file) == (int)type, "Depth owner lacks an exact local typed object: " + id);
                    return manager.GetBaseField(assets, info);
                }
                long Pointer(AssetTypeValueField pointer)
                { Require(Number(pointer, "m_FileID") == 0 && Get(pointer, "m_PathID").AsLong != 0, "Depth owner requires an exact local non-null pointer."); return Get(pointer, "m_PathID").AsLong; }
                var renderer = ObjectTree(rendererId, AssetClassID.MeshRenderer);
                long goId = Pointer(Get(renderer, "m_GameObject")); var go = ObjectTree(goId, AssetClassID.GameObject);
                var components = Items(go, "m_Component").Select(item => Pointer(Get(item, "component"))).ToArray();
                Require(components.Contains(rendererId), "Depth Renderer is not owned by its stored GameObject.");
                var filters = components.Where(id => assets.file.AssetInfos.Single(info => info.PathId == id).GetTypeId(assets.file) == (int)AssetClassID.MeshFilter).ToArray();
                Require(filters.Length == 1, "Depth owner needs its unique stored MeshFilter.");
                var filter = ObjectTree(filters[0], AssetClassID.MeshFilter);
                Require(Pointer(Get(filter, "m_GameObject")) == goId, "Depth MeshFilter has another stored GameObject.");
                long meshId = Pointer(Get(filter, "m_Mesh")); var mesh = ObjectTree(meshId, AssetClassID.Mesh);
                var materials = Items(renderer, "m_Materials"); Require(slot >= 0 && slot < materials.Count, "Depth Material slot is absent.");
                var materialIds = materials.Select(pointer =>
                { Require(Number(pointer, "m_FileID") == 0, "Depth complete Material array requires exact local getter ownership."); return Get(pointer, "m_PathID").AsLong; }).ToArray();
                foreach (long id in materialIds.Where(id => id != 0)) ObjectTree(id, AssetClassID.Material);
                long materialId = Pointer(materials[slot]);
                Require(materialId == expectedMaterialPathId, "Depth renderer slot has another exact receipt Material identity.");
                var material = ObjectTree(materialId, AssetClassID.Material);
                Require(!assets.file.AssetInfos.Any(info => info.PathId == depthShaderId), "Depth private Shader ID collides with an original full-consumer object.");
                Require(Pointer(Get(material, "m_Shader")) == report.ShaderPathId
                    && PreviewCameraCaptureArtifact.Hash(material.WriteToByteArray(assets.file.Header.Endianness)) == programs.SourceMaterialSha256,
                    "Depth owner has another exact stored Material/Shader association.");
                var saved = Get(material, "m_SavedProperties");
                var savedNames = new HashSet<string>(new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }
                    .Where(bank => saved.Children.Any(child => child.FieldName == bank)).SelectMany(bank => Items(saved, bank))
                    .Select(entry => Get(entry, "first").AsString), StringComparer.Ordinal);
                Require(!programs.VertexBuffers.Where(buffer => buffer.Layout.SourceBufferName != "$Globals")
                    .SelectMany(buffer => buffer.Layout.Members).Any(member => savedNames.Contains(member.Parameter.Semantic)),
                    "Current depth inputs cannot replace saved unexposed original Material values.");
                var privateReader = new AssetsFileReader(new MemoryStream(programs.ShaderBytes, false)) { BigEndian = assets.file.Header.Endianness };
                AssetTypeValueField derived;
                try { derived = tree.TemplateField.MakeValue(privateReader, 0); } finally { privateReader.Dispose(); }
                Require(derived.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(programs.ShaderBytes), "Depth private Shader cannot roundtrip exactly.");
                var sourceState = Get(Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[programs.SourcePass], "m_State");
                var stateProperties = new Dictionary<string, float>(StringComparer.Ordinal);
                foreach (var resolved in programs.EffectiveRasterState)
                {
                    var value = sourceState;
                    foreach (string segment in resolved.Key.Split('.')) value = Get(value, segment);
                    string name = Get(value, "name").AsString;
                    if (string.IsNullOrEmpty(name) || name == "<noninit>") continue;
                    Require(!stateProperties.TryGetValue(name, out float prior) || prior == resolved.Value, "Depth raster property resolves inconsistently.");
                    stateProperties[name] = resolved.Value;
                }
                var originalMesh = ReadOriginalOpaqueDepthMesh(mesh, getStoredOwner(rendererId) as MeshRenderer,
                    getStoredOwner(materialId) as Material, getStoredOwner, rendererId, filters[0], meshId, slot, materialIds.Length);
                var owner = new PreviewOriginalOpaqueDepthOwner(programs, report,
                    OriginalDepthPassProjection(tree, report, programs.SourcePass), OriginalDepthPassProjection(derived, report, programs.PrivatePass),
                    goId, rendererId, filters[0], meshId, materialId, depthShaderId, slot, materialIds, Convert.ToInt32(Get(renderer, "m_LightProbeUsage").AsObject),
                    Get(renderer, "m_Enabled").AsBool, Convert.ToInt32(Get(renderer, "m_ReceiveShadows").AsObject) != 0, Convert.ToInt32(Get(renderer, "m_CastShadows").AsObject),
                    Get(go, "m_IsActive").AsBool, Convert.ToInt32(Get(go, "m_Layer").AsObject), Get(renderer, "m_RenderingLayerMask").AsUInt,
                    Convert.ToInt32(Get(Get(mesh, "m_VertexData"), "m_VertexCount").AsObject), Items(mesh, "m_SubMeshes").Count, stateProperties,
                    Get(material, "m_ShaderKeywords").AsString.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).OrderBy(name => name, StringComparer.Ordinal).ToArray(), originalMesh, getStoredOwner);
                try
                {
                    Require(owner.SourceShader.name == Get(Get(tree, "m_ParsedForm"), "m_Name").AsString
                        && owner.DepthShader.name == Get(Get(derived, "m_ParsedForm"), "m_Name").AsString,
                        "Depth owner native getter Shader names differ from authenticated payloads.");
                    if (preparePreview) owner.PreparePreviewSource(PreviewOriginalOpaqueDepthPreviewSource.Read(assets, manager, rendererId, getStoredOwner));
                    return owner;
                }
                catch { owner.Dispose(); throw; }
            });

        // Pass-layout projection only; this does not create a general shader
        // contract or authorize its deferred services/native execution.
        internal static PreviewMonoShaderContract OriginalDepthPassProjection(AssetTypeValueField tree,
            ShaderConversionReport report, int passIndex)
        {
            var parsed = Get(tree, "m_ParsedForm"); var subs = Items(parsed, "m_SubShaders");
            var passes = Items(subs[0], "m_Passes"); var modes = Items(Get(Get(passes[passIndex], "m_State"), "m_Tags"), "tags")
                .Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
            Require(modes.Length == 1, "Depth native projection needs one exact selected pass role.");
            return new PreviewMonoShaderContract { Report = report, PassIndex = passIndex, LightMode = Get(modes[0], "second").AsString,
                AuthoredFallback = Get(parsed, "m_FallbackName").AsString, PrimaryPassCount = passes.Count,
                SerializedPassTypes = passes.Select(pass => Number(pass, "m_Type")).ToArray(),
                AuthoredSubshaderPassCounts = subs.Select(sub => Items(sub, "m_Passes").Count).ToArray(),
                NativePassLayouts = ReadNativePassLayouts(tree) };
        }
    }
}
