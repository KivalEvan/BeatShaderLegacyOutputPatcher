using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // CPU snapshots of exact original static-renderer values, packed only into this slot/pass's owned buffers.
    internal sealed class PreviewStaticPropertyInputs
    {
        internal sealed class Input
        {
            internal PreviewMonoShaderContract.Field Field;
            internal ShaderPropertyType Type;
            internal int Id;
            internal bool Overridden;
            internal Vector4 Value;
        }
        [StructLayout(LayoutKind.Explicit)]
        private struct Word { [FieldOffset(0)] internal float Float; [FieldOffset(0)] internal int Bits; }
        private readonly MeshRenderer renderer;
        private readonly Material source;
        private readonly Shader shader;
        private readonly int slot;
        private readonly Input[] inputs;
        private readonly Dictionary<PreviewMonoShaderContract.Field, Input> fields;
        private readonly HashSet<string> names;
        private readonly List<Material> materials = new List<Material>();
        private MaterialPropertyBlock slotBlock;
        private List<float> floatArray;
        private List<Vector4> vectorArray;
        private PreviewRendererPropertyBlockGuard guard;
        private bool retired, snapshotUsesSlot, snapshotHasBlock;
        private int snapshotFrame = -1, snapshots, validations, overrideReads;

        internal PreviewStaticPropertyInputs(MeshRenderer renderer, Material source, int slot, Input[] inputs)
        {
            this.renderer = renderer; this.source = source; shader = source.shader; this.slot = slot;
            var supported = inputs.Where(SupportedLayout)
                .Where(input => inputs.Where(other => other.Field.Name == input.Field.Name).All(SupportedLayout)).ToArray();
            this.inputs = supported.GroupBy(input => input.Id).Select(group =>
            {
                var first = group.First();
                if (group.Any(input => input.Type != first.Type || input.Field.Name != first.Field.Name)) throw new NotSupportedException("Static property inputs disagree on their exact native name or type.");
                return first;
            }).ToArray();
            var byId = this.inputs.ToDictionary(input => input.Id);
            fields = supported.GroupBy(input => input.Field).ToDictionary(group => group.Key, group => byId[group.First().Id]);
            names = new HashSet<string>(supported.Select(input => input.Field.Name), StringComparer.Ordinal);
            ValidateOwner(renderer, slot);
        }
        internal bool Supplies(string name) => !retired && names.Contains(name);
        internal void BindGuard(PreviewRendererPropertyBlockGuard value)
        {
            if (retired || value == null || guard != null && !ReferenceEquals(guard, value))
                throw new NotSupportedException("Static property inputs require their unchanged owning renderer/slot block guard.");
            guard = value;
            Snapshot(renderer, slot);
        }
        private void ValidateOwner(Renderer actual, int materialSlot)
        {
            if (retired) throw new ObjectDisposedException(nameof(PreviewStaticPropertyInputs));
            if (!renderer || actual != renderer || materialSlot != slot || !source || !shader || source.shader != shader)
                throw new NotSupportedException("Static property input renderer, source Material, Shader or slot ownership changed.");
            materials.Clear(); renderer.GetSharedMaterials(materials);
            if (slot < 0 || slot >= materials.Count || materials[slot] != source)
                throw new NotSupportedException("Static property input no longer owns its exact original material slot.");
        }
        private static bool SupportedLayout(Input input)
            => input.Field.Type == 0 && input.Field.Rows == 0 && input.Field.Count == 1 && input.Field.ArraySize == 0
                && (input.Type == ShaderPropertyType.Float || input.Type == ShaderPropertyType.Range ? input.Field.Components == 1
                    : (input.Type == ShaderPropertyType.Vector || input.Type == ShaderPropertyType.Color) && input.Field.Components == 4);

        private MaterialPropertyBlock ReadEffectiveBlock(out bool hasBlock, out bool usesSlot)
        {
            hasBlock = renderer.HasPropertyBlock(); usesSlot = false;
            if (!hasBlock) return null;
            if (guard == null) throw new NotSupportedException("A new static property block appeared without its exact consumed-input guard.");
            if (slotBlock == null) slotBlock = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(slotBlock, slot);
            usesSlot = !slotBlock.isEmpty;
            // Empty readback cannot distinguish absent from explicit-empty slot blocks.
            // The guard rejects every consumed whole-renderer override in that case, so Material fallback is safe.
            return usesSlot ? slotBlock : null;
        }
        private bool Read(Input input, MaterialPropertyBlock block, out Vector4 value)
        {
            value = default;
            if (block == null || !block.HasProperty(input.Id)) return false;
            if (block.HasInteger(input.Id) || block.HasMatrix(input.Id) || block.HasTexture(input.Id)
                || block.HasBuffer(input.Id) || block.HasConstantBuffer(input.Id)) throw Shape(input);
            if (input.Type == ShaderPropertyType.Float || input.Type == ShaderPropertyType.Range)
            {
                if (!block.HasFloat(input.Id) || block.HasVector(input.Id)) throw Shape(input);
                if (floatArray == null) floatArray = new List<float>();
                floatArray.Clear(); block.GetFloatArray(input.Id, floatArray);
                float scalar = block.GetFloat(input.Id);
                // Native scalar and one-element array setters return the same one-element payload.
                if (floatArray.Count != 1 || !SameWords(floatArray[0], scalar)) throw Shape(input);
                value = new Vector4(scalar, 0, 0, 0);
            }
            else
            {
                if (block.HasFloat(input.Id) || (input.Type == ShaderPropertyType.Color ? !block.HasColor(input.Id) : !block.HasVector(input.Id))) throw Shape(input);
                if (vectorArray == null) vectorArray = new List<Vector4>();
                vectorArray.Clear(); block.GetVectorArray(input.Id, vectorArray);
                // GetColor converts the stored active-space value back to sRGB. Constant buffers need the stored words.
                value = block.GetVector(input.Id);
                if (vectorArray.Count != 1 || !SameWords(vectorArray[0], value)) throw Shape(input);
            }
            return true;
        }
        private static NotSupportedException Shape(Input input)
            => new NotSupportedException("Static property block input requires its exact native " + input.Type + " scalar/float4 layout and one payload element matching the typed getter words: " + input.Field.Name + ". Multi-element payloads and coercion are unsupported; scalar versus one-element-array setter origin cannot be distinguished.");
        internal void Snapshot(Renderer actual, int materialSlot)
        {
            snapshotFrame = -1;
            ValidateOwner(actual, materialSlot);
            guard?.Validate(renderer);
            var block = ReadEffectiveBlock(out snapshotHasBlock, out snapshotUsesSlot);
            foreach (var input in inputs)
            {
                input.Overridden = Read(input, block, out input.Value);
                if (input.Overridden) overrideReads++;
            }
            snapshotFrame = Time.frameCount; snapshots++;
        }
        internal bool TryValue(PreviewMonoShaderContract.Field field, out Vector4 value)
        {
            value = default;
            if (retired || snapshotFrame != Time.frameCount)
                throw new NotSupportedException("Static property inputs require the current owning slot snapshot before buffer packing.");
            if (!fields.TryGetValue(field, out var input) || !input.Overridden) return false;
            value = input.Value; return true;
        }
        internal void ValidateSnapshot()
        {
            ValidateOwner(renderer, slot);
            if (snapshotFrame != Time.frameCount) throw new NotSupportedException("Static property input snapshot expired before submission.");
            guard?.Validate(renderer);
            var block = ReadEffectiveBlock(out var hasBlock, out var usesSlot);
            if (hasBlock != snapshotHasBlock || usesSlot != snapshotUsesSlot)
                throw new NotSupportedException("Static property block source/slot precedence changed after input upload.");
            foreach (var input in inputs)
            {
                bool overridden = Read(input, block, out var value);
                if (overridden != input.Overridden || overridden && !SameWords(value, input.Value))
                    throw new NotSupportedException("Static property block value changed after input upload: " + input.Field.Name + ".");
            }
            validations++;
        }
        private static bool SameWords(float first, float second)
            => new Word { Float = first }.Bits == new Word { Float = second }.Bits;
        private static bool SameWords(Vector4 first, Vector4 second)
        {
            for (int i = 0; i < 4; i++) if (!SameWords(first[i], second[i])) return false;
            return true;
        }
        internal void Retire()
        {
            retired = true; guard = null; slotBlock?.Clear(); slotBlock = null;
            floatArray?.Clear(); vectorArray?.Clear(); materials.Clear();
        }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["RendererId"] = renderer ? renderer.GetInstanceID() : 0, ["MaterialSlot"] = slot,
            ["SourceMaterialId"] = source ? source.GetInstanceID() : 0, ["SourceShaderId"] = shader ? shader.GetInstanceID() : 0,
            ["Frame"] = snapshotFrame, ["SnapshotCount"] = snapshots, ["SubmissionValidationCount"] = validations,
            ["OverrideReadCount"] = overrideReads, ["HasNativeBlock"] = snapshotHasBlock,
            ["EffectiveBlockSource"] = snapshotUsesSlot ? "materialSlot" : "Material",
            ["NativeBlockCopiesAllocated"] = slotBlock != null, ["Retired"] = retired,
            ["Inputs"] = inputs.Select(input => new { input.Field.Name, input.Field.Offset, input.Field.Components,
                NativeType = input.Type.ToString(), input.Overridden, Value = input.Overridden ? (object)input.Value : null }).ToArray(),
            ["Policy"] = "Exact Float32 scalar/float4 slot payloads and matching typed getter words packed into owned buffers, including raw stored Color vectors. Scalar and one-element-array setter origins are indistinguishable. Empty slot readback uses Material fallback only after the guard excludes every consumed whole-renderer override. Native blocks untouched; converted GPU delivery unverified."
        };
    }
}
