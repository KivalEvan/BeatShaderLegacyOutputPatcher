using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    internal sealed class RetainedStockSourceRenderer
    {
        internal readonly Renderer Source;
        internal readonly SpriteRenderer SpriteSource;
        internal bool HasGeometry => ReferenceEquals(SpriteSource, null) ? (bool)Mesh : SpriteSource && SpriteSource.sprite;
        private MaterialPropertyBlock spriteBlock;
        internal readonly MeshFilter Filter;
        internal readonly Mesh Mesh;
        internal readonly Material[] Materials;
        internal readonly bool AuthoredForceOff;
        internal readonly RetainedCameraShadowGuard Shadow;
        internal readonly RetainedStockMeshProducer MeshProducer;
        internal readonly RetainedTextureAnimation Animation;
        private readonly Shader[] shaders;
        private readonly uint mask;
        private readonly uint reservedBit;
        private readonly int layer;
        private readonly int sortingLayer, sortingOrder, priority;
        private readonly ShadowCastingMode casting;
        private readonly bool receives, occlusion;
        private readonly MotionVectorGenerationMode motion;
        private readonly LightProbeUsage probes;
        private readonly ReflectionProbeUsage reflections;
        private readonly Transform anchor;
        private readonly GameObject proxy;
        private readonly Bounds bounds;
        private readonly List<Material> currentMaterials = new List<Material>();

        internal static void RequireSupported(Renderer renderer, RetainedStockMeshProducer meshProducer = null, bool requireScene = true, RetainedTextureAnimation animation = null)
        {
            if (!(renderer is MeshRenderer meshRenderer) || !renderer || requireScene && !renderer.gameObject.scene.IsValid()
                || (animation == null && renderer.HasPropertyBlock()) || renderer.isPartOfStaticBatch || renderer.gameObject.isStatic
                || renderer.staticShadowCaster || renderer.LODGroup || meshRenderer.additionalVertexStreams || meshRenderer.enlightenVertexStream
                || renderer.GetComponentsInParent<SortingGroup>(true).Length != 0)
                throw new NotSupportedException("Retained stock requires an ordinary owned MeshRenderer without property blocks, static batching, LOD/SortingGroup ownership or additional streams.");
            var filter = renderer.GetComponent<MeshFilter>();
            var materials = renderer.sharedMaterials;
            if (!filter || !filter.sharedMesh || filter.sharedMesh.subMeshCount == 0 || filter.sharedMesh.lodCount > 1
                || materials.Length == 0 || materials.Any(material => !material)
                || renderer.lightmapIndex >= 0 || renderer.realtimeLightmapIndex >= 0)
                throw new NotSupportedException("Retained stock requires the original nonempty Mesh and a complete unlightmapped Material array without null slots.");
            if (renderer.shadowCastingMode != ShadowCastingMode.Off && renderer.shadowCastingMode != ShadowCastingMode.On
                && renderer.shadowCastingMode != ShadowCastingMode.TwoSided)
                throw new NotSupportedException("Retained stock cannot substitute an original ShadowsOnly renderer.");
            meshProducer?.RequireReady(meshRenderer);
        }

        internal static void RequireSprite(SpriteRenderer sprite)
        {
            if (!sprite || !sprite.gameObject.scene.IsValid() || !sprite.sprite || !sprite.sprite.texture ||
                sprite.sprite.associatedAlphaSplitTexture || sprite.drawMode != SpriteDrawMode.Simple ||
                sprite.maskInteraction != SpriteMaskInteraction.None || sprite.isPartOfStaticBatch || sprite.gameObject.isStatic ||
                sprite.staticShadowCaster || sprite.LODGroup || sprite.GetComponentInParent<SortingGroup>(true) ||
                sprite.lightmapIndex >= 0 || sprite.realtimeLightmapIndex >= 0 || sprite.HasPropertyBlock() ||
                sprite.shadowCastingMode != ShadowCastingMode.Off || sprite.receiveShadows)
                throw new NotSupportedException("Retained sprites require an unmasked native image without lighting, batching, overrides or shadow demand.");
            var slots = sprite.sharedMaterials;
            if (slots.Length != 1 || !slots[0] || !slots[0].shader || slots[0].enableInstancing)
                throw new NotSupportedException("A retained sprite needs a single non-instanced material.");
            var shader = slots[0].shader;
            int index = shader.FindPropertyIndex("_MainTex");
            if (index < 0 || shader.GetPropertyTextureDimension(index) != TextureDimension.Tex2D ||
                (shader.GetPropertyFlags(index) & ShaderPropertyFlags.PerRendererData) == 0)
                throw new NotSupportedException("The sprite shader must declare a per-renderer 2D _MainTex.");
        }

        internal RetainedStockSourceRenderer(Renderer source, bool authoredForceOff, uint reservedBit, uint? authoredMask, RetainedStockMeshProducer meshProducer = null, bool requireScene = true,
            RetainedTextureAnimation animation = null)
        {
            Animation = animation;
            if (animation != null && animation.Renderer != source)
                throw new NotSupportedException("The texture animation belongs to another renderer.");
            animation?.Sample();
            Source = source;
            SpriteSource = source as SpriteRenderer;
            if (SpriteSource) RequireSprite(SpriteSource);
            else
            {
                RequireSupported(source, meshProducer, requireScene, animation);
                Filter = source.GetComponent<MeshFilter>(); Mesh = Filter.sharedMesh; MeshProducer = meshProducer;
            }
            Materials = source.sharedMaterials; shaders = Materials.Select(material => material ? material.shader : null).ToArray();
            AuthoredForceOff = authoredForceOff; this.reservedBit = reservedBit; mask = authoredMask ?? source.renderingLayerMask; layer = source.gameObject.layer;
            if ((mask & ~reservedBit) != (source.renderingLayerMask & ~reservedBit))
                throw new NotSupportedException("A pre-staging retained stock native mask may differ only in the caller-owned reserved bit.");
            sortingLayer = source.sortingLayerID; sortingOrder = source.sortingOrder; priority = source.rendererPriority;
            casting = source.shadowCastingMode; receives = source.receiveShadows; motion = source.motionVectorGenerationMode;
            probes = source.lightProbeUsage; reflections = source.reflectionProbeUsage; anchor = source.probeAnchor;
            proxy = source.lightProbeProxyVolumeOverride; occlusion = source.allowOcclusionWhenDynamic; bounds = source.localBounds;
            Shadow = new RetainedCameraShadowGuard(source);
        }

        internal void Validate()
        {
            MeshProducer?.RequireReady((MeshRenderer)Source);
            if (!Source || !HasGeometry || (Animation == null && Source.HasPropertyBlock())
                || Source is MeshRenderer mesh && (!Filter || Filter.sharedMesh != Mesh || mesh.additionalVertexStreams || mesh.enlightenVertexStream)
                || Source.isPartOfStaticBatch || Source.gameObject.isStatic || Source.staticShadowCaster || Source.LODGroup
                || (Source.renderingLayerMask & ~reservedBit) != (mask & ~reservedBit) || Source.gameObject.layer != layer
                || Source.sortingLayerID != sortingLayer || Source.sortingOrder != sortingOrder || Source.rendererPriority != priority
                || Source.shadowCastingMode != casting || Source.receiveShadows != receives || Source.motionVectorGenerationMode != motion
                || Source.lightProbeUsage != probes || Source.reflectionProbeUsage != reflections || Source.probeAnchor != anchor
                || Source.lightProbeProxyVolumeOverride != proxy || Source.allowOcclusionWhenDynamic != occlusion
                || (!SpriteSource && MeshProducer == null && !Source.localBounds.Equals(bounds)))
                throw new NotSupportedException("The retained stock source changed its original Mesh, bounds, flags or native input owner; retire and register again.");
            Source.GetSharedMaterials(currentMaterials);
            if (currentMaterials.Count != Materials.Length) throw new NotSupportedException("The retained stock source changed its complete Material array.");
            for (int slot = 0; slot < Materials.Length; slot++)
                if (!ReferenceEquals(currentMaterials[slot], Materials[slot])
                    || !ReferenceEquals(Materials[slot], null) && (!Materials[slot] || Materials[slot].shader != shaders[slot]))
                    throw new NotSupportedException("The retained stock source changed a Material or original Shader identity.");
        }

        internal void CopyNativeState(Renderer copy)
        {
            copy.shadowCastingMode = casting; copy.receiveShadows = receives; copy.motionVectorGenerationMode = motion;
            copy.lightProbeUsage = probes; copy.reflectionProbeUsage = reflections; copy.probeAnchor = anchor;
            copy.lightProbeProxyVolumeOverride = proxy; copy.allowOcclusionWhenDynamic = occlusion; copy.localBounds = MeshProducer == null ? bounds : Source.localBounds;
            copy.bounds = Source.bounds;
            copy.renderingLayerMask = mask; copy.forceMeshLod = Source.forceMeshLod; copy.meshLodSelectionBias = Source.meshLodSelectionBias;
            copy.sortingLayerID = sortingLayer; copy.sortingOrder = sortingOrder; copy.rendererPriority = priority;
            if (copy is MeshRenderer mesh) mesh.SetShaderUserValue(((MeshRenderer)Source).GetShaderUserValue());
        }

        internal void ValidateNativeState(Renderer copy, Bounds? generatedBounds = null)
        {
            // The private helper has no component or caller writing overrides. Unity
            // generates its _MainTex block from the Sprite, even with a saved texture.
            if (SpriteSource && copy && copy is SpriteRenderer sprite)
            {
                if (spriteBlock == null) spriteBlock = new MaterialPropertyBlock();
                sprite.GetPropertyBlock(spriteBlock);
                if (!sprite.sprite || sprite.sprite != SpriteSource.sprite || spriteBlock.GetTexture("_MainTex") != sprite.sprite.texture)
                    throw new NotSupportedException("The private sprite did not bind its own frame texture.");
            }
            if (!copy || (Animation == null && !SpriteSource && copy.HasPropertyBlock()) || copy is MeshRenderer mesh && (mesh.additionalVertexStreams || mesh.enlightenVertexStream)
                || copy.isPartOfStaticBatch || copy.gameObject.isStatic || copy.staticShadowCaster || copy.LODGroup
                || copy.renderingLayerMask != mask || copy.gameObject.layer != layer
                || copy.sortingLayerID != sortingLayer || copy.sortingOrder != sortingOrder || copy.rendererPriority != priority
                || copy.shadowCastingMode != casting || copy.receiveShadows != receives || copy.motionVectorGenerationMode != motion
                || copy.lightProbeUsage != probes || copy.reflectionProbeUsage != reflections || copy.probeAnchor != anchor
                || copy.lightProbeProxyVolumeOverride != proxy || copy.allowOcclusionWhenDynamic != occlusion
                || (!SpriteSource && !copy.localBounds.Equals(generatedBounds ?? bounds))
                || copy.forceMeshLod != Source.forceMeshLod || copy.meshLodSelectionBias != Source.meshLodSelectionBias
                || (copy is MeshRenderer target && target.GetShaderUserValue() != ((MeshRenderer)Source).GetShaderUserValue())
                || copy.lightmapIndex >= 0 || copy.realtimeLightmapIndex >= 0)
                throw new NotSupportedException("An owned retained stock helper changed its exact original native renderer inputs.");
        }
    }

    // Copies local TRS through the complete original chain. No world-matrix
    // decomposition can preserve arbitrary shear and negative ancestor scales.
    internal sealed class RetainedStockTransformHierarchy
    {
        internal sealed class Node
        {
            internal readonly Transform Source, SourceParent, Copy;
            internal readonly Node Parent;
            internal readonly Scene Scene;
            internal int Users, ActiveUsers, InputUsers;
            internal bool DestructionQueued;
            // Requested source inputs and Unity's applied mirror inputs are distinct:
            // native localRotation assignment can normalize the quaternion by one ULP.
            internal Vector3 CopiedPosition, CopiedScale, AppliedPosition, AppliedScale;
            internal Quaternion CopiedRotation, AppliedRotation;
            internal Matrix4x4 AppliedWorldMatrix;
            internal bool HasAppliedTrs;
            internal int CopyFrame = -1, CopyCameraId;
            internal long CopySequence;
            internal Node(Transform source, Node parent, GameObject copy)
            { Source = source; SourceParent = source.parent; Parent = parent; Copy = copy.transform; Scene = source.gameObject.scene; }
            internal bool IdentityMatches => Source && Copy && ReferenceEquals(Source.parent, SourceParent) && Source.gameObject.scene == Scene
                && Scene.IsValid() && Scene.isLoaded && Copy.gameObject.scene == Scene
                && ReferenceEquals(Copy.parent, Parent == null ? null : Parent.Copy) && Copy.gameObject.activeSelf;
            internal void ValidateIdentity()
            {
                if (!IdentityMatches)
                    throw new NotSupportedException("A retained stock ancestor/source mirror lost its exact cold parent, scene or owned transform identity; retire and register the changed hierarchy.");
            }
            internal void ValidateAppliedTrs()
            {
                if (!HasAppliedTrs || !Copy || !RetainedStockTransformDiagnostics.SameBits(Copy.localPosition, AppliedPosition)
                    || !RetainedStockTransformDiagnostics.SameBits(Copy.localRotation, AppliedRotation)
                    || !RetainedStockTransformDiagnostics.SameBits(Copy.localScale, AppliedScale))
                    throw new NotSupportedException("An owned retained stock mirror changed its exact Unity-applied local TRS inputs after synchronization.");
            }
            internal void ValidateSnapshot()
            {
                ValidateIdentity(); ValidateAppliedTrs();
                if (!RetainedStockTransformDiagnostics.SameBits(Source.localPosition, CopiedPosition)
                    || !RetainedStockTransformDiagnostics.SameBits(Source.localRotation, CopiedRotation)
                    || !RetainedStockTransformDiagnostics.SameBits(Source.localScale, CopiedScale))
                    throw new NotSupportedException("A retained stock source changed its exact local TRS inputs after this camera synchronization.");
                CaptureAppliedWorldMatrix();
            }
            private void CaptureAppliedWorldMatrix()
            {
                AppliedWorldMatrix = Copy.localToWorldMatrix;
                if (!RetainedStockTransformDiagnostics.IsFinite(AppliedWorldMatrix))
                    throw new NotSupportedException("Unity applied a nonfinite retained stock mirror world matrix.");
            }
            internal void CopyLocalTrs(long sequence = 0, int cameraId = 0)
            {
                if (!Source || !Copy) throw new NotSupportedException("A retained stock source ancestor or owned mirror was destroyed before retirement drained.");
                if (HasAppliedTrs) ValidateAppliedTrs();
                var position = Source.localPosition; var rotation = Source.localRotation; var scale = Source.localScale;
                if (!RetainedStockTransformDiagnostics.IsFinite(position) || !RetainedStockTransformDiagnostics.IsFinite(rotation)
                    || !RetainedStockTransformDiagnostics.IsFinite(scale))
                    throw new NotSupportedException("Retained stock source local TRS inputs must remain finite.");
                if (!HasAppliedTrs || !RetainedStockTransformDiagnostics.SameBits(position, CopiedPosition))
                { Copy.localPosition = position; AppliedPosition = Copy.localPosition; }
                if (!HasAppliedTrs || !RetainedStockTransformDiagnostics.SameBits(rotation, CopiedRotation))
                { Copy.localRotation = rotation; AppliedRotation = Copy.localRotation; }
                if (!HasAppliedTrs || !RetainedStockTransformDiagnostics.SameBits(scale, CopiedScale))
                { Copy.localScale = scale; AppliedScale = Copy.localScale; }
                if (!RetainedStockTransformDiagnostics.IsFinite(AppliedPosition) || !RetainedStockTransformDiagnostics.IsFinite(AppliedRotation)
                    || !RetainedStockTransformDiagnostics.IsFinite(AppliedScale))
                    throw new NotSupportedException("Unity applied nonfinite retained stock mirror local TRS inputs.");
                CopiedPosition = position; CopiedRotation = rotation; CopiedScale = scale; HasAppliedTrs = true;
                CopyFrame = Time.frameCount; CopySequence = sequence; CopyCameraId = cameraId;
                CaptureAppliedWorldMatrix();
            }
        }

        internal sealed class Lease : IDisposable
        {
            private readonly RetainedStockTransformHierarchy owner;
            private readonly Node[] path;
            private readonly List<Node> retiringNodes = new List<Node>();
            private bool inactive, released, usedDuringInputs;
            private int releaseIndex;
            internal Lease(RetainedStockTransformHierarchy owner, Node[] path)
            { this.owner = owner; this.path = path; releaseIndex = path.Length - 1; }
            internal Transform Parent => path[path.Length - 1].Copy;
            internal Matrix4x4 AppliedWorldMatrix => path[path.Length - 1].AppliedWorldMatrix;
            internal bool IsReleased => released && retiringNodes.All(node => !node.Copy);
            internal IReadOnlyDictionary<string, object> FailureDiagnostics()
            {
                const int maximumRows = 64;
                var rows = new List<IReadOnlyDictionary<string, object>>();
                IReadOnlyDictionary<string, object> firstLocal = null, firstWorld = null, firstAuthority = null;
                bool allSourceUnchanged = true, allCopyMatches = true, allCopyApplied = true, allIdentities = true, allFinite = true;
                for (int index = 0; index < path.Length; index++)
                {
                    var node = path[index];
                    var copied = RetainedStockTransformDiagnostics.Pose(node.CopiedPosition, node.CopiedRotation, node.CopiedScale);
                    var applied = RetainedStockTransformDiagnostics.Pose(node.AppliedPosition, node.AppliedRotation, node.AppliedScale);
                    var sourceNow = node.Source ? RetainedStockTransformDiagnostics.Pose(node.Source.localPosition, node.Source.localRotation, node.Source.localScale) : null;
                    var copyNow = node.Copy ? RetainedStockTransformDiagnostics.Pose(node.Copy.localPosition, node.Copy.localRotation, node.Copy.localScale) : null;
                    bool sourceUnchanged = RetainedStockTransformDiagnostics.SameBits(copied, sourceNow);
                    bool copyMatches = RetainedStockTransformDiagnostics.SameBits(copied, copyNow);
                    bool copyApplied = node.HasAppliedTrs && RetainedStockTransformDiagnostics.SameBits(applied, copyNow);
                    bool identityMatches = node.IdentityMatches;
                    bool finite = node.HasAppliedTrs && RetainedStockTransformDiagnostics.IsFinite(copied) && RetainedStockTransformDiagnostics.IsFinite(applied);
                    bool worldsEqual = node.Source && node.Copy && node.Source.localToWorldMatrix.Equals(node.Copy.localToWorldMatrix);
                    allSourceUnchanged &= sourceUnchanged; allCopyMatches &= copyMatches;
                    allCopyApplied &= copyApplied; allIdentities &= identityMatches; allFinite &= finite;
                    if (index >= maximumRows && (firstLocal != null || sourceUnchanged && copyMatches)
                        && (firstAuthority != null || sourceUnchanged && copyApplied && identityMatches && finite) && (firstWorld != null || worldsEqual)) continue;
                    var row = new Dictionary<string, object> {
                        ["Index"] = index, ["SourceId"] = RetainedStockTransformDiagnostics.Id(node.Source), ["CopyId"] = RetainedStockTransformDiagnostics.Id(node.Copy),
                        ["SourceName"] = node.Source ? node.Source.name : null, ["CopyFrame"] = node.CopyFrame,
                        ["CopySequence"] = node.CopySequence, ["CopyCameraId"] = node.CopyCameraId,
                        ["CapturedSourceParentId"] = RetainedStockTransformDiagnostics.Id(node.SourceParent),
                        ["CurrentSourceParentId"] = node.Source ? RetainedStockTransformDiagnostics.Id(node.Source.parent) : 0,
                        ["ExpectedCopyParentId"] = RetainedStockTransformDiagnostics.Id(node.Parent?.Copy),
                        ["CurrentCopyParentId"] = node.Copy ? RetainedStockTransformDiagnostics.Id(node.Copy.parent) : 0,
                        ["SourceUnchangedSinceCopy"] = sourceUnchanged, ["CopyMatchesRequestedTrsBits"] = copyMatches,
                        ["CopyMatchesAppliedTrsBits"] = copyApplied, ["IdentityMatches"] = identityMatches, ["RequestedAndAppliedTrsFinite"] = finite,
                        ["RequestedTrs"] = RetainedStockTransformDiagnostics.Values(copied), ["AppliedTrs"] = RetainedStockTransformDiagnostics.Values(applied),
                        ["CurrentSourceTrs"] = RetainedStockTransformDiagnostics.Values(sourceNow), ["CurrentCopyTrs"] = RetainedStockTransformDiagnostics.Values(copyNow),
                        ["SourceVsCopyLocal"] = RetainedStockTransformDiagnostics.Difference(sourceNow, copyNow) };
                    if (node.Source && node.Copy) row["SourceVsCopyWorld"] = RetainedStockTransformDiagnostics.Difference(
                        RetainedStockTransformDiagnostics.Matrix(node.Source.localToWorldMatrix), RetainedStockTransformDiagnostics.Matrix(node.Copy.localToWorldMatrix));
                    if (index < maximumRows) rows.Add(row);
                    if (firstLocal == null && (!sourceUnchanged || !copyMatches)) firstLocal = row;
                    if (firstAuthority == null && (!sourceUnchanged || !copyApplied || !identityMatches || !finite)) firstAuthority = row;
                    if (firstWorld == null && !worldsEqual) firstWorld = row;
                }
                return new Dictionary<string, object> { ["PathLength"] = path.Length, ["RowsTruncated"] = path.Length > maximumRows,
                    ["Rows"] = rows.ToArray(), ["FirstLocalDifference"] = firstLocal, ["FirstWorldDifference"] = firstWorld, ["FirstAuthorityDifference"] = firstAuthority,
                    ["AllSourceTrsUnchangedSinceCopy"] = allSourceUnchanged, ["AllCopyTrsMatchRequestedBits"] = allCopyMatches,
                    ["AllCopyTrsMatchAppliedBits"] = allCopyApplied, ["AllIdentitiesMatch"] = allIdentities, ["AllRequestedAndAppliedTrsFinite"] = allFinite,
                    ["SnapshotFrame"] = owner.syncFrame, ["SnapshotCameraId"] = owner.syncCameraId,
                    ["SnapshotSequence"] = owner.syncSequence, ["PhaseValidationSequence"] = owner.phaseValidationSequence };
            }
            internal void Validate()
            {
                if (inactive || released) throw new NotSupportedException("An inactive retained stock transform lease cannot publish a helper.");
                foreach (var node in path) node.ValidateSnapshot();
            }
            internal void RequireDuringInputs()
            {
                if (usedDuringInputs) return;
                usedDuringInputs = true;
                foreach (var node in path) node.InputUsers++;
            }
            internal void BeginRetirement()
            {
                if (inactive) return;
                if (usedDuringInputs) foreach (var node in path) node.InputUsers--;
                inactive = true;
                foreach (var node in path) node.ActiveUsers--;
            }
            public void Dispose()
            {
                if (released) return;
                BeginRetirement();
                for (; releaseIndex >= 0; releaseIndex--)
                {
                    var node = path[releaseIndex];
                    if (--node.Users != 0) continue;
                    owner.nodes.Remove(node.Source); owner.liveNodes.Remove(node);
                    owner.retiredNodes.Add(node); retiringNodes.Add(node);
                }
                released = true; owner.PumpCleanup();
            }
        }

        private readonly Dictionary<Transform, Node> nodes = new Dictionary<Transform, Node>();
        private readonly List<Node> liveNodes = new List<Node>(), retiredNodes = new List<Node>();
        private readonly Action<Object> destroy;
        private long syncSequence, phaseValidationSequence;
        private int syncFrame = -1, syncCameraId;
        internal RetainedStockTransformHierarchy(Action<Object> destroy) { this.destroy = destroy; }
        internal bool HasOutstandingOwnership => liveNodes.Count != 0 || retiredNodes.Any(node => node.Copy);

        internal Lease Acquire(Transform source)
        {
            if (!source) throw new ArgumentException("A live source transform is required.", nameof(source));
            var sources = new List<Transform>();
            for (var ancestor = source; ancestor; ancestor = ancestor.parent) sources.Add(ancestor);
            sources.Reverse();
            var path = new List<Node>();
            Node parent = null;
            try
            {
                foreach (var ancestor in sources)
                {
                    if (!nodes.TryGetValue(ancestor, out var node))
                    {
                        var scene = ancestor.gameObject.scene;
                        if (!scene.IsValid() || !scene.isLoaded) throw new NotSupportedException("A retained stock ancestor needs its actual loaded source scene.");
                        var copy = new GameObject("Owned retained stock ancestor") { hideFlags = HideFlags.HideAndDontSave, layer = ancestor.gameObject.layer };
                        copy.SetActive(false);
                        try
                        {
                            SceneManager.MoveGameObjectToScene(copy, scene);
                            copy.transform.SetParent(parent == null ? null : parent.Copy, false);
                            node = new Node(ancestor, parent, copy); node.CopyLocalTrs(); copy.SetActive(true); node.ValidateIdentity();
                            nodes.Add(ancestor, node); liveNodes.Add(node);
                        }
                        catch { destroy(copy); throw; }
                    }
                    if (!ReferenceEquals(node.Parent, parent))
                        throw new NotSupportedException("A retained stock source changed its cached ancestor chain; retire and register the complete new chain.");
                    node.ValidateIdentity(); node.CopyLocalTrs(); node.Users++; node.ActiveUsers++; path.Add(node); parent = node;
                }
                return new Lease(this, path.ToArray());
            }
            catch
            {
                // No camera can have referenced this unsuccessful cold acquisition.
                if (path.Count != 0) new Lease(this, path.ToArray()).Dispose();
                throw;
            }
        }

        internal void Synchronize(Camera camera)
        {
            long sequence = ++syncSequence;
            int cameraId = camera ? camera.GetInstanceID() : 0;
            syncFrame = Time.frameCount; syncCameraId = cameraId;
            foreach (var node in liveNodes)
            {
                if (node.ActiveUsers == 0) continue;
                node.ValidateIdentity(); node.CopyLocalTrs(sequence, cameraId);
            }
            phaseValidationSequence++;
        }

        // Called once per actual camera phase over shared nodes, never once per helper path.
        // Sources may animate between cameras, but may not change after that camera's sync.
        internal void ValidateSnapshot(Camera camera, bool inputsOnly)
        {
            if (!camera || syncFrame != Time.frameCount || syncCameraId != camera.GetInstanceID())
                throw new NotSupportedException("Retained stock has no current pose snapshot for this actual camera.");
            foreach (var node in liveNodes)
            {
                if (node.ActiveUsers == 0 || inputsOnly && node.InputUsers == 0) continue;
                if (node.CopyFrame != syncFrame || node.CopyCameraId != syncCameraId || node.CopySequence != syncSequence)
                    throw new NotSupportedException("A retained stock shared mirror missed this camera's local TRS synchronization.");
                node.ValidateSnapshot();
            }
            phaseValidationSequence++;
        }

        internal void PumpCleanup()
        {
            for (int index = retiredNodes.Count - 1; index >= 0; index--)
            {
                var node = retiredNodes[index];
                if (!node.Copy) { retiredNodes.RemoveAt(index); continue; }
                if (node.DestructionQueued) continue;
                node.Copy.gameObject.SetActive(false); destroy(node.Copy.gameObject); node.DestructionQueued = true;
            }
        }
    }

    internal static class RetainedStockTransformDiagnostics
    {
        internal const string Key = "RetainedStockTransform";
        [StructLayout(LayoutKind.Explicit)] private struct Word { [FieldOffset(0)] internal float Value; [FieldOffset(0)] internal int Bits; }
        internal static int Id(Object value) => value ? value.GetInstanceID() : 0;
        internal static float[] Pose(Vector3 position, Quaternion rotation, Vector3 scale)
            => new[] { position.x, position.y, position.z, rotation.x, rotation.y, rotation.z, rotation.w, scale.x, scale.y, scale.z };
        internal static float[] Matrix(Matrix4x4 value)
        {
            var result = new float[16];
            for (int row = 0; row < 4; row++) for (int column = 0; column < 4; column++) result[row * 4 + column] = value[row, column];
            return result;
        }
        private static int Bits(float value) => new Word { Value = value }.Bits;
        internal static bool SameBits(Vector3 first, Vector3 second)
            => Bits(first.x) == Bits(second.x) && Bits(first.y) == Bits(second.y) && Bits(first.z) == Bits(second.z);
        internal static bool SameBits(Quaternion first, Quaternion second)
            => Bits(first.x) == Bits(second.x) && Bits(first.y) == Bits(second.y) && Bits(first.z) == Bits(second.z) && Bits(first.w) == Bits(second.w);
        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        internal static bool IsFinite(Vector3 value) => IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);
        internal static bool IsFinite(Quaternion value) => IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z) && IsFinite(value.w);
        internal static bool IsFinite(Matrix4x4 value)
        {
            for (int row = 0; row < 4; row++) for (int column = 0; column < 4; column++)
                if (!IsFinite(value[row, column])) return false;
            return true;
        }
        internal static bool IsFinite(float[] values)
        {
            if (values == null) return false;
            for (int index = 0; index < values.Length; index++) if (!IsFinite(values[index])) return false;
            return true;
        }
        internal static bool SameBits(float[] first, float[] second)
        {
            if (first == null || second == null || first.Length != second.Length) return false;
            for (int index = 0; index < first.Length; index++) if (Bits(first[index]) != Bits(second[index])) return false;
            return true;
        }
        internal static object Values(float[] values)
            => values == null ? null : new Dictionary<string, object> { ["Values"] = values, ["Float32Words"] = values.Select(Bits).ToArray() };
        internal static IReadOnlyDictionary<string, object> Difference(float[] first, float[] second)
        {
            if (first == null || second == null || first.Length != second.Length)
                return new Dictionary<string, object> { ["Missing"] = true };
            double maximum = 0; int firstBit = -1, firstNumeric = -1; bool nonfinite = false;
            for (int index = 0; index < first.Length; index++)
            {
                if (firstBit < 0 && Bits(first[index]) != Bits(second[index])) firstBit = index;
                if (firstNumeric < 0 && !first[index].Equals(second[index])) firstNumeric = index;
                double delta = Math.Abs((double)first[index] - second[index]);
                if (double.IsNaN(delta) || double.IsInfinity(delta)) nonfinite = true; else maximum = Math.Max(maximum, delta);
            }
            return new Dictionary<string, object> { ["MaxAbsoluteFiniteDelta"] = maximum, ["HasNonfiniteDelta"] = nonfinite,
                ["FirstDifferentNumericElement"] = firstNumeric, ["FirstDifferentBitElement"] = firstBit,
                ["First"] = Values(first), ["Second"] = Values(second) };
        }
    }

    internal sealed class RetainedStockCameraHelper
    {
        private readonly RetainedStockRootPlan rootPlan;
        private sealed class GpuDrivenAccess
        {
            internal readonly Func<Renderer, bool> Get;
            internal readonly Action<Renderer, bool> Set;
            internal GpuDrivenAccess()
            {
                PinnedUrpContract.Validate();
                var property = typeof(Renderer).GetProperty("allowGPUDrivenRendering", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var get = property?.GetGetMethod(true); var set = property?.GetSetMethod(true);
                if (property?.DeclaringType != typeof(Renderer) || property.PropertyType != typeof(bool)
                    || property.GetIndexParameters().Length != 0 || get == null || set == null
                    || get.DeclaringType != typeof(Renderer) || set.DeclaringType != typeof(Renderer)
                    || get.IsStatic || set.IsStatic || get.ReturnType != typeof(bool) || get.GetParameters().Length != 0
                    || set.ReturnType != typeof(void) || set.GetParameters().Length != 1 || set.GetParameters()[0].ParameterType != typeof(bool))
                    throw new NotSupportedException("Pinned Renderer.allowGPUDrivenRendering accessors are unavailable.");
                try
                {
                    Get = (Func<Renderer, bool>)Delegate.CreateDelegate(typeof(Func<Renderer, bool>), get);
                    Set = (Action<Renderer, bool>)Delegate.CreateDelegate(typeof(Action<Renderer, bool>), set);
                }
                catch (Exception failure) { throw new NotSupportedException("Pinned retained helper GPU-driven access cannot be bound.", failure); }
            }
        }
        private static readonly Lazy<GpuDrivenAccess> GpuDriven = new Lazy<GpuDrivenAccess>(() => new GpuDrivenAccess());
        internal readonly RetainedStockSourceRenderer Source;
        internal readonly Renderer Renderer;
        internal MeshRenderer MeshCopy => (MeshRenderer)Renderer;
        private readonly GameObject child;
        private readonly MeshFilter filter;
        private readonly Material[] copies;
        private OrdinaryOptionalAudioBinding optionalAudio;
        private readonly bool[] borrowedMapped;
        private readonly Material[] originalProbes, privateProbes;
        internal bool HasOpaqueStructuralPrimary { get; }
        private readonly OwnedShaderSelection[] stereoSelections;
        private readonly Color?[] ownedColors;
        private readonly RetainedStockMaterialUse[] uses;
        private readonly RetainedStockNativeMeshInputs[] nativeInputs;
        private LegacyNativePerDrawServices.PreparedOwnedReflection currentReflection;
        private readonly LegacyNativePerDrawServices.PreparedOwnedReflection textureOnlyReflection;
        internal bool RequiresTextureOnlyReflection => textureOnlyReflection != null;
        private readonly List<RetainedStockCurrentSlot> currentSlots = new List<RetainedStockCurrentSlot>();
        private readonly RetainedStockCurrentPublication[] currentPublications;
        private readonly List<PreviewMonoBindings> captureBindings = new List<PreviewMonoBindings>();
        private readonly PreviewMonoBindings[] captureSlots;
        private readonly GpuDrivenAccess gpuDriven;
        private readonly Shader[] selectionShaders;
        private readonly int[] maximumLods;
        private readonly int globalMaximumLod;
        private RetainedStockTransformHierarchy.Lease transformLease;
        private bool retired, destructionQueued;
        private bool frameEnabled, frameActive;
        private int beforeCullFrame = -1;
        private Bounds? generatedBounds;
        private Bounds publishedWorldBounds;
        private bool NativeObjectsReleased => !child && copies.Where((copy, slot) => !borrowedMapped[slot]).All(copy => !copy) && originalProbes.All(probe => !probe) && privateProbes.All(probe => !probe)
            && captureBindings.All(binding => binding.IsReleased) && currentSlots.All(slot => slot.IsReleased);
        internal bool IsReleased => NativeObjectsReleased && (transformLease == null || transformLease.IsReleased);
        internal bool IsRetired => retired;
        internal bool IsDestructionQueued => destructionQueued;
        internal bool BorrowsMappedSlot(int slot, Material material)
            => !destructionQueued && (uint)slot < (uint)copies.Length && borrowedMapped[slot]
                && ReferenceEquals(copies[slot], material) && ReferenceEquals(Source.Materials[slot], material);

        internal RetainedStockCameraHelper(RetainedStockSourceRenderer source, RetainedStockRootPlan plan,
            RetainedStockTransformHierarchy transforms, Action<Object> destroy, PreparedShaderValidationPolicy validationPolicy, Action<RetainedStockCameraHelper> acquired, RetainedStockCameraView view)
        {
            rootPlan = plan;
            Source = source; copies = new Material[source.Materials.Length]; borrowedMapped = new bool[copies.Length]; uses = new RetainedStockMaterialUse[copies.Length];
            nativeInputs = new RetainedStockNativeMeshInputs[copies.Length];
            captureSlots = new PreviewMonoBindings[copies.Length];
            currentPublications = new RetainedStockCurrentPublication[copies.Length];
            originalProbes = new Material[copies.Length]; privateProbes = new Material[copies.Length];
            stereoSelections = new OwnedShaderSelection[copies.Length];
            ownedColors = new Color?[copies.Length];
            acquired(this);
            try
            {
                gpuDriven = GpuDriven.Value;
                transformLease = transforms.Acquire(source.Source.transform);
                child = new GameObject("Owned retained stock camera array") { hideFlags = HideFlags.HideAndDontSave, layer = source.Source.gameObject.layer };
                child.SetActive(false); SceneManager.MoveGameObjectToScene(child, source.Source.gameObject.scene);
                child.transform.SetParent(transformLease.Parent, false);
                if (source.SpriteSource)
                {
                    Renderer = child.AddComponent<SpriteRenderer>();
                    SyncSprite();
                }
                else
                {
                    filter = child.AddComponent<MeshFilter>(); filter.sharedMesh = source.Mesh;
                    Renderer = child.AddComponent<MeshRenderer>();
                }
                Renderer.forceRenderingOff = true;
                source.CopyNativeState(Renderer);
                // Preserve Unity's original full-array/submesh dispatch, including authored extra-slot overlays.
                for (int slot = 0; slot < copies.Length; slot++)
                {
                    var original = source.Materials[slot];
                    if (!original) continue;
                    if (plan.Mixed?.Contains(original) == true)
                    {
                        copies[slot] = plan.Mixed.Copy(original); borrowedMapped[slot] = true;
                        continue;
                    }
                    var use = uses[slot] = plan.Materials[original];
                    if (textureOnlyReflection == null && use.Shader?.PreparedShader.TextureOnlyReflection is ShaderRuntimeRequirement reflection)
                        textureOnlyReflection = LegacyNativePerDrawServices.PrepareTextureOnlyReflection(MeshCopy, view.Camera, reflection);
                    int alias = plan.Mixed == null ? -1 : Array.IndexOf(source.Materials, original, 0, slot);
                    if (alias >= 0)
                    {
                        copies[slot] = copies[alias]; stereoSelections[slot] = stereoSelections[alias];
                        currentPublications[slot] = currentPublications[alias];
                        originalProbes[slot] = originalProbes[alias]; privateProbes[slot] = privateProbes[alias];
                        continue;
                    }
                    if (use.Current != null)
                    {
                        var publication = currentPublications[slot] = new RetainedStockCurrentPublication(source, this, use.Current,
                            slot, copies, view.Camera, view.Camera != view.Set.PrimaryCamera);
                        copies[slot] = publication.Copy; continue;
                    }
                    if (use.CaptureOwner != null)
                    {
                        var publication = new RetainedStockCapturePublication(source, this, use, slot, copies);
                        var selected = PreparedNamedCaptureSlot.BindRetainedView(plan.Scope, source, slot, use.CaptureSelection, publication);
                        var binding = new PreviewMonoBindings(original, selected.Contracts[0], true, value => captureBindings.Add(value),
                            nativeRendererCaptureDraw: true, nativeStaticRendererDraw: true);
                        copies[slot] = binding.Copy;
                        captureSlots[slot] = binding;
                        continue;
                    }
                    copies[slot] = new Material(original) { hideFlags = HideFlags.HideAndDontSave };
                    foreach (var keyword in use.Shader.OriginalShader.keywordSpace.keywords)
                        if (use.Shader.IsProjectedOutKeyword(keyword.name)) copies[slot].DisableKeyword(keyword.name);
                    copies[slot].shader = use.Shader.PrivateShader;
                    if (use.Shader.PreparedShader.RequiresStaticCopy) copies[slot].enableInstancing = false;
                    foreach (var keyword in copies[slot].shader.keywordSpace.keywords)
                    {
                        if (original.IsKeywordEnabled(keyword.name)) copies[slot].EnableKeyword(keyword.name);
                        else copies[slot].DisableKeyword(keyword.name);
                    }
                    copies[slot].renderQueue = original.renderQueue;
                    copies[slot].SetShaderPassEnabled(PreparedRetainedStockCameraShader.ColorPassTag,
                        original.GetShaderPassEnabled(use.Shader.PreparedShader.SourceLightMode));
                    copies[slot].SetShaderPassEnabled(copies[slot].GetPassName(0), original.GetShaderPassEnabled(original.GetPassName(use.Shader.SourceColorPass)));
                    if (use.RequiresCameraImage && copies[slot].GetShaderPassEnabled(PreparedRetainedStockCameraShader.ColorPassTag))
                    {
                        RequiresCameraDepth |= use.RequiresCameraDepth;
                        RequiresOpaqueSceneColor |= use.Shader.PreparedShader.RequiresOpaqueSceneColor;
                    }
                    if (use.Shader.PreparedShader.RequiresCompatibilityKeyword) copies[slot].EnableKeyword(SupportContract.Keyword);
                    if (use.Shader.PreparedShader.RequiresStereoSelector) copies[slot].EnableKeyword(NativeAuthoredSoleCameraProof.StereoKeyword);
                    if (use.Shader.PreparedShader.StereoSelection != null)
                    {
                        var selection = stereoSelections[slot] = OwnedShaderSelection.CreateRetainedStockStereo(copies[slot], use, view.Camera, destroy);
                        originalProbes[slot] = selection.StockOriginalProbe; privateProbes[slot] = selection.StockPrivateProbe;
                    }
                    if (use.Shader.PreparedShader.OptionalAudio != null)
                    {
                        if (optionalAudio == null) optionalAudio = new OrdinaryOptionalAudioBinding(destroy);
                        optionalAudio.Add(copies[slot], use.AudioCopy);
                    }
                    use.Shader.ValidateMaterialCopy(original, copies[slot]);
                    var structuralPrimary = use.Shader.PreparedShader.StructuralPrimary;
                    if (use.Retained != null || structuralPrimary != null)
                    {
                        var authored = structuralPrimary ?? use.Shader.PreparedShader.RetainedRole.AuthoredSelection;
                        if (structuralPrimary != null && original.renderQueue <= RenderQueueRange.opaque.upperBound)
                            HasOpaqueStructuralPrimary = true;
                        var originalProbe = originalProbes[slot] = new Material(use.Shader.OriginalShader) { hideFlags = HideFlags.HideAndDontSave };
                        var privateProbe = privateProbes[slot] = new Material(use.Shader.PrivateShader) { hideFlags = HideFlags.HideAndDontSave };
                        foreach (var keyword in use.Shader.OriginalShader.keywordSpace.keywords)
                        {
                            if (original.IsKeywordEnabled(keyword.name)) originalProbe.EnableKeyword(keyword.name); else originalProbe.DisableKeyword(keyword.name);
                        }
                        foreach (var keyword in use.Shader.PrivateShader.keywordSpace.keywords)
                            if (copies[slot].IsKeywordEnabled(keyword.name)) privateProbe.EnableKeyword(keyword.name);
                            else privateProbe.DisableKeyword(keyword.name);
                        if (originalProbe.passCount != use.Shader.SourceColorPassScopeCount || privateProbe.passCount != 1
                            || originalProbe.GetTag(authored.TagName, false, "") != authored.TagValue
                            || privateProbe.GetTag(authored.TagName, false, "") != authored.TagValue)
                            throw new NotSupportedException("The independent source/private native probes do not select the authenticated retained primary.");
                    }
                }
                selectionShaders = uses.Where(use => use != null).SelectMany(use => use.Current != null
                    ? new[] { use.Current.OriginalShader, use.Current.HeadShader, use.Current.MonoShader }
                    : new[] { use.Shader.OriginalShader, use.Shader.PrivateShader })
                    .Concat(copies.Where((copy, slot) => borrowedMapped[slot]).Select(copy => copy.shader)).Distinct().ToArray();
                maximumLods = selectionShaders.Select(shader => shader.maximumLOD).ToArray(); globalMaximumLod = Shader.globalMaximumLOD;
                Renderer.sharedMaterials = copies; source.CopyNativeState(Renderer); publishedWorldBounds = source.Source.bounds;
                if (plan.NativeInputs.TryGetValue(source.Source, out var sourceInputs))
                    for (int slot = 0; slot < sourceInputs.Length; slot++)
                        if (sourceInputs[slot] != null) nativeInputs[slot] = sourceInputs[slot].ForHelper(source, this, filter, copies);
                if (source.MeshProducer != null) generatedBounds = source.Source.localBounds;
                gpuDriven.Set(Renderer, false);
                Renderer.enabled = source.Source.enabled; child.SetActive(true);
                foreach (var binding in captureBindings)
                {
                    binding.Copy.SetShaderPassEnabled(binding.Copy.GetPassName(0), binding.Contract.PreparedNamedCaptureSlot.Source.GetShaderPassEnabled(binding.Copy.GetPassName(0)));
                    binding.Contract.PreparedNamedCaptureSlot.RetainedPublication.Seal(binding.Copy);
                }
                for (int slot = 0; slot < currentPublications.Length; slot++)
                    if (currentPublications[slot] != null && currentPublications[slot].Slot == slot)
                        currentSlots.Add(new RetainedStockCurrentSlot(currentPublications[slot], validationPolicy));
                // The graph consumes scene-color captures and sampled depth only in
                // the transparent input phase. Both raster phases keep their checks.
                ValidateOpaqueInputs = validationPolicy == PreparedShaderValidationPolicy.ContinuousDiagnostics
                    || currentSlots.Count != 0
                    || source.MeshProducer != null || plan.Mixed != null || plan.Animation != null;
                ValidateTransparentInputs = ValidateOpaqueInputs || captureBindings.Count != 0 || RequiresCameraDepth || RequiresOpaqueSceneColor;
                if (ValidateTransparentInputs) transformLease.RequireDuringInputs();
                Validate();
                foreach (var selection in stereoSelections) selection?.ApproveRetainedStockStereo(validationPolicy);
                foreach (var binding in captureBindings)
                {
                    var validation = binding.Contract.PreparedNamedCaptureSlot.Validation;
                    binding.SetPreparedValidationState(validation); validation.Approve(validationPolicy);
                }
            }
            catch { Retire(destroy); transformLease?.Dispose(); throw; }
        }

        internal LegacyNativePerDrawServices.PreparedOwnedReflection PrepareCurrentReflection(RetainedStockCurrentPublication publication)
        {
            currentReflection = LegacyNativePerDrawServices.PrepareOwnedReflection(publication, currentReflection);
            return currentReflection;
        }
        internal void ValidateTextureOnlyReflection(UniversalCameraData camera,
            PinnedStockCaptureReflectionProducer.Observation observation)
        {
            if (textureOnlyReflection == null) return;
            if (!observation.IsValid || Renderer.HasPropertyBlock())
                throw new NotSupportedException("The stock probe lost its exact native renderer-list receipt or gained a property block.");
            observation.RequireCamera(camera);
            textureOnlyReflection.BeginCamera();
            textureOnlyReflection.ValidateRaster(camera);
        }

        internal IReadOnlyList<RetainedStockCurrentSlot> CurrentSlots => currentSlots;
        internal IEnumerable<RuntimeBufferPlan> Plans => uses.Where(use => use != null && use.Current == null).SelectMany(use => use.Shader.PreparedShader.CameraBufferPlans);
        internal IReadOnlyList<PreviewMonoBindings> CaptureBindings => captureBindings;
        private readonly bool RequiresOpaqueSceneColor, RequiresCameraDepth;
        internal readonly bool ValidateOpaqueInputs, ValidateTransparentInputs;
        internal bool SamplesOpaqueSceneColor => RequiresOpaqueSceneColor && frameEnabled && frameActive && !Source.AuthoredForceOff;
        internal bool SamplesCameraDepth => RequiresCameraDepth && frameEnabled && frameActive && !Source.AuthoredForceOff;
        internal bool HasOpaque => copies.Any(copy => copy && copy.renderQueue <= RenderQueueRange.opaque.upperBound);
        internal bool HasTransparent => copies.Any(copy => copy && copy.renderQueue > RenderQueueRange.opaque.upperBound);
        internal int MaterialCount => copies.Count(copy => copy);

        internal void Validate()
        {
            if (retired) return;
            Source.Validate(); Source.ValidateNativeState(Renderer, generatedBounds);
            rootPlan.Mixed?.ValidateLive();
            transformLease.Validate();
            if (gpuDriven.Get(Renderer)) throw new NotSupportedException("The private retained stock helper must remain outside GPU-driven renderer submission.");
            ValidateWorldTransform(); ValidatePublishedBounds();
            if (child.transform.IsChildOf(Source.Source.transform) ||
                (!Source.SpriteSource && (!filter || filter.sharedMesh != Source.Mesh)) || !Renderer.sharedMaterials.SequenceEqual(copies))
                throw new NotSupportedException("An owned retained stock helper changed its complete original array, generated bounds or shared Mesh.");
            for (int slot = 0; slot < copies.Length; slot++)
                if (uses[slot] != null)
                {
                    uses[slot].Validate();
                    if (uses[slot].Current != null)
                        currentPublications[slot].Validate();
                    else if (uses[slot].CaptureOwner != null)
                        captureSlots[slot].ValidateMaterialProfileInputs();
                    else uses[slot].Shader.ValidateMaterialCopy(uses[slot].Source, copies[slot], ownedColors[slot]);
                    if (nativeInputs[slot] != null) NativeAuthoredCameraRole.RequireMesh(Source.Mesh, uses[slot].NativeContract, nativeInputs[slot]);
                }
        }

        internal void ApplyOwnedColor(RetainedStockMaterialUse source, Color requested)
        {
            if (retired) return;
            for (int slot = 0; slot < uses.Length; slot++)
            {
                if (!ReferenceEquals(uses[slot], source)) continue;
                if (source.Current != null)
                {
                    var publication = currentPublications[slot];
                    if (publication.Slot == slot)
                        currentSlots.Single(current => ReferenceEquals(current.Publication, publication)).ApplyOwnedColor(requested);
                    ownedColors[slot] = copies[slot].GetColor(RetainedStockMaterialUse.ColorPropertyId); continue;
                }
                if (!copies[slot] || copies[slot].shader != source.Shader.PrivateShader)
                    throw new NotSupportedException("An owned retained stock tint target lost its private Material identity.");
                if (source.CaptureOwner != null)
                    captureSlots[slot].ApplyRetainedStockColor(requested);
                else copies[slot].SetColor(RetainedStockMaterialUse.ColorPropertyId, requested);
                ownedColors[slot] = copies[slot].GetColor(RetainedStockMaterialUse.ColorPropertyId);
            }
        }

        internal void SetVisible(bool visible)
        {
            if (retired || !Renderer) return;
            Renderer.enabled = Source.Source && Source.Source.enabled;
            Renderer.forceRenderingOff = !visible || Source.AuthoredForceOff || !Source.Source || !Source.Source.gameObject.activeInHierarchy;
            if (visible && Source.Source)
            { frameEnabled = Source.Source.enabled; frameActive = Source.Source.gameObject.activeInHierarchy; beforeCullFrame = Time.frameCount; }
        }

        internal void PrepareStaticBounds()
        {
            if (Source.MeshProducer != null) return;
            if (retired || !Renderer || !Source.Source)
                throw new NotSupportedException("A retained stock helper lost its source world-bounds authority before culling.");
            if (!ReferenceEquals(Source.SpriteSource, null)) SyncSprite();
            // Publish native source culling bounds, including any authored world override.
            // Recomputing from the separately normalized mirror graph can differ by one ULP.
            publishedWorldBounds = Source.Source.bounds;
            if (!Renderer.bounds.Equals(publishedWorldBounds)) Renderer.bounds = publishedWorldBounds;
        }

        private void ValidatePublishedBounds()
        {
            if (!Renderer.bounds.Equals(publishedWorldBounds) || !Source.Source.bounds.Equals(publishedWorldBounds))
                throw new NotSupportedException("A retained stock source/helper changed its exact published world culling bounds during this camera scope.");
        }

        // Unity supplies the actual atlas coordinates, geometry and vertex color.
        // Sample only when the camera synchronizes its existing transform mirror.
        private void SyncSprite()
        {
            var source = Source.SpriteSource;
            var copy = (SpriteRenderer)Renderer;
            var frame = source.sprite;
            if (!frame || source.maskInteraction != SpriteMaskInteraction.None || source.drawMode != SpriteDrawMode.Simple)
                throw new NotSupportedException("The sprite left the prepared image profile.");
            if (copy.sprite != frame)
            {
                if (!frame.texture || frame.associatedAlphaSplitTexture)
                    throw new NotSupportedException("A changed sprite frame requires a single native image.");
                copy.sprite = frame;
            }
            var tint = source.color;
            if (!copy.color.Equals(tint)) copy.color = tint;
            bool flipX = source.flipX, flipY = source.flipY;
            if (copy.flipX != flipX) copy.flipX = flipX;
            if (copy.flipY != flipY) copy.flipY = flipY;
            var sort = source.spriteSortPoint;
            if (copy.spriteSortPoint != sort) copy.spriteSortPoint = sort;
        }

        internal void PrepareGeneratedBounds(RetainedStockMeshProducer.CameraScope scope)
        {
            if (Source.MeshProducer == null) return;
            if (retired || scope == null || !scope.IsOpen || !filter || filter.sharedMesh != Source.Mesh)
                throw new NotSupportedException("A generated helper lost its exact open producer scope or shared source mesh.");
            generatedBounds = scope.Bounds; publishedWorldBounds = scope.WorldBounds;
            Renderer.localBounds = scope.Bounds; Renderer.bounds = publishedWorldBounds;
        }

        internal void ValidateLiveScope()
        {
            if (retired || !Renderer || !Source.Source || beforeCullFrame != Time.frameCount || !Source.Source.forceRenderingOff
                || gpuDriven.Get(Renderer) || Source.Source.enabled != frameEnabled || Source.Source.gameObject.activeInHierarchy != frameActive)
                throw new NotSupportedException("Retained stock lost its live owned helper/source visibility or pre-cull suppression receipt.");
            ValidateLiveSelection();
            ValidateWorldTransform(); ValidatePublishedBounds();
        }

        internal void ValidateLiveSelection()
        {
            rootPlan.Mixed?.ValidateLive();
            if (Shader.globalMaximumLOD != globalMaximumLod)
                throw new NotSupportedException("The global Shader LOD selection input changed; retire and re-admit the retained stock view.");
            for (int index = 0; index < selectionShaders.Length; index++)
                if (!selectionShaders[index] || !selectionShaders[index].isSupported || selectionShaders[index].maximumLOD != maximumLods[index])
                    throw new NotSupportedException("An exact retained stock Shader disappeared, became unsupported or changed its native LOD selection input; retire and re-admit.");
            for (int slot = 0; slot < copies.Length; slot++)
            {
                var use = uses[slot];
                if (use == null) continue;
                // Cached effective feature selectors only; full native source/property proof stays cold.
                use.ValidateLiveNativeSelection();
                if (use.Current != null)
                {
                    currentPublications[slot].RequireLive(); continue;
                }
                if (use.RequiresCameraImage && (!copies[slot] || copies[slot].renderQueue != use.CameraImageQueue))
                    throw new NotSupportedException("The depth submission copy changed its admitted transparent queue.");
                if (use.CaptureOwner != null)
                    captureSlots[slot].ValidateRetainedCaptureLive();
                if (!use.Source || use.Source.shader != use.Shader.OriginalShader || !copies[slot] || copies[slot].shader != use.Shader.PrivateShader
                    || use.Shader.PreparedShader.NativeRole != null && (copies[slot].enableInstancing
                        || !copies[slot].IsKeywordEnabled(SupportContract.Keyword)
                        || !copies[slot].IsKeywordEnabled(NativeAuthoredSoleCameraProof.StereoKeyword))
                    || (use.Retained != null || use.Shader.PreparedShader.StructuralPrimary != null) && (!originalProbes[slot] || originalProbes[slot].shader != use.Shader.OriginalShader
                        || !privateProbes[slot] || privateProbes[slot].shader != use.Shader.PrivateShader))
                    throw new NotSupportedException("An exact retained stock source, private submission Material or independent selection probe lost its live identity.");
            }
        }

        private bool HelperIdentityMatches => child && child.activeSelf && child.transform.parent == transformLease.Parent
            && child.transform.childCount == 0 && child.scene == Source.Source.gameObject.scene
            && RetainedStockTransformDiagnostics.SameBits(child.transform.localPosition, Vector3.zero)
            && RetainedStockTransformDiagnostics.SameBits(child.transform.localRotation, Quaternion.identity)
            && RetainedStockTransformDiagnostics.SameBits(child.transform.localScale, Vector3.one);

        internal void ValidateBeforeCull()
        {
            ValidateLiveSelection(); ValidateWorldTransform(); ValidatePublishedBounds();
            optionalAudio?.Refresh(OrdinaryOptionalAudioBinding.ReadProducer());
            Source.Animation?.Publish(MeshCopy);
        }

        internal void ValidateStereoSelections(Camera camera, bool? activeStereo = null, bool? transparent = null)
        {
            for (int slot = 0; slot < stereoSelections.Length; slot++)
                if (stereoSelections[slot] != null && (!transparent.HasValue
                    || (copies[slot].renderQueue > RenderQueueRange.opaque.upperBound) == transparent.Value))
                    stereoSelections[slot].Validate(camera, activeStereo);
        }

        internal bool HasStereoSelection(bool transparent)
        {
            for (int slot = 0; slot < stereoSelections.Length; slot++)
                if ((stereoSelections[slot] != null || uses[slot]?.Shader?.PreparedShader.NativeScene == true)
                    && (copies[slot].renderQueue > RenderQueueRange.opaque.upperBound) == transparent) return true;
            return false;
        }

        internal void ValidateWorldTransform()
        {
            if (!Renderer || !Source.Source)
                throw new NotSupportedException("The retained stock source or private helper was destroyed before its owned camera scope drained.");
            var helperMatrix = Renderer.localToWorldMatrix;
            if (!HelperIdentityMatches || !helperMatrix.Equals(transformLease.AppliedWorldMatrix)
                || !Renderer.transform.localToWorldMatrix.Equals(transformLease.AppliedWorldMatrix))
                throw TransformFailure(Source.Source.localToWorldMatrix, helperMatrix, "AppliedPoseValidation");
        }

        // Explicit observer call only. Normal camera phases validate shared cached nodes once;
        // this independent cached-path traversal allocates evidence without changing the receipt.
        internal IReadOnlyDictionary<string, object> PoseEvidence()
        {
            var sourceMatrix = Source.Source.localToWorldMatrix;
            var helperMatrix = Renderer.localToWorldMatrix;
            var appliedMatrix = transformLease.AppliedWorldMatrix;
            return new Dictionary<string, object> {
                ["Frame"] = Time.frameCount, ["HelperIdentityMatches"] = HelperIdentityMatches,
                ["HelperRendererMatchesAppliedMirror"] = helperMatrix.Equals(appliedMatrix),
                ["HelperTransformMatchesAppliedMirror"] = Renderer.transform.localToWorldMatrix.Equals(appliedMatrix),
                ["CurrentMirrorMatchesAppliedWorldMatrix"] = transformLease.Parent.localToWorldMatrix.Equals(appliedMatrix),
                ["SourceRendererMatchesSourceTransform"] = sourceMatrix.Equals(Source.Source.transform.localToWorldMatrix),
                ["SourceVsHelperWorldEqual"] = sourceMatrix.Equals(helperMatrix),
                ["SourceBoundsMatchPublished"] = Source.Source.bounds.Equals(publishedWorldBounds),
                ["HelperBoundsMatchPublished"] = Renderer.bounds.Equals(publishedWorldBounds),
                ["SourceVsHelperWorld"] = RetainedStockTransformDiagnostics.Difference(RetainedStockTransformDiagnostics.Matrix(sourceMatrix), RetainedStockTransformDiagnostics.Matrix(helperMatrix)),
                ["AppliedMirrorWorld"] = RetainedStockTransformDiagnostics.Values(RetainedStockTransformDiagnostics.Matrix(appliedMatrix)),
                ["CachedPath"] = transformLease.FailureDiagnostics() };
        }

        private NotSupportedException TransformFailure(Matrix4x4 comparedSource, Matrix4x4 comparedHelper, string stage)
        {
            var failure = new NotSupportedException("The retained stock helper lost its exact owned identity or native applied mirror pose after camera synchronization. SourceRenderer="
                + RetainedStockTransformDiagnostics.Id(Source.Source) + ", HelperRenderer=" + RetainedStockTransformDiagnostics.Id(Renderer) + ", Stage=" + stage + ".");
            try
            {
                var sourceTransform = Source.Source.transform;
                var helperTransform = Renderer.transform;
                failure.Data[RetainedStockTransformDiagnostics.Key] = new Dictionary<string, object> {
                    ["Frame"] = Time.frameCount, ["Stage"] = stage,
                    ["SourceRendererId"] = RetainedStockTransformDiagnostics.Id(Source.Source), ["SourceName"] = Source.Source.name,
                    ["HelperRendererId"] = RetainedStockTransformDiagnostics.Id(Renderer),
                    ["GuardExpectedAppliedMirrorVsHelper"] = RetainedStockTransformDiagnostics.Difference(RetainedStockTransformDiagnostics.Matrix(transformLease.AppliedWorldMatrix), RetainedStockTransformDiagnostics.Matrix(comparedHelper)),
                    ["RawSourceVsHelperRendererMatrices"] = RetainedStockTransformDiagnostics.Difference(RetainedStockTransformDiagnostics.Matrix(comparedSource), RetainedStockTransformDiagnostics.Matrix(comparedHelper)),
                    ["CurrentSourceRendererVsTransform"] = RetainedStockTransformDiagnostics.Difference(RetainedStockTransformDiagnostics.Matrix(Source.Source.localToWorldMatrix), RetainedStockTransformDiagnostics.Matrix(sourceTransform.localToWorldMatrix)),
                    ["CurrentHelperRendererVsTransform"] = RetainedStockTransformDiagnostics.Difference(RetainedStockTransformDiagnostics.Matrix(Renderer.localToWorldMatrix), RetainedStockTransformDiagnostics.Matrix(helperTransform.localToWorldMatrix)),
                    ["CurrentSourceVsHelperTransforms"] = RetainedStockTransformDiagnostics.Difference(RetainedStockTransformDiagnostics.Matrix(sourceTransform.localToWorldMatrix), RetainedStockTransformDiagnostics.Matrix(helperTransform.localToWorldMatrix)),
                    ["MirrorLeafVsHelperTransform"] = RetainedStockTransformDiagnostics.Difference(RetainedStockTransformDiagnostics.Matrix(transformLease.Parent.localToWorldMatrix), RetainedStockTransformDiagnostics.Matrix(helperTransform.localToWorldMatrix)),
                    ["HelperLocalTrs"] = RetainedStockTransformDiagnostics.Values(RetainedStockTransformDiagnostics.Pose(helperTransform.localPosition, helperTransform.localRotation, helperTransform.localScale)),
                    ["CachedPath"] = transformLease.FailureDiagnostics(), ["PoseEvidence"] = PoseEvidence() };
            }
            catch (Exception diagnostic) when (!(diagnostic is OutOfMemoryException) && !(diagnostic is AccessViolationException))
            { failure.Data[RetainedStockTransformDiagnostics.Key] = new Dictionary<string, object> { ["CaptureError"] = diagnostic.ToString() }; }
            return failure;
        }

        internal void BeginRetirement()
        {
            if (retired) return;
            retired = true;
            transformLease?.BeginRetirement();
            if (Renderer) Renderer.forceRenderingOff = true;
        }

        internal void Retire(Action<Object> destroy)
        {
            if (destructionQueued) return;
            BeginRetirement();
            if (child) child.SetActive(false);
            if (Renderer) Renderer.sharedMaterials = Array.Empty<Material>();
            if (filter) filter.sharedMesh = null;
            rootPlan.RequireRendererGroupMaterialRetirement(copies.Where((copy, slot) => !borrowedMapped[slot]).ToArray());
            optionalAudio?.Dispose();
            foreach (var slot in currentSlots) slot.Retire();
            foreach (var binding in captureBindings) binding.Retire();
            foreach (var copy in copies.Where((copy, slot) => !borrowedMapped[slot]).Distinct())
                if (copy && !captureBindings.Any(binding => ReferenceEquals(binding.Copy, copy))) destroy(copy);
            foreach (var selection in stereoSelections.Where(selection => selection != null).Distinct()) selection.Dispose();
            foreach (var probe in originalProbes.Where((probe, slot) => stereoSelections[slot] == null)
                .Concat(privateProbes.Where((probe, slot) => stereoSelections[slot] == null)).Distinct())
                if (probe) destroy(probe);
            if (child) destroy(child);
            destructionQueued = true;
        }

        internal void PumpRelease()
        {
            if (!destructionQueued) return;
            foreach (var slot in currentSlots) slot.PumpRelease();
            foreach (var binding in captureBindings) binding.TryRelease();
            if (NativeObjectsReleased) transformLease?.Dispose();
        }
    }
}
