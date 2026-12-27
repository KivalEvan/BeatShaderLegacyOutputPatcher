using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        /// <summary>Reads a replayed original-SPI family with an explicit native one/two-object instanced camera producer.</summary>
        /// <param name="bytes">Exact converted archive, retained unchanged through resolution.</param>
        /// <param name="report">Complete associated original-SPI report.</param>
        /// <param name="family">The owner-qualified family, or null for an unsupported profile.</param>
        /// <returns>True only for complete ordinary instanced source pairs and supported native property banks.</returns>
        /// <remarks>No native load or resource allocation occurs. ResolveOriginalSpiInstancedCamera and explicit batch registration
        /// are required. Other selectors, source programs and the default non-object-instanced family remain unchanged.</remarks>
        public static bool TryReadOriginalSpiInstancedCameraFamily(byte[] bytes, ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => TryReadOriginalSpiCameraFamily(bytes, report, out family, null, true);

        private static IEnumerable<Field> OriginalSpiInstancedPropertyFields(PreviewMonoShaderContract contract)
        {
            if (contract.OriginalSpiInstancedCamera == null) return Array.Empty<Field>();
            var fields = OriginalSpiConsumedPropertyMembers(contract).Select(member => new Field { Name = member.Semantic, Offset = member.ByteOffset, Components = member.ComponentCount,
                    Type = 0, Rows = 0, Count = 1, ArraySize = 0 }).ToArray();
            Require(fields.All(field => contract.RetainedNativePropertyTypes.TryGetValue(field.Name, out int type)
                && (type == 0 || type == 1 || (type == 2 || type == 3) && field.Components == 1)),
                "Original-SPI instance properties require exact exposed scalar/vector Material ownership.");
            return fields;
        }

        internal static IEnumerable<RuntimeBufferParameter> OriginalSpiConsumedPropertyMembers(PreviewMonoShaderContract contract)
            => contract.OriginalSpiInstancedCamera.Stages.SelectMany(stage => stage.Arrays)
                .Where(array => array.SourceBufferName != "UnityInstancing_PerDraw0")
                .SelectMany(array => array.Members.Where(member => contract.OriginalSpiInstancedCamera.ConsumesMember(array, member)));
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        private IReadOnlyDictionary<string, bool> OriginalSpiCameraTargetStates(IReadOnlyDictionary<string, bool> sourceStates)
        {
            if (!RequiresOriginalSpiInstancedCameraOwner) return sourceStates;
            var target = sourceStates.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            target["INSTANCING_ON"] = true;
            return target;
        }

        /// <summary>Resolves a separately replayed object-instanced camera family through its actual original Material getter.</summary>
        /// <param name="source">Unchanged source Material, or the existing checked Color-only copy.</param>
        /// <param name="ownerPathId">Exact stored local Material owner.</param>
        /// <param name="getter">Borrowed original owning getter, retained with its assets until registration release.</param>
        /// <param name="colorCopy">Optional existing checked tint witness.</param>
        /// <returns>The exact instanced pass selection for explicit owned batch registration.</returns>
        /// <remarks>Call on Unity's creating main thread. Source enableInstancing must already be true and remains unchanged.
        /// Only the owned submission selects INSTANCING_ON. Native Material storage applies Color/Gamma/HDR semantics; the adapter
        /// does not reconstruct that storage or historic unread padding. No native draw is submitted here.</remarks>
        /// <exception cref="InvalidDataException">The exact source owner or getter disagrees.</exception>
        /// <exception cref="NotSupportedException">The family, source capability or selected cohort needs another producer.</exception>
        public PreviewMaterialPassSet ResolveOriginalSpiInstancedCamera(Material source, long ownerPathId,
            Func<long, UnityEngine.Object> getter, PreviewMaterialColorCopy colorCopy = null)
        {
            if (!RequiresOriginalSpiInstancedCameraOwner || !source || !source.enableInstancing)
                throw new NotSupportedException("Original-SPI instanced camera requires its separately read family and unchanged enabled source capability.");
            if (getter == null) throw new ArgumentNullException(nameof(getter));
            colorCopy?.Validate(); var original = colorCopy?.Original ?? source;
            if (!original || !original.enableInstancing || source.shader != original.shader || !originalSpiCameraOwners.Contains(ownerPathId)
                || getter(ownerPathId) != original || colorCopy != null && colorCopy.Material != source)
                throw new InvalidDataException("Original-SPI instanced camera requires its exact stored/native Material owner.");
            return Resolve(source, getter, colorCopy, ownerPathId,
                storedNativeMaterialFields: new PreviewStoredNativeMaterialFields(ownerPathId, originalSpiCameraFields));
        }
    }

    /// <summary>An explicit one/two-object owned camera batch using the same original Mesh, Material, submesh and pass.</summary>
    /// <remarks>Owners remain borrowed and untouched until registration release. Count2 is limited to opaque objects with the
    /// same visibility and scheduling state; no transparent regrouping, offset reset, split draw or property replica is inferred.</remarks>
    public sealed class PreviewOriginalSpiInstancedBatch
    {
        internal readonly MeshRenderer[] Owners;
        internal readonly PreviewMaterialPassSet Passes;
        internal readonly int Slot;
        /// <summary>Creates an immutable association; native resources are allocated only during registration.</summary>
        /// <param name="passes">Exact owner-resolved original-SPI object-instanced pass set.</param>
        /// <param name="owners">One or two distinct real MeshRenderer owners, in original logical object order.</param>
        /// <param name="materialSlot">The unchanged Material slot and corresponding original submesh.</param>
        /// <exception cref="ArgumentException">The association is incomplete or not an instanced pass.</exception>
        public PreviewOriginalSpiInstancedBatch(PreviewMaterialPassSet passes, IReadOnlyList<MeshRenderer> owners, int materialSlot = 0)
        {
            if (passes == null || passes.Contracts.Length != 1 || passes.Contracts[0].OriginalSpiInstancedCamera == null
                || owners == null || owners.Count < 1 || owners.Count > 2 || owners.Any(owner => !owner)
                || owners.Distinct().Count() != owners.Count || materialSlot < 0)
                throw new ArgumentException("Original-SPI instanced batches require one exact selected pass and one/two distinct current MeshRenderer owners.");
            Passes = passes; Owners = owners.ToArray(); Slot = materialSlot;
        }
    }

    public sealed partial class PreviewMonoShaderRuntime
    {
        /// <summary>Registers explicit original-SPI one/two-object camera batches with the normal complete-root guards.</summary>
        /// <param name="root">Complete borrowed original clone, retained until registration release.</param>
        /// <param name="batches">Every selected instanced owner exactly once, with unchanged Mesh/Material associations.</param>
        /// <param name="shaderContracts">Optional existing ordinary controlled Shader contracts for other complete source slots.</param>
        /// <param name="materialPasses">Optional existing exact Material pass sets for other complete source slots.</param>
        /// <returns>A reversible controlled registration owning only suppression, submission copies and target buffers.</returns>
        /// <remarks>Requires the current paired camera and supported native instancing. CommandBuffer.DrawMeshInstanced receives
        /// logical count1/2, actual owner matrices and an exact zero-base bank. Current SPI supplies two physical eye invocations
        /// per object. Native Unity instancing retains complete object/Props storage and Material Color/Gamma/HDR conversion.
        /// Raw GPU words and universal native delivery are not proved by registration.</remarks>
        /// <exception cref="ArgumentException">A batch or complete source association disagrees.</exception>
        /// <exception cref="NotSupportedException">The source, camera, native capability or scheduling needs an unsupported service.</exception>
        public PreviewMonoShaderRegistration RegisterWithOriginalSpiInstancedBatches(GameObject root,
            IReadOnlyList<PreviewOriginalSpiInstancedBatch> batches,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts = null,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses = null)
        {
            if (batches == null || batches.Count == 0 || batches.Any(batch => batch == null)) throw new ArgumentException("Explicit original-SPI instance batches are required.");
            var selected = materialPasses?.ToDictionary(pair => pair.Key, pair => pair.Value) ?? new Dictionary<Material, PreviewMaterialPassSet>();
            foreach (var batch in batches)
            {
                if (selected.TryGetValue(batch.Passes.Source, out var prior) && !ReferenceEquals(prior, batch.Passes))
                    throw new ArgumentException("An instanced source Material has conflicting exact pass selections.");
                selected[batch.Passes.Source] = batch.Passes;
            }
            return RegisterCore(root, shaderContracts ?? new Dictionary<Shader, PreviewMonoShaderContract>(), false, null, false,
                materialPasses: selected, originalSpiInstancedBatches: batches.ToArray());
        }
    }

    public sealed partial class PreviewMonoShaderRegistration
    {
        internal void AttachOriginalSpiInstancedBatches(IReadOnlyList<PreviewOriginalSpiInstancedBatch> batches)
        {
            var required = new HashSet<Draw>(draws.Where(draw => draw.Bindings?.Contract.OriginalSpiInstancedCamera != null));
            if (required.Count == 0 && (batches == null || batches.Count == 0)) return;
            if (batches == null) throw new NotSupportedException("Object-instanced selections require their explicit owned batch registration API.");
            foreach (var batch in batches)
            {
                var members = batch.Owners.Select(renderer => draws.SingleOrDefault(draw => draw.Renderer == renderer
                    && draw.Slot == batch.Slot && ReferenceEquals(draw.Bindings?.Contract, batch.Passes.Contracts.Single()))).ToArray();
                if (members.Any(draw => draw == null || !required.Remove(draw)) || members.Any(draw => draw.State.Mesh != members[0].State.Mesh
                    || draw.Submesh != members[0].Submesh || draw.Source != members[0].Source || draw.PassIndex != members[0].PassIndex)
                    || members.Length == 2 && (members[0].Source.renderQueue > 2500 || members.Any(draw => draw.Renderer.sortingOrder != members[0].Renderer.sortingOrder
                        || draw.Renderer.sortingLayerID != members[0].Renderer.sortingLayerID)))
                    throw new NotSupportedException("Original-SPI batch lost its distinct complete Mesh/Material/pass owners or supported opaque scheduling.");
                var primary = members[0];
                primary.OriginalSpiInstanceMembers = members;
                primary.Bindings.BindOriginalSpiInstances(members.Select(draw => draw.Bindings).ToArray());
                foreach (var follower in members.Skip(1)) follower.OriginalSpiInstanceFollower = true;
            }
            if (required.Count != 0) throw new NotSupportedException("Every selected original-SPI instanced draw requires exactly one explicit batch owner.");
        }
    }

    internal sealed partial class PreviewMonoBindings
    {
        private PreviewMonoBindings[] originalSpiInstanceOwners;
        private Matrix4x4[] originalSpiInstanceMatrices;
        private int originalSpiInstanceFrame = -1;
        private ColorSpace originalSpiInstanceColorSpace;
        private Dictionary<string, PreviewNativeShaderPropertyMetadata> originalSpiInstanceProperties;
        internal Matrix4x4[] OriginalSpiInstanceMatrices => originalSpiInstanceMatrices;

        internal void BindOriginalSpiInstances(PreviewMonoBindings[] owners)
        {
            if (contract.OriginalSpiInstancedCamera == null || owners == null || !contract.OriginalSpiInstancedCamera.ContainsOwnedDraw(owners.Length)
                || owners.Any(owner => owner == null || owner.source != source || !ReferenceEquals(owner.contract, contract)
                    || owner.originalSpiCameraMesh == null)) throw new NotSupportedException("Original-SPI instances require exact native object and shared Material input owners.");
            originalSpiInstanceOwners = (PreviewMonoBindings[])owners.Clone(); originalSpiInstanceMatrices = new Matrix4x4[owners.Length];
            originalSpiInstanceColorSpace = QualitySettings.activeColorSpace;
            originalSpiInstanceProperties = PreviewMonoShaderContract.OriginalSpiConsumedPropertyMembers(contract)
                .Select(member => member.Semantic).Distinct(StringComparer.Ordinal).ToDictionary(name => name,
                    name => PreviewNativeShaderPropertyMetadata.Read(shader, PropertyIndex(name)), StringComparer.Ordinal);
        }

        private void SnapshotOriginalSpiInstances()
        {
            if (contract.OriginalSpiInstancedCamera == null) return;
            ValidateOriginalSpiInstances(false);
            for (int at = 0; at < originalSpiInstanceOwners.Length; at++)
            {
                var renderer = originalSpiInstanceOwners[at].originalSpiCameraMesh.Renderer;
                var matrix = renderer.localToWorldMatrix;
                if (!Finite(matrix) || !Finite(renderer.worldToLocalMatrix)) throw new NotSupportedException("Original-SPI instance matrices must be finite actual current renderer values.");
                originalSpiInstanceMatrices[at] = matrix;
            }
            originalSpiInstanceFrame = Time.frameCount;
        }

        internal void ValidateOriginalSpiInstances(bool requireSnapshot)
        {
            if (contract.OriginalSpiInstancedCamera == null) return;
            if (!SystemInfo.supportsInstancing || originalSpiInstanceOwners == null || !source.enableInstancing
                || QualitySettings.activeColorSpace != originalSpiInstanceColorSpace
                || !contract.OriginalSpiInstancedCamera.ContainsOwnedDraw(originalSpiInstanceOwners.Length)
                || requireSnapshot && originalSpiInstanceFrame != Time.frameCount)
                throw new NotSupportedException("Original-SPI instances lost their explicit current producer, count, Color space or native instancing capability.");
            foreach (var pair in originalSpiInstanceProperties)
                if (!pair.Value.EquivalentTo(PreviewNativeShaderPropertyMetadata.Read(shader, PropertyIndex(pair.Key))))
                    throw new NotSupportedException("Original-SPI native property type, Color/Gamma/HDR flags or declaration changed: " + pair.Key + ".");
            for (int at = 0; at < originalSpiInstanceOwners.Length; at++)
            {
                var member = originalSpiInstanceOwners[at]; member.originalSpiCameraMesh.Validate();
                member.contract.ValidateOriginalSpiCameraOwner(source, member.Copy);
                if (requireSnapshot && !member.originalSpiCameraMesh.Renderer.localToWorldMatrix.Equals(originalSpiInstanceMatrices[at]))
                    throw new NotSupportedException("Original-SPI object matrix changed after the current batch snapshot.");
            }
        }
        private object OriginalSpiInstancedDiagnostics()
        {
            if (contract.OriginalSpiInstancedCamera == null) return null;
            return new Dictionary<string, object>
            {
                ["Programs"] = contract.OriginalSpiInstancedCamera.ProgramIndices,
                ["LogicalCount"] = originalSpiInstanceMatrices?.Length ?? 0,
                ["PhysicalCount"] = (originalSpiInstanceMatrices?.Length ?? 0) * 2,
                ["BaseInstanceBits"] = 0, ["FirstInstance"] = 0,
                ["CurrentFrameSnapshot"] = originalSpiInstanceFrame,
                ["SourceEnableInstancing"] = source && source.enableInstancing,
                ["OwnedEnableInstancing"] = Copy && Copy.enableInstancing,
                ["OwnedInstancingKeyword"] = Copy && Copy.IsKeywordEnabled("INSTANCING_ON"),
                ["ColorSpace"] = originalSpiInstanceColorSpace.ToString(),
                ["Owners"] = originalSpiInstanceOwners?.Select(member => new { Renderer = member.originalSpiCameraMesh.Renderer.GetInstanceID(), Material = member.source.GetInstanceID() }).ToArray(),
                ["NativeProperties"] = originalSpiInstanceProperties?.Keys.Select(name => {
                    int index = PropertyIndex(name); var type = shader.GetPropertyType(index);
                    var value = type == ShaderPropertyType.Float || type == ShaderPropertyType.Range
                        ? new Vector4(source.GetFloat(name), 0, 0, 0) : type == ShaderPropertyType.Color ? (Vector4)source.GetColor(name) : source.GetVector(name);
                    return new { Name = name, Type = type.ToString(), Flags = (int)shader.GetPropertyFlags(index),
                        Value = new[] { value.x, value.y, value.z, value.w } };
                }).ToArray(),
                ["Buffers"] = contract.OriginalSpiInstancedCamera.Stages.SelectMany(stage => stage.Arrays)
                    .Select(array => new { Name = array.SourceBufferName, array.Layout.ByteSize, array.Layout.ElementStrideBytes,
                        array.Layout.ReadableMasks, UnreadMembers = array.Members.Where(member => !contract.OriginalSpiInstancedCamera.ConsumesMember(array, member)).Select(member => member.Semantic).ToArray(),
                        Producer = "Native DrawMeshInstanced; exact actual matrices and unchanged shared Material properties" }).ToArray(),
                ["Policy"] = "Owned direct logical count1/2, zero base, current SPI multiplier2. Native object/Props storage retains shader flags and Color conversion. Source property blocks remain guarded; no historical unread padding or native buffer words are reconstructed.",
                ["RawGpuBankWordsVerified"] = false, ["PhysicalGpuDeliveryVerified"] = false
            };
        }

    }
}
