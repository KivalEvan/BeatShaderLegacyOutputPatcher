using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Retains a proved original MONO vertex instance entry and routes one complete static native group through same-eye raw banks.</summary>
        /// <param name="program">Original checked vertex DXBC, copied and never modified.</param>
        /// <param name="sourcePlan">Original MONO metadata and optional closed instance-stage index proof.</param>
        /// <param name="bank">One fresh or explicit source-slot target for a complete original group whose original reads are all static.</param>
        /// <returns>SPI bytes preserving every original unbanked array/base address and logical V=P&gt;&gt;1, or a typed rejection.</returns>
        /// <remarks>The caller must qualify the original matrix semantics and every VS/PS link. Supply the exact complete original left group
        /// followed by the exact complete original right group, including every unread word. All unbanked native groups and resources must
        /// be bit-identical between paired source eyes. This supplies no original values, draw producer, viewport or runtime admission.
        /// Existing ConvertOriginalBanks continues to reject any source instance contract.</remarks>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static StageConversionResult ConvertOriginalVertexInstanceBank(byte[] program, ProgramRetargetingPlan sourcePlan, MonoOriginalBufferBank bank)
        {
            if (program == null || sourcePlan == null || bank == null) throw new ArgumentNullException();
            try { return RewriteOriginalBanks((byte[])program.Clone(), sourcePlan, new[] { bank }, true); }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        /// <summary>Routes complete original flat groups through paired source-eye banks while retaining proved native instance arrays and base arithmetic.</summary>
        /// <param name="program">Original SM4/SM5 vertex or fragment DXBC, copied before rewriting.</param>
        /// <param name="sourcePlan">Complete original MONO metadata and optional original instance-stage proof.</param>
        /// <param name="banks">One fresh or explicit source-slot target for each original group other than the proved instance arrays and base group.</param>
        /// <returns>Caller-owned SPI bytes, or a typed rejection without partial output.</returns>
        /// <remarks>Banked reads must be static. Each bank retains every original left/right word and padding byte. Unbanked instance/base
        /// groups and resource views must be identical between paired source draws. Vertex P becomes logical V=P&gt;&gt;1; the original flat
        /// fragment carrier remains logical V. The caller must prove all original/generated stage links and supply exact source viewports,
        /// native values, resources and draw ownership. This grants no producer or runtime admission and leaves older entry points unchanged.</remarks>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public static StageConversionResult ConvertOriginalInstanceBanks(byte[] program, ProgramRetargetingPlan sourcePlan,
            IEnumerable<MonoOriginalBufferBank> banks)
        {
            if (program == null || sourcePlan == null || banks == null) throw new ArgumentNullException();
            try { return RewriteOriginalBanks((byte[])program.Clone(), sourcePlan, banks.ToArray(), instanceBanks: true); }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }
    }
}
