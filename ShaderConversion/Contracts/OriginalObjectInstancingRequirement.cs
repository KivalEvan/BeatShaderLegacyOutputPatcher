using ShaderConversion.Core;

namespace ShaderConversion
{
    /// <summary>Unfulfilled original nonprocedural draw and constant-buffer obligations. No native producer or delivery is provided.</summary>
    public sealed class OriginalObjectInstancingRequirement
    {
        internal OriginalObjectInstancingRequirement(OriginalObjectInstancingPlan plan)
        {
            Plan = plan;
            var mode = plan.Mode == OriginalObjectInstanceMode.PairedStereo ? "Spi" : "Mono";
            BaseBindingName = "_ShaderConversion_OriginalObjectInstancing2019_" + mode + "_DrawInfo_16";
            ObjectBindingName = "_ShaderConversion_OriginalObjectInstancing2019_" + mode + "_PerDraw0_256";
        }
        /// <summary>Exact original source author version, not the consuming asset's version.</summary>
        public string SourceVersion => "2019.4.28f1";
        /// <summary>Source descriptor proved against original metadata and bytecode. Its draw preconditions still require native enforcement.</summary>
        public OriginalObjectInstancingPlan Plan { get; }
        /// <summary>Original base-buffer semantic. The base is Int32 at byte zero. Unread bytes remain original, not zero-filled.</summary>
        public string BaseSourceName => "UnityDrawCallInfo";
        /// <summary>Private draw-lifetime base-buffer alias. Host engine globals are not substitutes.</summary>
        public string BaseBindingName { get; }
        /// <summary>Original interleaved constant-buffer semantic, not a StructuredBuffer resource.</summary>
        public string ObjectSourceName => "UnityInstancing_PerDraw0";
        /// <summary>Private draw-lifetime object-buffer alias containing both original interleaved elements, without repacking.</summary>
        public string ObjectBindingName { get; }
        /// <summary>Serialized array semantic.</summary>
        public string ArraySemantic => "unity_Builtins0Array";
        /// <summary>First original Float32 4x4 member, at element byte zero.</summary>
        public string ObjectToWorldSemantic => "unity_ObjectToWorldArray";
        /// <summary>Second original Float32 4x4 member, at element byte 64.</summary>
        public string WorldToObjectSemantic => "unity_WorldToObjectArray";
        /// <summary>These values and their exact original renderer ordering are valid only for the original draw.</summary>
        public RuntimeBufferLifetime Lifetime => RuntimeBufferLifetime.Draw;
        /// <summary>Always true. Preserve every original bit, including unread rows, padding, and base-buffer y/z/w.</summary>
        public bool PreserveAllOriginalBits => true;
        /// <summary>Always false. Type agreement or an arbitrary native-global provider cannot fulfill this requirement.</summary>
        public bool RuntimeVerified => false;
    }
}
