using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    /// <summary>Separate private camera execution object authenticated against a complete intrinsic MONO conversion.</summary>
    public sealed class IntrinsicMonoCameraArtifact : NativeCameraArtifact
    {
        private IntrinsicMonoCameraArtifact(OriginalPrivateShaderProjection projection, IntrinsicMonoCameraRoleProof proof)
            : base(projection, proof.Report, proof.SourceShaderSha256, proof.PrivateShaderSha256,
                NativeCameraSourceLineage.IntrinsicMono, proof.Occurrences.Count, proof.HeldRequirements)
        {
            Proof = proof;
        }
        /// <summary>Source and derived program associations for this intrinsic MONO camera role.</summary>
        public IntrinsicMonoCameraRoleProof Proof { get; }
        internal override AssetTypeValueField CopyPrivateTree() => Proof.CopyPrivateTree();
        internal static IntrinsicMonoCameraArtifact CreateTwoPass(PreparationArchive bytes, ShaderConversionReport report, out PreparationArchive output)
        {
            IntrinsicMonoCameraRoleProof proof = null;
            var projection = OriginalPrivateShaderProjection.Create(bytes, report, (tree, version) =>
            {
                proof = IntrinsicMonoCameraRoleProof.CreateTwoPass(tree, report, version);
                return proof.CopyPrivateTree();
            });
            var artifact = new IntrinsicMonoCameraArtifact(projection, proof);
            output = projection.Archive;
            return artifact;
        }
        internal override void ValidateNativeSelection(LoadedNativeAuthoredCameraMaterial owner, Material source,
            Material copy, Material originalProbe, Material privateProbe)
        {
            var authored = Proof.AuthoredSelection;
            var tag = new ShaderTagId(authored.TagName); var lightMode = new ShaderTagId("LightMode");
            var original = owner.OriginalShader; var projected = owner.PrivateShader;
            if (authored.AuthoredSubshaderCount != 1 || authored.AuthoredPasses.Count != 2
                || original.subshaderCount < 1 || original.GetPassCountInSubshader(0) != 2
                || source.passCount != 2 || owner.Source.passCount != 2 || originalProbe.passCount != 2
                || !Same(original.FindPassTagValue(0, 0, lightMode).name, "ForwardBase")
                || !Same(original.FindPassTagValue(0, 1, lightMode).name, "ShadowCaster")
                || original.FindSubshaderTagValue(0, tag).name != authored.TagValue
                || owner.Source.GetTag(authored.TagName, false, "") != authored.TagValue
                || source.GetTag(authored.TagName, false, "") != authored.TagValue
                || originalProbe.GetTag(authored.TagName, false, "") != authored.TagValue)
                throw new NotSupportedException("Intrinsic camera original owner/probe does not select its authenticated complete primary; fallback execution remains held.");
            for (int sub = 1; sub < original.subshaderCount; sub++)
                if (!string.IsNullOrEmpty(original.FindSubshaderTagValue(sub, tag).name))
                    throw new NotSupportedException("An original fallback acquired the private authored-primary witness.");
            if (projected.subshaderCount != 1 || projected.GetPassCountInSubshader(0) != 1
                || copy.passCount != 1 || privateProbe.passCount != 1
                || !Same(projected.FindPassTagValue(0, 0, lightMode).name, "ForwardBase")
                || projected.FindSubshaderTagValue(0, tag).name != authored.TagValue
                || copy.GetTag(authored.TagName, false, "") != authored.TagValue
                || privateProbe.GetTag(authored.TagName, false, "") != authored.TagValue)
                throw new NotSupportedException("Intrinsic camera private owner/probe exposes another role or lost its exact primary witness.");
            string mode = original.FindPassTagValue(0, 0, lightMode).name;
            if (!source.GetShaderPassEnabled(mode) || !source.GetShaderPassEnabled(source.GetPassName(0))
                || !copy.GetShaderPassEnabled(mode) || !copy.GetShaderPassEnabled(copy.GetPassName(0)))
                throw new NotSupportedException("Intrinsic camera projection cannot reinterpret a disabled authored color pass.");
        }
        private static bool Same(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
    }

}
