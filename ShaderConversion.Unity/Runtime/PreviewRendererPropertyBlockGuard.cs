using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    // Native renderer blocks may contain unrelated values. Guard only inputs consumed by the controlled draw.
    internal sealed class PreviewRendererPropertyBlockGuard
    {
        private sealed class Inputs
        {
            internal readonly string[] Properties, Buffers;
            internal readonly int[] PropertyIds, BufferIds;
            internal readonly bool[] SuppliedProperties, NativeRetainedProperties;
            internal Inputs(IEnumerable<string> properties, IEnumerable<string> buffers, IEnumerable<string> supplied = null, IEnumerable<string> nativeRetained = null)
            {
                Properties = properties.Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToArray();
                Buffers = buffers.Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToArray();
                PropertyIds = Properties.Select(Shader.PropertyToID).ToArray(); BufferIds = Buffers.Select(Shader.PropertyToID).ToArray();
                var provided = new HashSet<string>(supplied ?? Array.Empty<string>(), StringComparer.Ordinal);
                SuppliedProperties = Properties.Select(provided.Contains).ToArray();
                var retained = new HashSet<string>(nativeRetained ?? Array.Empty<string>(), StringComparer.Ordinal);
                NativeRetainedProperties = Properties.Select(retained.Contains).ToArray();
            }
        }
        private sealed class Match
        {
            internal string Scope, Category, Name;
            internal int Id;
            internal bool AmbiguousSlotPresence;
        }
        private readonly MaterialPropertyBlock rendererBlock = new MaterialPropertyBlock(), materialBlock = new MaterialPropertyBlock();
        private readonly PreviewParticlePropertyBlockGuard.InputNames[] names;
        private readonly Inputs wholeRenderer;
        private readonly Inputs[] slots;
        private readonly string[] capturedSlotSources;
        private readonly string[][] capturedSlotReports;
        private readonly bool[] slotEmpty;
        private readonly string[] slotScopes, rendererScopes;
        private readonly List<Match> matches = new List<Match>();
        private bool hasPropertyBlock, rendererEmpty, retired;
        private int frame = -1;

        internal PreviewRendererPropertyBlockGuard(PreviewMonoShaderContract[] contracts)
            : this(contracts.Select(contract => new[] { contract }).ToArray()) { }

        internal PreviewRendererPropertyBlockGuard(PreviewMonoShaderContract[][] materialSlotContracts, string[][] suppliedProperties = null, string[][] nativeRetainedProperties = null, Material[] sourceMaterials = null)
        {
            capturedSlotSources = Enumerable.Range(0, materialSlotContracts.Length).Select(slot => sourceMaterials != null
                && slot < sourceMaterials.Length ? SourceIdentity(sourceMaterials[slot]) : "<source not captured>").ToArray();
            capturedSlotReports = materialSlotContracts.Select(contracts => contracts.Select(contract =>
                "member '" + contract.Report.SerializedFile + "', Shader PathID " + contract.Report.ShaderPathId
                + ", pass " + contract.PassIndex + ", exact stored-field owner "
                + (contract.StoredNativeMaterialOwner == null ? "<unavailable>" : contract.StoredNativeMaterialOwner.Fields.Owner.ToString())
                + ", stored owner candidates [" + string.Join(",", contract.StoredMaterialOwners ?? Array.Empty<long>()) + "]").ToArray()).ToArray();
            if (suppliedProperties != null && suppliedProperties.Length != materialSlotContracts.Length)
                throw new ArgumentException("Static property providers must describe every exact material slot.", nameof(suppliedProperties));
            if (nativeRetainedProperties != null && nativeRetainedProperties.Length != materialSlotContracts.Length)
                throw new ArgumentException("Native retained properties must describe every exact material slot.", nameof(nativeRetainedProperties));
            names = materialSlotContracts.Select(contracts =>
            {
                var inputs = contracts.Select(PreviewParticlePropertyBlockGuard.InputNames.Read).ToArray();
                return new PreviewParticlePropertyBlockGuard.InputNames { Properties = inputs.SelectMany(input => input.Properties).Distinct(StringComparer.Ordinal).ToArray(),
                    ConstantBuffers = inputs.SelectMany(input => input.ConstantBuffers).Distinct(StringComparer.Ordinal).ToArray(),
                    StateProperties = inputs.SelectMany(input => input.StateProperties).Distinct(StringComparer.Ordinal).ToArray() };
            }).ToArray();
            slots = names.Select((n, slot) =>
            {
                var supplied = suppliedProperties == null ? Array.Empty<string>() : suppliedProperties[slot];
                if (supplied == null || supplied.Any(name => !n.Properties.Contains(name) || n.StateProperties.Contains(name)))
                    throw new ArgumentException("Static property providers cannot exempt render-state or unconsumed names.", nameof(suppliedProperties));
                var retained = nativeRetainedProperties == null ? Array.Empty<string>() : nativeRetainedProperties[slot];
                if (retained == null || retained.Any(name => !n.Properties.Contains(name) || n.StateProperties.Contains(name)))
                    throw new ArgumentException("Native renderer delivery cannot exempt render state or unconsumed names.", nameof(nativeRetainedProperties));
                return new Inputs(n.Properties, n.ConstantBuffers, supplied, retained);
            }).ToArray();
            wholeRenderer = new Inputs(names.SelectMany(n => n.Properties), names.SelectMany(n => n.ConstantBuffers)); slotEmpty = new bool[slots.Length];
            slotScopes = Enumerable.Range(0, slots.Length).Select(slot => "materialSlot" + slot).ToArray();
            rendererScopes = Enumerable.Range(0, slots.Length).Select(slot => "ambiguousWholeRendererForMaterialSlot" + slot).ToArray();
        }
        internal void Validate(Renderer renderer)
        {
            if (retired) throw new ObjectDisposedException(nameof(PreviewRendererPropertyBlockGuard));
            matches.Clear(); hasPropertyBlock = renderer.HasPropertyBlock(); frame = Time.frameCount;
            // GetPropertyBlock replaces these owned copies. No block is set, cleared or detached on the original renderer.
            renderer.GetPropertyBlock(rendererBlock); rendererEmpty = rendererBlock.isEmpty;
            for (int slot = 0; slot < slots.Length; slot++)
            {
                // A material slot without consumed inputs needs no block read.
                if (slots[slot].PropertyIds.Length == 0 && slots[slot].BufferIds.Length == 0)
                { slotEmpty[slot] = true; continue; }
                renderer.GetPropertyBlock(materialBlock, slot); slotEmpty[slot] = materialBlock.isEmpty;
                // Explicit-empty slot blocks replace the whole block, but read back exactly like absent slots.
                // Without a presence query, consumed whole-renderer overrides cannot be resolved even when CPU-supplied.
                if (!slotEmpty[slot]) FindMatches(materialBlock, slots[slot], slotScopes[slot]);
                else if (!rendererEmpty) FindMatches(rendererBlock, slots[slot], rendererScopes[slot], ambiguousSlotPresence: true);
            }
            if (matches.Count != 0)
            {
                var transform = renderer.transform;
                var path = transform.name + "[" + transform.GetSiblingIndex() + "]";
                while (transform.parent) { transform = transform.parent; path = transform.name + "[" + transform.GetSiblingIndex() + "]/" + path; }
                throw new NotSupportedException("Native renderer " + renderer.GetInstanceID() + " has unsupported or ambiguous consumed shader property-block overrides: "
                    + string.Join("; ", matches.Select(m => m.Scope + "/" + m.Category + "/" + m.Name + " (ID " + m.Id + ")" + (m.AmbiguousSlotPresence ? " [absent/explicit-empty slot ambiguous]" : "")))
                    + ". Original native blocks remain untouched; nonempty slot inputs need an exact provider; empty slot readback cannot resolve consumed whole-renderer overrides."
                    + " Renderer '" + path + "' (" + renderer.GetType().Name + "); captured slots: ["
                    + string.Join("; ", capturedSlotSources.Select((identity, slot) => slot + ": " + identity
                        + "; reports: [" + string.Join("; ", capturedSlotReports[slot]) + "]")) + "].");
            }
        }
        private static string SourceIdentity(Material material)
        {
            if (!material) return "<null>";
            var shader = material.shader;
            return "Material '" + material.name + "' (instance " + material.GetInstanceID() + ", instancing=" + material.enableInstancing
                + "), Shader '" + (shader ? shader.name : "<none>") + "' (instance " + (shader ? shader.GetInstanceID() : 0) + ")";
        }
        private void FindMatches(MaterialPropertyBlock block, Inputs inputs, string scope, bool ambiguousSlotPresence = false)
        {
            for (int i = 0; i < inputs.PropertyIds.Length; i++)
                if (!inputs.NativeRetainedProperties[i] && (ambiguousSlotPresence || !inputs.SuppliedProperties[i]) && block.HasProperty(inputs.PropertyIds[i]))
                    matches.Add(new Match { Scope = scope, Category = "property", Name = inputs.Properties[i], Id = inputs.PropertyIds[i], AmbiguousSlotPresence = ambiguousSlotPresence });
            for (int i = 0; i < inputs.BufferIds.Length; i++)
                if (block.HasConstantBuffer(inputs.BufferIds[i])) matches.Add(new Match { Scope = scope, Category = "constantBuffer", Name = inputs.Buffers[i], Id = inputs.BufferIds[i], AmbiguousSlotPresence = ambiguousSlotPresence });
        }
        internal void Retire()
        {
            retired = true; rendererBlock.Clear(); materialBlock.Clear(); matches.Clear();
        }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["Frame"] = frame, ["HasNativePropertyBlock"] = hasPropertyBlock, ["WholeRendererCopyEmpty"] = rendererEmpty,
            ["MaterialSlotCopiesEmpty"] = slotEmpty.ToArray(), ["NoUnservicedConsumedOverrides"] = matches.Count == 0, ["Retired"] = retired,
            ["NoAmbiguousConsumedOverrides"] = !matches.Any(match => match.AmbiguousSlotPresence),
            ["CapturedSlotSources"] = capturedSlotSources.ToArray(),
            ["CapturedSlotReports"] = capturedSlotReports.Select(reports => reports.ToArray()).ToArray(),
            ["NativeRetainedSlotProperties"] = slots.Select(input => input.Properties.Where((name, index) => input.NativeRetainedProperties[index]).ToArray()).ToArray(),
            ["CpuProvidedSlotProperties"] = slots.Select(input => input.Properties.Where((name, index) => input.SuppliedProperties[index]).ToArray()).ToArray(),
            ["CheckedBlockSources"] = slotEmpty.Select((empty, slot) => slots[slot].PropertyIds.Length == 0 && slots[slot].BufferIds.Length == 0
                ? "noConsumedInputs" : empty ? rendererScopes[slot] : slotScopes[slot]).ToArray(),
            ["MatchedOverrides"] = matches.Select(m => new Dictionary<string, object>
            { ["Scope"] = m.Scope, ["Category"] = m.Category, ["Name"] = m.Name, ["PropertyId"] = m.Id, ["AmbiguousSlotPresence"] = m.AmbiguousSlotPresence }).ToArray(),
            ["GuardedWholeRendererProperties"] = wholeRenderer.Properties.ToArray(), ["GuardedWholeRendererConstantBuffers"] = wholeRenderer.Buffers.ToArray(),
            ["GuardedMaterialSlots"] = names.Select((n, slot) => new Dictionary<string, object>
            { ["MaterialSlot"] = slot, ["Properties"] = n.Properties.ToArray(), ["ConstantBuffers"] = n.ConstantBuffers.ToArray(), ["NamedRenderStateProperties"] = n.StateProperties.ToArray() }).ToArray(),
            ["Policy"] = "Nonempty per-material blocks replace the whole renderer block. Empty slot copies cannot distinguish absent from explicit-empty blocks, so every consumed whole-renderer override rejects even if CPU-provided. Unrelated whole-renderer keys are allowed only when consumed inputs are absent. Separate complete native static DrawRenderer contracts retain only their typed material-group fields without CPU block resolution. Private inputs, all constant buffers and render state remain guarded. Original blocks untouched; converted GPU delivery unverified."
        };
    }
}
