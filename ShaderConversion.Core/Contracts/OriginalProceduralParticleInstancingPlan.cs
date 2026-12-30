using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>The measured original particle structured-SRV index and record contract, not a native draw certificate.</summary>
    /// <remarks>Preserve the original SRV identity, view, capacity, stride and every record bit. The original Int32 base
    /// participates in the retained UInt32 IADD without an inferred range or capacity. Paired stereo requires actual
    /// shader-entry values P=2*V+E for both eyes; no host matrices, particle data or dispatch are supplied.</remarks>
    public sealed class OriginalProceduralParticleInstancingPlan
    {
        /// <summary>Creates the exact vertex contract. The base register is a constant-buffer slot, not the structured SRV slot.</summary>
        /// <param name="baseBufferRegister">Original UnityDrawCallInfo slot, in 0..14.</param>
        /// <param name="shadowCaster">True for the original shadow vertex family; false for its unlit forward family.</param>
        /// <param name="alphaBlend">Whether the shadow vertex also consumes the original animation frame.</param>
        /// <param name="pairedStereo">True for P=2*V+E adaptation; false retains the original MONO input.</param>
        /// <exception cref="ArgumentOutOfRangeException">The base slot is outside 0..14.</exception>
        public OriginalProceduralParticleInstancingPlan(int baseBufferRegister, bool shadowCaster, bool alphaBlend, bool pairedStereo)
            : this(baseBufferRegister, shadowCaster, alphaBlend, pairedStereo, false) { }

        /// <summary>Creates a measured particle layout with an additional retained forward/deferred inverse reconstruction.</summary>
        /// <remarks>The additional inverse applies only to the original lit particle cohort; Core still proves its exact RCP count and every structured read.</remarks>
        public OriginalProceduralParticleInstancingPlan(int baseBufferRegister, bool shadowCaster, bool alphaBlend, bool pairedStereo, bool reconstructForwardInverse)
            : this(baseBufferRegister, shadowCaster, alphaBlend, pairedStereo, reconstructForwardInverse, false) { }

        /// <summary>Creates the same measured layout with an original UInt32 ordinary output that every linked fragment leaves undeclared and unread.</summary>
        /// <remarks>The exact vertex MOV retains the logical original instance in paired stereo. This does not authorize a consumed or interpolated integer varying.</remarks>
        public OriginalProceduralParticleInstancingPlan(int baseBufferRegister, bool shadowCaster, bool alphaBlend, bool pairedStereo, bool reconstructForwardInverse, bool transfersUnusedInstanceId)
        {
            if (baseBufferRegister < 0 || baseBufferRegister >= 15) throw new ArgumentOutOfRangeException(nameof(baseBufferRegister));
            BaseBufferRegister = baseBufferRegister;
            ShadowCaster = shadowCaster;
            ReconstructForwardInverse = reconstructForwardInverse;
            TransfersUnusedInstanceId = transfersUnusedInstanceId;
            AlphaBlend = alphaBlend;
            PairedStereo = pairedStereo;
            var words = Enumerable.Range(0, 12).ToList();
            if (!shadowCaster) words.Add(12);
            if (!shadowCaster || alphaBlend) words.Add(13);
            ReadableWordOffsets = Array.AsReadOnly(words.Select(w => w * 4).ToArray());
        }
        /// <summary>Original genuine UInt32 scalar-x SV_InstanceID register.</summary>
        public int InputRegister { get; } = 4;

        // Transform-only particle draws need no packed color or animation frame.
        // The input is derived from the original signature and checked again in the
        // actual instructions, including the base addition and unused output.
        internal bool TransformOnly { get; }
        internal OriginalProceduralParticleInstancingPlan(int baseRegister, int input, bool transfer, bool paired)
            : this(baseRegister, false, false, paired, false, transfer)
        {
            TransformOnly = true;
            InputRegister = input;
            ReadableWordOffsets = Array.AsReadOnly(Enumerable.Range(0, 12).Select(w => w * 4).ToArray());
        }
        /// <summary>Original structured vertex SRV t0. This is not a texture or constant-buffer slot.</summary>
        public int ResourceRegister => 0;
        /// <summary>Original structured record stride in bytes.</summary>
        public int ElementStrideBytes => 56;
        /// <summary>Original Float32 3x4 transform occupies bytes0..47; storage and derived inverse arithmetic remain unchanged.</summary>
        public int TransformByteOffset => 0;
        /// <summary>Original packed UInt32 RGBA8 field offset. Preserve integer bits and the original GPU unpacking.</summary>
        public int ColorByteOffset => 48;
        /// <summary>Original Float32 animation frame offset.</summary>
        public int AnimationFrameByteOffset => 52;
        /// <summary>Original Int32 unity_BaseInstanceID constant-buffer slot; only x at byte0 is read.</summary>
        public int BaseBufferRegister { get; }
        /// <summary>Complete original base group size, including unread unity_InstanceCount and padding.</summary>
        public int BaseByteSize => 16;
        /// <summary>Whether the original normal/inverse/light-bias shadow arithmetic is retained.</summary>
        public bool ShadowCaster { get; }
        /// <summary>Whether the original alpha-blended shadow UV animation path is selected.</summary>
        public bool AlphaBlend { get; }
        /// <summary>Whether the original forward/deferred vertex retains one inverse RCP in addition to packed-color UBFE.</summary>
        public bool ReconstructForwardInverse { get; }
        /// <summary>Requires one original scalar UInt32 ordinary instance output and no fragment declaration or read of that carrier.</summary>
        public bool TransfersUnusedInstanceId { get; }
        /// <summary>True adapts paired physical input to its original logical input; false preserves original input values.</summary>
        public bool PairedStereo { get; }
        /// <summary>Exact consumed four-byte word offsets in one original record, not an inferred SRV capacity.</summary>
        public IReadOnlyList<int> ReadableWordOffsets { get; }

        /// <summary>Checks only the relation between supplied actual original and physical shader-entry sequences.</summary>
        /// <remarks>Starts and counts are in instance units. Widened arithmetic rejects an unrepresentable paired sequence.
        /// This does not validate base bits, native draw arguments, source SRV extent/content, ordering, targets or delivery.</remarks>
        public bool ContainsDraw(uint originalFirst, uint originalCount, uint physicalFirst, uint physicalCount)
        {
            var factor = PairedStereo ? 2UL : 1UL;
            if ((ulong)originalFirst * factor != physicalFirst || (ulong)originalCount * factor != physicalCount) return false;
            return originalCount == 0 || ((ulong)originalFirst + originalCount - 1) * factor + factor - 1 <= uint.MaxValue;
        }
    }
}
