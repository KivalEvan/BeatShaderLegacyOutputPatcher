using System;
using System.Linq;
using AssetsTools.NET;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    /// <summary>Private camera execution object authenticated against the complete static-MONO native-field conversion.</summary>
    public sealed class StaticMonoCameraArtifact : NativeCameraArtifact
    {
        private StaticMonoCameraArtifact(OriginalPrivateShaderProjection projection, StaticMonoCameraRoleProof proof)
            : base(projection, proof.Report, proof.SourceShaderSha256, proof.PrivateShaderSha256,
                NativeCameraSourceLineage.StaticMono, proof.Occurrences.Count, proof.HeldRequirements,
                proof.OmittedLighting == null ? null : Array.AsReadOnly(new[] { proof.OmittedLighting }))
        { Proof = proof; }
        /// <summary>Source and execution program associations for the static MONO camera role.</summary>
        public StaticMonoCameraRoleProof Proof { get; }
        private static readonly string[] ObjectInstancing = { "INSTANCING_ON" };
        internal override bool RetainsSourceInstancingCapability => Proof.RetainsSourceInstancingCapability;
        internal override System.Collections.Generic.IReadOnlyList<string> RetainedObjectSelectors
            => RetainsSourceInstancingCapability ? ObjectInstancing : Array.Empty<string>();
        internal override bool UsesCurrentMonoNativeTime => Proof.UsesCurrentMonoNativeTime;
        internal override AssetTypeValueField CopyPrivateTree() => Proof.CopyPrivateTree();
        internal static StaticMonoCameraArtifact Create(PreparationArchive bytes, ShaderConversionReport report, out PreparationArchive output)
            => CreateCore(bytes, report, false, out output);
        internal static StaticMonoCameraArtifact CreateTwoPass(PreparationArchive bytes, ShaderConversionReport report, out PreparationArchive output)
            => CreateCore(bytes, report, true, out output);
        private static StaticMonoCameraArtifact CreateCore(PreparationArchive bytes, ShaderConversionReport report, bool authoredTwoPassOnly, out PreparationArchive output)
        {
            StaticMonoCameraRoleProof proof = null;
            var projection = OriginalPrivateShaderProjection.Create(bytes, report, (tree, version) =>
            {
                proof = authoredTwoPassOnly ? StaticMonoCameraRoleProof.CreateTwoPass(tree, report, version)
                    : StaticMonoCameraRoleProof.Create(tree, report, version);
                return proof.CopyPrivateTree();
            });
            var artifact = new StaticMonoCameraArtifact(projection, proof);
            output = projection.Archive;
            return artifact;
        }
        internal override void ValidateNativeSelection(LoadedNativeAuthoredCameraMaterial owner, Material source,
            Material copy, Material originalProbe, Material privateProbe)
        {
            var authored = Proof.AuthoredSelection; var original = owner.OriginalShader; var projected = owner.PrivateShader;
            int roleCount = Proof.SourcePassNames.Count;
            if (!original || !original.isSupported
                || (authored == null ? original.subshaderCount != 1 : authored.AuthoredSubshaderCount != 1 || authored.AuthoredPasses.Count != roleCount || original.subshaderCount < 1)
                || original.GetPassCountInSubshader(0) != roleCount
                || source.passCount != roleCount || owner.Source.passCount != roleCount || originalProbe.passCount != roleCount)
                throw new NotSupportedException("Static-MONO camera source lost its complete authenticated source roles.");
            for (int pass = 0; pass < roleCount; pass++)
            {
                // Retain the exact source tag key; uppercase LIGHTMODE is authentic metadata.
                var modeTag = new ShaderTagId(Proof.SourceLightModeTagNames[pass]);
                if (original.FindPassTagValue(0, pass, modeTag).name != Proof.SourceLightModes[pass]
                    || source.GetPassName(pass) != Proof.SourcePassNames[pass]
                    || owner.Source.GetPassName(pass) != Proof.SourcePassNames[pass]
                    || originalProbe.GetPassName(pass) != Proof.SourcePassNames[pass])
                    throw new NotSupportedException("Static-MONO camera native source differs from its exact replayed role metadata.");
            }
            if (authored != null)
            {
                var authoredTag = new ShaderTagId(authored.TagName); string expected = authored.TagValues.Single();
                if (original.FindSubshaderTagValue(0, authoredTag).name != expected
                    || source.GetTag(authored.TagName, false, "") != expected || owner.Source.GetTag(authored.TagName, false, "") != expected
                    || originalProbe.GetTag(authored.TagName, false, "") != expected
                    || copy.GetTag(authored.TagName, false, "") != expected || privateProbe.GetTag(authored.TagName, false, "") != expected)
                    throw new NotSupportedException("Static-MONO camera source/copy/probes do not select the authenticated authored primary.");
                for (int subshader = 1; subshader < original.subshaderCount; subshader++)
                    if (!string.IsNullOrEmpty(original.FindSubshaderTagValue(subshader, authoredTag).name))
                        throw new NotSupportedException("A native fallback acquired the static-MONO authored-primary witness.");
            }
            var primaryTag = new ShaderTagId(Proof.SourceLightModeTagNames[0]);
            if (projected.subshaderCount != 1 || projected.GetPassCountInSubshader(0) != 1
                || copy.passCount != 1 || privateProbe.passCount != 1
                || projected.FindPassTagValue(0, 0, primaryTag).name != Proof.SourceLightModes[0]
                || copy.GetPassName(0) != Proof.SourcePassNames[0] || privateProbe.GetPassName(0) != Proof.SourcePassNames[0])
                throw new NotSupportedException("Static-MONO private camera exposes another role or lost its exact primary witness.");
            if (authored != null && projected.FindSubshaderTagValue(0, new ShaderTagId(authored.TagName)).name != authored.TagValues.Single())
                throw new NotSupportedException("Static-MONO private camera lost its exact authored primary witness.");
            if (!source.GetShaderPassEnabled(Proof.SourceLightModes[0]) || !source.GetShaderPassEnabled(Proof.SourcePassNames[0])
                || !copy.GetShaderPassEnabled(Proof.SourceLightModes[0]) || !copy.GetShaderPassEnabled(Proof.SourcePassNames[0]))
                throw new NotSupportedException("Static-MONO camera cannot reinterpret a disabled authored primary pass.");
        }
    }
}
