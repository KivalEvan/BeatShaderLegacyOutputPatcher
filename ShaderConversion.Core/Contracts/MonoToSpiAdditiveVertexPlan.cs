using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Immutable original static additive particle bindings, distinct from the existing 96-byte material family.</summary>
    /// <remarks>Original cb0 material size is80 bytes, with MainTex_ST at48. Draw176 retains ObjectToWorld at0;
    /// Frame368 retains VP at272 and soft V at144. Soft Camera144 retains ProjectionParams at80.
    /// The caller proves original metadata/envelope semantics; the converter checks exact static reads.
    /// Native values, source draw lifetime, paired-eye selection and depth delivery are unfulfilled obligations.</remarks>
    public sealed class MonoToSpiAdditiveVertexPlan
    {
        /// <summary>Copies the descriptors. ConvertAdditive validates exact slots, sizes and component masks.</summary>
        /// <param name="buffers">Complete original metadata sizes and readable component masks in sixteen-byte rows.</param>
        /// <param name="softParticles">True only for the original SOFTPARTICLES_ON selector with native camera and V reads.</param>
        /// <exception cref="ArgumentNullException">Buffers is null.</exception>
        public MonoToSpiAdditiveVertexPlan(IEnumerable<ConstantBufferSlot> buffers, bool softParticles)
        {
            Buffers = Array.AsReadOnly((buffers ?? throw new ArgumentNullException(nameof(buffers))).ToArray());
            SoftParticles = softParticles;
        }
        /// <summary>Copied immutable original descriptors, including unread native words and material padding.</summary>
        public IReadOnlyList<ConstantBufferSlot> Buffers { get; }
        /// <summary>Whether the exact original selector reads camera projection x and four view-matrix z components.</summary>
        public bool SoftParticles { get; }
        /// <summary>Original native Draw slot,1 for plain or2 for soft.</summary>
        public int ObjectToWorldBuffer => SoftParticles ? 2 : 1;
        /// <summary>Original Frame slot,2 for plain or3 for soft, repurposed as the native stereo buffer.</summary>
        public int ViewProjectionBuffer => SoftParticles ? 3 : 2;
    }
}
