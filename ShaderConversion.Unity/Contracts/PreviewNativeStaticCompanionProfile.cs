using System;
using System.IO;
using UnityEngine;

namespace ShaderConversion.Unity
{
    /// <summary>Exact native owning-getter association for an independently proved service-free static companion Shader.</summary>
    /// <remarks>This opt-in preserves the source Material's capability flag only; it supplies no object-instancing program,
    /// native input producer or device capability. Keep the owning content, getter, Shader and Materials alive until every
    /// registration releases them. Existing unverified native-companion APIs keep their strict no-instancing contract.</remarks>
    public sealed class PreviewNativeStaticCompanionProfile
    {
        private readonly Func<string, long, UnityEngine.Object> getShader;
        /// <summary>Immutable complete-source proof and exact conversion report.</summary>
        public ServiceFreeStaticShaderProof Proof { get; }
        /// <summary>Borrowed native Shader resolved from the proof's exact stored member/PathID.</summary>
        public Shader Shader { get; }
        private PreviewNativeStaticCompanionProfile(ServiceFreeStaticShaderProof proof, Shader shader, Func<string, long, UnityEngine.Object> getShader)
        { Proof = proof; Shader = shader; this.getShader = getShader; Validate(); }
        /// <summary>Binds an immutable source proof to its exact loaded native owning getter.</summary>
        /// <param name="proof">Whole-Shader narrow replay and object-instancing absence proof.</param>
        /// <param name="shader">Native Shader from that exact inspected artifact/member.</param>
        /// <param name="getShader">Getter bound to the same loaded artifact's owning member identities; retain its content lease through release.</param>
        /// <returns>A borrowed native profile with no allocated graphics resources.</returns>
        /// <exception cref="ArgumentNullException">An argument is absent.</exception>
        /// <exception cref="InvalidDataException">The report/native owning identity differs.</exception>
        /// <exception cref="NotSupportedException">The native Shader is outside the unchanged service-free companion profile.</exception>
        /// <remarks>Call on Unity's main thread outside rendering. Shader names or matching property values cannot establish this association.</remarks>
        public static PreviewNativeStaticCompanionProfile Bind(ServiceFreeStaticShaderProof proof, Shader shader,
            Func<string, long, UnityEngine.Object> getShader)
        {
            if (proof == null || !shader || getShader == null) throw new ArgumentNullException();
            return new PreviewNativeStaticCompanionProfile(proof, shader, getShader);
        }
        internal void Validate()
        {
            Proof.ValidateReport(Proof.Report);
            if (!Shader || getShader(Proof.SerializedFile, Proof.ShaderPathId) != Shader)
                throw new InvalidDataException("Verified native companion differs from its exact immutable artifact/member owning getter.");
            PreviewMonoShaderRuntime.ValidateServiceFreeNativeShader(Shader, Proof.Report);
        }
        internal PreviewNativeStaticCompanionSelection Select(Material source)
        {
            Validate();
            if (!source || source.shader != Shader) throw new InvalidDataException("Verified native companion Material selects another Shader.");
            return new PreviewNativeStaticCompanionSelection(this, source);
        }
    }

    internal sealed class PreviewNativeStaticCompanionSelection
    {
        private readonly PreviewNativeStaticCompanionProfile profile;
        private readonly Material source;
        private readonly bool instancing;
        internal PreviewNativeStaticCompanionSelection(PreviewNativeStaticCompanionProfile profile, Material source)
        { this.profile = profile; this.source = source; instancing = source.enableInstancing; }
        internal void Validate(Material candidate)
        {
            profile.Validate();
            if (!source || candidate != source || source.shader != profile.Shader || source.enableInstancing != instancing)
                throw new NotSupportedException("Verified static native companion Material/Shader identity or retained instancing capability changed; unregister and re-establish exact source identity.");
        }
    }
}
