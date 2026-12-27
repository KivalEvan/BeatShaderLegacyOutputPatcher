using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    internal sealed class MixedFallbackMaterial
    {
        internal readonly LoadedUrpMaterialFallbackBundle Owner;
        internal readonly LoadedUrpMaterialFallbackBundle.Original Original;
        internal readonly Shader Shader;
        internal readonly PreparedUrpMaterialFallbackShader Prepared;
        internal readonly NativeUrpMaterialMappingReceipt Mapping;
        internal MixedFallbackMaterial(LoadedUrpMaterialFallbackBundle owner, LoadedUrpMaterialFallbackBundle.Original original,
            Shader shader, PreparedUrpMaterialFallbackShader prepared, NativeUrpMaterialMappingReceipt mapping)
        { Owner = owner; Original = original; Shader = shader; Prepared = prepared; Mapping = mapping; }
        internal void ValidateLive()
        {
            Owner.ValidateLive(Original, Shader);
            if (Mapping != null) Mapping.ValidateLive();
        }
    }

    // Slot decisions and ABI admission belong to the existing atomic renderer group.
    // Exact Material identities make this reusable without revisiting Shader metadata per camera.
    internal sealed class PreparedMixedMaterialSlots
    {
        private readonly Dictionary<Material, MixedFallbackMaterial> materials;
        internal readonly NativeUrpMaterialMappingReceipt[] Mappings;
        internal PreparedMixedMaterialSlots(IReadOnlyCollection<Material> selected, LoadedUrpMaterialFallbackBundle fallback, bool requireCopies)
        {
            if (fallback == null || selected == null || selected.Count == 0 || selected.Any(material => !material))
                throw new NotSupportedException("Mixed slots require an exact native fallback owner and a nonempty immutable selection.");
            materials = selected.Distinct().ToDictionary(material => material, material => fallback.PrepareMixedMaterial(material, requireCopies));
            Mappings = materials.Values.Select(value => value.Mapping).Where(value => value != null).Distinct().ToArray();
        }
        internal bool Contains(Material material) => material && materials.ContainsKey(material);
        // A mapped sibling keeps its original report through the exact color
        // receipt. Never add a companion shader to the source report table.
        internal bool OwnsRetainedCopy(Material material, IReadOnlyDictionary<Shader, ShaderConversionReport> reports)
        {
            if (!materials.TryGetValue(material, out var value) || value.Mapping == null
                || value.Mapping.Execution != UrpMaterialFallbackExecution.RetainedStockColor
                || !ReferenceEquals(value.Mapping.Copy, material)
                || !reports.TryGetValue(value.Mapping.OriginalShader, out var original)
                || !ReferenceEquals(original, value.Mapping.Prepared.Report)) return false;
            value.ValidateLive();
            return true;
        }
        internal Material Copy(Material source)
        {
            if (!materials.TryGetValue(source, out var value) || value.Mapping == null || !ReferenceEquals(value.Mapping.Copy, source))
                throw new NotSupportedException("A mixed helper requires the exact admitted mapped Material, never an inferred or original substitute.");
            value.ValidateLive(); return value.Mapping.Copy;
        }
        internal void AuthenticateDirectWrites(IEnumerable<RetainedStockMaterialUse> direct)
        {
            var writes = new HashSet<string>(StringComparer.Ordinal);
            var tags = new HashSet<string>(StringComparer.Ordinal);
            CollectDirectWrites(direct, writes, tags);
            AuthenticateAdditionalWrites(writes, tags);
        }
        internal static void CollectDirectWrites(IEnumerable<RetainedStockMaterialUse> direct, ISet<string> writes, ISet<string> tags)
        {
            var values = direct.ToArray();
            if (values.Length == 0) throw new NotSupportedException("A mixed group needs an independently owned Direct slot.");
            foreach (var use in values)
            {
                if (use.Current != null)
                {
                    foreach (string name in use.Current.Projection.CameraGlobalWriteNames) writes.Add(name);
                    tags.Add(PreparedRetainedStockCameraShader.ColorPassTag);
                    continue;
                }
                var prepared = use.Shader?.PreparedShader;
                if (prepared?.CameraGlobalWriteNames == null)
                    throw new NotSupportedException("This Direct owner has global inputs beyond the authenticated retained camera-buffer write set; mixed admission needs its complete write proof.");
                // The exact executable projection owns these writes; preserved caster/fallback
                // obligations on the complete original report are not executed by this owner.
                foreach (string name in prepared.CameraGlobalWriteNames) writes.Add(name);
                tags.Add(use.Shader.LightMode);
            }
        }
        internal void AuthenticateAdditionalWrites(IEnumerable<string> writes, IEnumerable<string> tags)
        {
            var writeIds = new HashSet<int>(writes.Select(UnityEngine.Shader.PropertyToID));
            var tagIds = new HashSet<ShaderTagId>(tags.Select(tag => new ShaderTagId(tag)));
            foreach (var material in materials.Values)
            {
                RequireSeparated(material.Prepared.Bindings, material.Prepared.SerializedPayloadSha256, writeIds,
                    UnityEngine.Shader.PropertyToID, tag => tagIds.Contains(new ShaderTagId(tag)));
            }
        }
        // Native ID resolution stays at the admission boundary; comparison uses those exact IDs.
        internal static void RequireSeparated(FallbackShaderBindingInventory inventory, string payloadSha256,
            ISet<int> writeIds, Func<string, int> propertyId, Func<string, bool> directTag)
        {
            if (!inventory.Complete || inventory.DerivedPayloadSha256 != payloadSha256
                || inventory.Names.Any(name => writeIds.Contains(propertyId(name))))
                throw new NotSupportedException("Direct global writes collide with a compiled mapped declaration or its native property ID.");
            if (inventory.PassTags.Any(tag => directTag(tag) || PreviewNativeStockTagHandoff.IsCameraTag(tag)))
                throw new NotSupportedException("Mapped and Direct private pass-tag selection overlaps.");
        }
        internal void ValidateLive()
        { foreach (var material in materials.Values) material.ValidateLive(); }
    }
}
