using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    // Native particles may carry unrelated engine blocks. Only inputs whose original values the viewer consumes are guarded.
    internal sealed class PreviewParticlePropertyBlockGuard
    {
        internal sealed class InputNames
        {
            internal string[] Properties, ConstantBuffers, StateProperties;
            internal static InputNames Read(PreviewMonoShaderContract contract)
            {
                var fields = contract.Buffers.SelectMany(b => b.Fields).Select(f => f.Name);
                var textures = contract.Textures.Select(t => t.Name);
                // A private alias does not give the scene permission to override an authored block.
                if (contract.UsesStaticSceneCube) textures = textures.Append("unity_SpecCube0");
                return new InputNames
                {
                    Properties = fields.Concat(fields.Where(n => n.EndsWith("_ST", StringComparison.Ordinal)).Select(n => n.Substring(0, n.Length - 3)))
                        .Concat(textures).Concat(contract.StateProperties).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToArray(),
                    ConstantBuffers = contract.Buffers.Select(b => b.Name).Concat(contract.Report.RuntimeBufferPlans
                        .Where(p => contract.Buffers.Any(b => b.Name == p.BindingName)).Select(p => p.SourceBufferName))
                        .Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToArray(),
                    StateProperties = contract.StateProperties
                };
            }
        }
        private sealed class Inputs
        {
            internal readonly string[] Properties, Buffers;
            internal readonly int[] PropertyIds, BufferIds;
            internal readonly bool[] NativeRetainedProperties, ObservedNativeRetainedProperties;
            internal Inputs(IEnumerable<string> properties, IEnumerable<string> buffers, IEnumerable<string> nativeRetained = null)
            {
                Properties = properties.Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToArray();
                Buffers = buffers.Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToArray();
                PropertyIds = Properties.Select(Shader.PropertyToID).ToArray(); BufferIds = Buffers.Select(Shader.PropertyToID).ToArray();
                var retained = new HashSet<string>(nativeRetained ?? Array.Empty<string>(), StringComparer.Ordinal);
                NativeRetainedProperties = Properties.Select(retained.Contains).ToArray();
                ObservedNativeRetainedProperties = new bool[Properties.Length];
            }
        }
        private sealed class Match
        {
            internal string Scope, Category, Name;
            internal int Id;
        }
        private readonly MaterialPropertyBlock rendererBlock = new MaterialPropertyBlock(), materialBlock = new MaterialPropertyBlock();
        private readonly InputNames[] names;
        private readonly Inputs wholeRenderer;
        private readonly Inputs[] slots;
        private readonly bool[] slotEmpty;
        private readonly string[] slotScopes, rendererScopes;
        private readonly List<Match> matches = new List<Match>();
        private readonly bool requireWholeRendererAbsent;
        private readonly List<Vector4> nativeFallbackTintValues;
        private static readonly int FallbackTintId = Shader.PropertyToID("_Color");
        private bool hasPropertyBlock, rendererEmpty;
        private int frame = -1;

        internal PreviewParticlePropertyBlockGuard(PreviewMonoShaderContract[] contracts)
            : this(contracts.Select(contract => new[] { contract }).ToArray()) { }

        internal PreviewParticlePropertyBlockGuard(PreviewMonoShaderContract[][] materialSlotContracts,
            IReadOnlyCollection<PreviewMonoShaderContract> boundPairedParticleBanks = null, string[][] slotBufferAliases = null)
        {
            names = materialSlotContracts.Select((contracts, slot) =>
            {
                var inputs = contracts.Select(InputNames.Read).ToArray();
                return new InputNames { Properties = inputs.SelectMany(input => input.Properties).Distinct(StringComparer.Ordinal).ToArray(),
                    ConstantBuffers = inputs.SelectMany(input => input.ConstantBuffers)
                        .Concat(slotBufferAliases?[slot] ?? Array.Empty<string>()).Distinct(StringComparer.Ordinal).ToArray(),
                    StateProperties = inputs.SelectMany(input => input.StateProperties).Distinct(StringComparer.Ordinal).ToArray() };
            }).ToArray();
            slots = names.Select((n, slot) => new Inputs(n.Properties, n.ConstantBuffers,
                PreviewMonoShaderContract.NativeParticleRetainedProperties(materialSlotContracts[slot], boundPairedParticleBanks))).ToArray();
            wholeRenderer = new Inputs(names.SelectMany(n => n.Properties), names.SelectMany(n => n.ConstantBuffers)); slotEmpty = new bool[slots.Length];
            slotScopes = Enumerable.Range(0, slots.Length).Select(slot => "materialSlot" + slot).ToArray();
            rendererScopes = Enumerable.Range(0, slots.Length).Select(slot => "wholeRendererForMaterialSlot" + slot).ToArray();
        }
        internal PreviewParticlePropertyBlockGuard(InputNames fixedInputs, bool retainNativeFallbackTint, InputNames trail = null)
        {
            names = trail == null ? new[] { fixedInputs } : new[] { fixedInputs, trail };
            slots = new Inputs[names.Length];
            for (int i = 0; i < slots.Length; i++)
                slots[i] = new Inputs(names[i].Properties, names[i].ConstantBuffers);
            wholeRenderer = trail == null || trail == fixedInputs
                ? new Inputs(fixedInputs.Properties, fixedInputs.ConstantBuffers)
                : new Inputs(fixedInputs.Properties.Concat(trail.Properties), fixedInputs.ConstantBuffers.Concat(trail.ConstantBuffers));
            slotEmpty = new bool[slots.Length];
            slotScopes = trail == null ? new[] { "materialSlot0" } : new[] { "materialSlot0", "materialSlot1" };
            rendererScopes = trail == null ? new[] { "wholeRendererForMaterialSlot0" } : new[] { "wholeRendererForMaterialSlot0", "wholeRendererForMaterialSlot1" };
            requireWholeRendererAbsent = true;
            if (retainNativeFallbackTint) nativeFallbackTintValues = new List<Vector4>(1);
        }
        internal void Validate(ParticleSystemRenderer renderer)
        {
            matches.Clear(); hasPropertyBlock = renderer.HasPropertyBlock(); frame = Time.frameCount;
            // GetPropertyBlock replaces these owned copies. No block is set, cleared or detached on the original renderer.
            renderer.GetPropertyBlock(rendererBlock); rendererEmpty = rendererBlock.isEmpty;
            if (requireWholeRendererAbsent) FindMatches(rendererBlock, wholeRenderer, "wholeRenderer");
            for (int slot = 0; slot < slots.Length; slot++)
            {
                // A disabled null trail slot has no contract and may disappear during native playback.
                if (slots[slot].PropertyIds.Length == 0 && slots[slot].BufferIds.Length == 0)
                { slotEmpty[slot] = true; continue; }
                renderer.GetPropertyBlock(materialBlock, slot); slotEmpty[slot] = materialBlock.isEmpty;
                // A nonempty per-material block replaces the whole renderer block, rather than merging individual keys.
                // Unity exposes no per-slot block-presence query: an empty copy is conservatively checked against the renderer block.
                if (slotEmpty[slot]) { if (!requireWholeRendererAbsent) FindMatches(rendererBlock, slots[slot], rendererScopes[slot]); }
                else FindMatches(materialBlock, slots[slot], slotScopes[slot]);
            }
            if (matches.Count != 0)
                throw new NotSupportedException("Native particle renderer " + renderer.GetInstanceID() + " has consumed shader property-block overrides: "
                    + string.Join("; ", matches.Select(m => m.Scope + "/" + m.Category + "/" + m.Name + " (ID " + m.Id + ")"))
                    + ". Original native blocks remain untouched; these overrides need a faithful input service before preview.");
        }
        private void FindMatches(MaterialPropertyBlock block, Inputs inputs, string scope)
        {
            for (int i = 0; i < inputs.PropertyIds.Length; i++)
            {
                int id = inputs.PropertyIds[i];
                bool present = block.HasProperty(id) || nativeFallbackTintValues != null && id == FallbackTintId
                    && (block.HasBuffer(id) || block.HasConstantBuffer(id));
                bool retained = present && (inputs.NativeRetainedProperties[i]
                    || nativeFallbackTintValues != null && id == FallbackTintId
                        && NativeUrpMaterialMappingReceipt.IsStockTintPropertyBlockValue(block, id, nativeFallbackTintValues));
                inputs.ObservedNativeRetainedProperties[i] = retained;
                if (present && !retained)
                    matches.Add(new Match { Scope = scope, Category = "property", Name = inputs.Properties[i], Id = id });
            }
            for (int i = 0; i < inputs.BufferIds.Length; i++)
                if (block.HasConstantBuffer(inputs.BufferIds[i])) matches.Add(new Match { Scope = scope, Category = "constantBuffer", Name = inputs.Buffers[i], Id = inputs.BufferIds[i] });
        }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["RequiresWholeAndSlotAbsence"] = requireWholeRendererAbsent, ["Frame"] = frame, ["HasNativePropertyBlock"] = hasPropertyBlock, ["WholeRendererCopyEmpty"] = rendererEmpty,
            ["MaterialSlotCopiesEmpty"] = slotEmpty.ToArray(),
            ["NoConsumedOverrides"] = matches.Count == 0 && !wholeRenderer.ObservedNativeRetainedProperties.Any(present => present)
                && slots.All(input => !input.ObservedNativeRetainedProperties.Any(present => present)),
            ["NoUnservicedConsumedOverrides"] = matches.Count == 0,
            ["CheckedBlockSources"] = slotEmpty.Select((empty, slot) => slots[slot].PropertyIds.Length == 0 && slots[slot].BufferIds.Length == 0
                ? "noConsumedInputs" : empty ? rendererScopes[slot] : slotScopes[slot]).ToArray(),
            ["NativeRetainedSlotProperties"] = slots.Select(input => input.Properties.Where((name, index) => input.NativeRetainedProperties[index]).ToArray()).ToArray(),
            ["ObservedNativeRetainedRendererBlockProperties"] = wholeRenderer.Properties.Where((name, index) => wholeRenderer.ObservedNativeRetainedProperties[index]).ToArray(),
            ["ObservedNativeRetainedBlockProperties"] = slots.Select(input => input.Properties.Where((name, index) => input.ObservedNativeRetainedProperties[index]).ToArray()).ToArray(),
            ["MatchedOverrides"] = matches.Select(m => new Dictionary<string, object>
            { ["Scope"] = m.Scope, ["Category"] = m.Category, ["Name"] = m.Name, ["PropertyId"] = m.Id }).ToArray(),
            ["GuardedWholeRendererProperties"] = wholeRenderer.Properties.ToArray(), ["GuardedWholeRendererConstantBuffers"] = wholeRenderer.Buffers.ToArray(),
            ["GuardedMaterialSlots"] = names.Select((n, slot) => new Dictionary<string, object>
            { ["MaterialSlot"] = slot, ["Properties"] = n.Properties.ToArray(), ["ConstantBuffers"] = n.ConstantBuffers.ToArray(), ["NamedRenderStateProperties"] = n.StateProperties.ToArray() }).ToArray(),
            ["Policy"] = "Nonempty per-material blocks replace the whole renderer block. Empty per-slot copies conservatively check the renderer block. Qualified native Material fields use Unity's property-block precedence without CPU value readback. Constant-buffer overrides, render state, textures and separately uploaded inputs remain guarded. Original blocks are untouched."
        };
    }
}
