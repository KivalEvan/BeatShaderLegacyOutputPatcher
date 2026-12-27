using System;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    internal sealed partial class OwnedShaderSelection
    {
        private readonly RetainedCameraMaterialUse retained;
        private Material originalProbe;
        private bool retainedLease;

        internal static OwnedShaderSelection CreateRetainedCamera(Material copy, RetainedCameraMaterialUse use, Action<Object> destroy)
        {
            if (!copy || copy == use.Source || (copy.hideFlags & HideFlags.HideAndDontSave) != HideFlags.HideAndDontSave)
                throw new ArgumentException("Retained camera needs its owned hidden submission Material copy.");
            use.Validate();
            copy.shader = use.Owner.PrivateShader;
            foreach (var keyword in copy.shader.keywordSpace.keywords)
                SetKeyword(copy, keyword.name, use.Source.IsKeywordEnabled(keyword.name));
            if (use.Owner.Owner.Artifact.Proof.CameraRequirements.Any(requirement => requirement.Kind == "MaterialKeyword"))
                copy.EnableKeyword(SupportContract.Keyword);
            string mode = use.Owner.OriginalShader.FindPassTagValue(0, 0, new UnityEngine.Rendering.ShaderTagId("LightMode")).name;
            copy.SetShaderPassEnabled(mode, use.Source.GetShaderPassEnabled(mode));
            var guard = new OwnedShaderSelection(copy, use.Owner.Owner.Report, destroy, use);
            try
            {
                use.Association?.Retain(); guard.retainedLease = use.Association != null;
                guard.probe = new Material(guard.shader) { hideFlags = HideFlags.HideAndDontSave };
                guard.originalProbe = new Material(use.Owner.OriginalShader) { hideFlags = HideFlags.HideAndDontSave };
                SetKeyword(copy, Sps, false); SetKeyword(copy, Multiview, false);
                guard.SynchronizeProbeKeywords(); guard.ValidateRetainedNativeMetadata();
                return guard;
            }
            catch { guard.Dispose(); throw; }
        }

        private void ValidateRetainedNativeMetadata()
        {
            retained.Validate();
            var owner = retained.Owner; var original = owner.OriginalShader;
            Require(authored != null && ReferenceEquals(authored, owner.Owner.Artifact.Proof.AuthoredSelection)
                && ReferenceEquals(report, owner.Owner.Report), "Retained camera lost its original full-report selection authority.");
            Require(shader && shader == owner.PrivateShader && shader.isSupported && material && material.shader == shader
                && probe && probe.shader == shader && originalProbe && originalProbe.shader == original,
                "Retained camera lost an exact private/source Material or Shader.");
            Require(original.subshaderCount >= authored.AuthoredSubshaderCount && original.GetPassCountInSubshader(0) == 2
                && owner.Source.passCount == 2 && retained.Source.passCount == 2 && originalProbe.passCount == 2
                && Same(original.FindPassTagValue(0, 0, lightModeTag).name, "ForwardBase")
                && Same(original.FindPassTagValue(0, 1, lightModeTag).name, "ShadowCaster"),
                "The original native owner does not retain its exact authored primary camera/caster topology.");
            foreach (var keyword in original.keywordSpace.keywords)
                SetKeyword(originalProbe, keyword.name, retained.Source.IsKeywordEnabled(keyword.name));
            Require(original.FindSubshaderTagValue(0, authoredTag).name == authored.TagValue
                && owner.Source.GetTag(authored.TagName, false, "") == authored.TagValue
                && retained.Source.GetTag(authored.TagName, false, "") == authored.TagValue
                && originalProbe.GetTag(authored.TagName, false, "") == authored.TagValue,
                "The original independent probe/source owner does not select the authenticated primary; fallback execution remains held.");
            for (int subshader = 1; subshader < original.subshaderCount; subshader++)
                Require(string.IsNullOrEmpty(original.FindSubshaderTagValue(subshader, authoredTag).name),
                    "An original native fallback acquired the source primary witness.");
            Require(shader.subshaderCount == 1 && shader.GetPassCountInSubshader(0) == 1 && material.passCount == 1 && probe.passCount == 1
                && Same(shader.FindPassTagValue(0, 0, lightModeTag).name, "ForwardBase")
                && shader.FindSubshaderTagValue(0, authoredTag).name == authored.TagValue
                && material.GetTag(authored.TagName, false, "") == authored.TagValue && probe.GetTag(authored.TagName, false, "") == authored.TagValue,
                "The private native camera projection exposes another role or lost its exact primary witness.");
            Require(nativeRoutes.Length == 1 && nativeRoutes[0].SubShaderIndex == 0 && nativeRoutes[0].PassIndex == 0
                && Same(nativeRoutes[0].BindingName, "ForwardBase"), "Retained camera routing differs from its complete source proof.");
        }
    }
}
