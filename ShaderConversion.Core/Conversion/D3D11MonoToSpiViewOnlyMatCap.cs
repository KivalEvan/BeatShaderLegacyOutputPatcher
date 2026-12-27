using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Preserves a closed original SM4 view-only MatCap fragment and maps its V.xy reads to the same eye.</summary>
        /// <param name="program">Complete original fragment DXBC, copied immediately.</param>
        /// <param name="pairedVertex">Complete original paired vertex DXBC, copied and checked under unchanged Surface rules.</param>
        /// <param name="plan">Complete original material/view descriptor independently qualified against original metadata/envelopes.</param>
        /// <returns>Caller-owned final bytes and instruction evidence, or a typed rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">Program, pairedVertex or plan is null, checked in that order.</exception>
        /// <remarks>
        /// Only source cb1/368 V rows9..11.xy become cb1/1056 rows16..18+4*eye. Preserve all original material,
        /// texture/sampler, normalization, grayscale/color arithmetic, selectors, native matrix words and pass state.
        /// The caller proves original material/native precedence, complete Draw/Frame production, per-eye V/VP and
        /// OPTIONS3 layer delivery. No native values, derivation, defaults, provider or runtime admission are supplied.
        /// Calls share no mutable state. Do not mutate inputs during their copies; returned arrays belong to the caller.
        /// </remarks>
        public static StageConversionResult ConvertViewOnlyMatCapFragment(byte[] program, byte[] pairedVertex,
            MonoToSpiViewOnlyMatCapFragmentPlan plan)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (pairedVertex == null) throw new ArgumentNullException(nameof(pairedVertex));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try { return RewriteViewOnlyMatCapFragment((byte[])program.Clone(), (byte[])pairedVertex.Clone(), plan); }
            catch (UnsupportedProgramException error)
            { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        private static StageConversionResult RewriteViewOnlyMatCapFragment(byte[] data, byte[] vertex, MonoToSpiViewOnlyMatCapFragmentPlan plan)
        {
            bool brightness = plan.Kind == MonoToSpiViewOnlyMatCapKind.Brightness;
            var masks = new[] { brightness ? new[] { 0, 0, 1, 3, 7, 1 }
                : new[] { 0, 0, plan.Kind == MonoToSpiViewOnlyMatCapKind.EmissionGrayscale ? 15 : 7, 1 },
                Enumerable.Range(0, 23).Select(row => row >= 9 && row <= 11 ? 3 : 0).ToArray() };
            int[] operations = brightness ? new[] { Add, Dp3, Mad, Mul, Rsq, 69 }
                : plan.Kind == MonoToSpiViewOnlyMatCapKind.EmissionGrayscale ? new[] { Dp3, Mad, Mul, 69 }
                : new[] { Mad, Mov, Mul, 69 };
            var converted = ConvertClosedSurfaceFragment(data, vertex, plan.Buffers, masks, new[] { brightness ? 6 : 4, 12 },
                new[] { new TextureSlot(0, 3) }, new[] { 0 }, operations, out var shader);
            if (!converted.Success) return converted;
            RequireClosedSurfaceInputs(data, vertex, true, false, plan.Kind == MonoToSpiViewOnlyMatCapKind.Glow ? 0u : 1u);
            var changed = new HashSet<int>(converted.Report.ChangedOriginalInstructionOffsets);
            foreach (var instruction in shader.Instructions)
                if (instruction.Operands.Any(operand => operand.Kind == Cb && operand.Indices[0].Immediate == 1)) changed.Add(instruction.Offset);
            return FinishClosedSurfaceFragment(RewriteMatrixAddresses(converted, 1, true, shader.Instructions.Length, changed));
        }
    }
}
