using System.Linq;
using System.Security.Cryptography;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Authenticated explicit invocation limit for a paired-static geometry compatibility copy.</summary>
    /// <remarks>The original GS declaration remains unchanged. The Nth emitted vertex is included, then that invocation
    /// ends immediately with original strip completion and incomplete-primitive behavior. Stream zero, all pre-Nth
    /// reads/outputs/routing, original topology and whole native source data remain required. Fresh private UInt32
    /// temporaries count every emitted vertex and return at the unchanged limit. Complete source/body correspondence
    /// is authenticated by deterministic paired-stage replay. This supplies no native input value or draw service.</remarks>
    public sealed class OriginalPairedStaticGeometryDeclaredLimit
    {
        internal OriginalPairedStaticGeometryDeclaredLimit(byte[] original, byte[] generated)
        {
            var source = DxbcOriginalPipelineFormat.Parse(original, 2);
            var target = DxbcOriginalPipelineFormat.Parse(generated, 2);
            var explicitTermination = D3D11OriginalPairedStaticGeometrySource.ValidateExplicitDeclaredLimitTermination(original, generated);
            RequirePreserved(explicitTermination.Success, "Paired geometry explicit invocation limit cannot authenticate: "
                + string.Join("; ", explicitTermination.Diagnostics));
            DeclaredMaxOutputVertices = checked((int)source.Shader.Instructions.Single(i => i.Opcode == 94).Suffix[0]);
            RequirePreserved(DeclaredMaxOutputVertices > 0 && target.Shader.Instructions.Single(i => i.Opcode == 94).Suffix[0] == DeclaredMaxOutputVertices,
                "Paired geometry changed its original invocation output limit");
            SourceDeclaredOutputScalars = source.Outputs.Sum(output => Enumerable.Range(0, 4).Count(lane => (output.Mask & 1 << lane) != 0));
            TargetDeclaredOutputScalars = target.Outputs.Sum(output => Enumerable.Range(0, 4).Count(lane => (output.Mask & 1 << lane) != 0));
            RequirePreserved((long)DeclaredMaxOutputVertices * TargetDeclaredOutputScalars <= 1024,
                "Paired geometry target declared output scalar capacity exceeds D3D11");
            var temps = source.Shader.Instructions.SingleOrDefault(i => i.Opcode == 104);
            GeneratedInvocationCounterRegister = checked((int)(temps == null ? 0 : temps.Suffix[0]) + 2);
            GeneratedLimitConditionRegister = GeneratedInvocationCounterRegister + 1;
            SourceDxbcSha256 = Hash(original); TargetDxbcSha256 = Hash(generated);
        }
        /// <summary>SHA256 of the unchanged original SPI-selector GS DXBC.</summary>
        public string SourceDxbcSha256 { get; }
        /// <summary>SHA256 of the compatibility GS DXBC carrying the authenticated explicit guard.</summary>
        public string TargetDxbcSha256 { get; }
        /// <summary>Exact unchanged source dcl_maxOutputVertexCount, in vertices per invocation.</summary>
        public int DeclaredMaxOutputVertices { get; }
        /// <summary>All source output signature scalars, including declared unused lanes.</summary>
        public int SourceDeclaredOutputScalars { get; }
        /// <summary>All compatibility output signature scalars, including the generated layer and declared unused lanes.</summary>
        public int TargetDeclaredOutputScalars { get; }
        /// <summary>Fresh invocation-wide UInt32 counter register, initialized once to zero before original control flow.</summary>
        public int GeneratedInvocationCounterRegister { get; }
        /// <summary>Fresh condition register for the counter's equality with the unchanged declared limit.</summary>
        public int GeneratedLimitConditionRegister { get; }
        /// <summary>Always true: independently checked increment, equality and conditional return follow every stream-zero EMIT; CUT never resets the counter.</summary>
        public bool TargetHasExplicitInvocationTermination => true;
        /// <summary>Always true: the original D3D11 limit includes the Nth vertex then ends its invocation; target termination is implemented by the authenticated guard.</summary>
        public bool RequiresVerifiedSourceAndTargetD3D11InvocationTermination => true;
        /// <summary>Always true: preserve original stream-zero emission, topology and strip completion/discard behavior.</summary>
        public bool RequiresOriginalStreamZeroAndStripCompletion => true;
        /// <summary>Always false: CUT emits no vertex and never resets the invocation-wide count.</summary>
        public bool CutResetsInvocationCount => false;
        /// <summary>Always false: Vulkan output-capacity declarations alone do not imply D3D11 program-end semantics.</summary>
        public bool VulkanOutputVerticesEstablishesTermination => false;
        /// <summary>Always false: this descriptor supplies no native value, input bound, producer or target-semantics provider.</summary>
        public bool RuntimeAdmissionAllowed => false;
        internal bool Same(OriginalPairedStaticGeometryDeclaredLimit other) => other != null
            && DeclaredMaxOutputVertices == other.DeclaredMaxOutputVertices
            && SourceDeclaredOutputScalars == other.SourceDeclaredOutputScalars && TargetDeclaredOutputScalars == other.TargetDeclaredOutputScalars
            && SourceDxbcSha256 == other.SourceDxbcSha256 && TargetDxbcSha256 == other.TargetDxbcSha256
            && GeneratedInvocationCounterRegister == other.GeneratedInvocationCounterRegister
            && GeneratedLimitConditionRegister == other.GeneratedLimitConditionRegister;

        private static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return string.Concat(sha.ComputeHash(bytes).Select(value => value.ToString("x2")));
        }
    }
}
