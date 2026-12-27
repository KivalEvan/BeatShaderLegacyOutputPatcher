using System;
using System.Linq;
using ShaderConversion.Core;

namespace ShaderConversion
{
    /// <summary>Independently replayed target invocation termination at the unchanged original GS declaration.</summary>
    /// <remarks>The Nth vertex is included before returning. Original native inputs, stream topology, source semantics and delivery remain obligations.</remarks>
    public sealed class OriginalPipelineSourceControlDeclaredLimit
    {
        internal OriginalPipelineSourceControlDeclaredLimit(byte[] source, byte[] target)
        {
            DxbcSourceControlGeometryLimit.Validate(source, target);
            var parsed = DxbcOriginalPipelineFormat.Parse(source, 2);
            DeclaredMaximumOutputVertices = checked((int)parsed.Shader.Instructions.Single(i => i.Opcode == 94).Suffix[0]);
            GeneratedInvocationCounterRegister = checked((int)(parsed.Shader.Instructions.SingleOrDefault(i => i.Opcode == 104)?.Suffix[0] ?? 0));
            GeneratedLimitConditionRegister = GeneratedInvocationCounterRegister + 1;
            SourceDxbcSha256 = OriginalPipelineSourceControlProfile.Hash(source);
            TargetDxbcSha256 = OriginalPipelineSourceControlProfile.Hash(target);
        }
        /// <summary>Unchanged original stream-zero output declaration.</summary>
        public int DeclaredMaximumOutputVertices { get; }
        /// <summary>Exact complete retained source GS identity.</summary>
        public string SourceDxbcSha256 { get; }
        /// <summary>Exact complete generated GS identity.</summary>
        public string TargetDxbcSha256 { get; }
        /// <summary>Fresh scalar temporary initialized once per contributing invocation.</summary>
        public int GeneratedInvocationCounterRegister { get; }
        /// <summary>Fresh scalar temporary used only by the exact limit guard.</summary>
        public int GeneratedLimitConditionRegister { get; }
        /// <summary>True after complete deterministic body replay and independent owned-register validation.</summary>
        public bool TargetHasExplicitInvocationTermination => true;
        internal bool Same(OriginalPipelineSourceControlDeclaredLimit other) => other != null
            && DeclaredMaximumOutputVertices == other.DeclaredMaximumOutputVertices && SourceDxbcSha256 == other.SourceDxbcSha256
            && TargetDxbcSha256 == other.TargetDxbcSha256 && GeneratedInvocationCounterRegister == other.GeneratedInvocationCounterRegister
            && GeneratedLimitConditionRegister == other.GeneratedLimitConditionRegister;
    }
}
