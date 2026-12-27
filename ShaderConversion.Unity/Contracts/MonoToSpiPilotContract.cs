using System;
using System.Globalization;
using System.Linq;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // Pure report predicate: it does not inspect native objects or waive a report requirement.
    internal static class MonoToSpiPilotContract
    {
        internal static bool Validate(BundleConversionResult result, out string reason)
        {
            reason = null;
            if (result == null || !result.HasOutput || result.Shaders.Count != 1)
                return Reject("The experimental MONO-to-SPI profile requires output with exactly one converted report; partial status remains unchanged.", out reason);
            var report = result.Shaders[0]; var descriptor = report.MonoToSpi;
            if (descriptor == null || !descriptor.SourceVersion.StartsWith("2019.3.", StringComparison.Ordinal) || !descriptor.OriginalMonoOnly)
                return Reject("A backend-generated original-MONO 2019.3 descriptor is required; older reports cannot opt in.", out reason);
            var requirements = report.RuntimeRequirements;
            if (report.RuntimeBufferPlans.Count != 0 || requirements.Count != 3
                || requirements.Count(r => r.Kind == "MaterialKeyword" && r.BindingName == SupportContract.Keyword && !r.SubShaderIndex.HasValue && !r.PassIndex.HasValue) != 1
                || requirements.Count(r => r.Kind == "PassRouting" && string.Equals(r.BindingName, "ForwardBase", StringComparison.OrdinalIgnoreCase) && r.SubShaderIndex == 0 && r.PassIndex == 0) != 1
                || requirements.Count(r => r.Kind == "MonoToSpiNativeBinding" && r.BindingName == "UnityStereoViewBuffer" && r.SubShaderIndex == 0 && r.PassIndex == 0) != 1)
                return Reject("The pilot accepts only marker, ForwardBase(0/0), and native MONO-to-SPI binding requirements, with no alias or other services.", out reason);
            var vertices = descriptor.Variants.Where(v => v.Vertex).ToArray(); var fragments = descriptor.Variants.Where(v => !v.Vertex).ToArray();
            if (vertices.Length == 0 || vertices.Length != fragments.Length || descriptor.Variants.Count != report.StageConversions.Count
                || report.VertexConversions.Count != 0 || vertices.Any(v => v.VersionToken != 0x10040 || !v.StaticMatrixPair
                    || v.ObjectToWorldSlot != 0 || v.ObjectBufferBytes != 176 || v.ObjectMatrixOffset != 0 || v.ViewProjectionSlot != 1
                    || v.SourceFrameBytes != 368 || v.SourceViewProjectionOffset != 272 || v.StereoBufferBytes != 1056 || v.StereoViewProjectionOffset != 512 || v.EyeCount != 2)
                || fragments.Any(v => v.VersionToken != 0x40 || !v.MaterialOnlyFragment || !v.FragmentProgramUnchanged || v.UsesFragmentDiscard)
                || !vertices.Select(Selector).OrderBy(s => s, StringComparer.Ordinal).SequenceEqual(fragments.Select(Selector).OrderBy(s => s, StringComparer.Ordinal))
                || vertices.Select(Selector).Distinct(StringComparer.Ordinal).Count() != vertices.Length)
                return Reject("The pilot requires matching SM4 selectors, static cb0/176 + cb1/1056 VS matrix pairs, and unchanged material-only PS without discard.", out reason);
            // Every added VS must have the same qualified input ABI, regardless of live material feature selection.
            foreach (var vertex in vertices)
                if (!ValidateVertexInputs(vertex.VertexInputs, out reason)) return false;
            if (report.StageConversions.Any(s => s == null || s.UsesFragmentDiscard || (s.Stage == "Vertex"
                ? s.VersionToken != 0x10040 || !s.StereoInstancing || !s.RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer
                : s.Stage != "Fragment" || s.VersionToken != 0x40 || s.InsertedInstructionCount != 0 || s.ChangedOriginalInstructionOffsets.Count != 0)))
                return Reject("Stage evidence differs from the descriptor's bounded executable contract.", out reason);
            var pass = descriptor.Pass;
            if (pass == null || pass.SubShaderIndex != 0 || pass.PassIndex != 0 || !string.Equals(pass.LightMode, "ForwardBase", StringComparison.OrdinalIgnoreCase)
                || pass.Lighting || pass.SeparateBlend || pass.FogMode != -1 || pass.Values.Count != 78
                || pass.Values.Select(v => v.Field).Distinct(StringComparer.Ordinal).Count() != pass.Values.Count
                || pass.Values.Any(v => v.Property != "<noninit>" || float.IsNaN(v.Value) || float.IsInfinity(v.Value)))
                return Reject("The pilot requires a fixed, unlit, single ForwardBase opaque raster state without property-controlled state.", out reason);
            bool Is(string field, params float[] allowed) => pass.Values.Any(v => v.Field == field && allowed.Contains(v.Value));
            for (int i = 0; i < 8; i++)
                if (!Is("rtBlend" + i + ".srcBlend", 1) || !Is("rtBlend" + i + ".destBlend", 0)
                    || !Is("rtBlend" + i + ".srcBlendAlpha", 1) || !Is("rtBlend" + i + ".destBlendAlpha", 0)
                    || !Is("rtBlend" + i + ".blendOp", 0) || !Is("rtBlend" + i + ".blendOpAlpha", 0) || !Is("rtBlend" + i + ".colMask", 15))
                    return Reject("The pilot rejects blending or non-opaque color-write state.", out reason);
            foreach (var face in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
                if (!Is(face + ".pass", 0) || !Is(face + ".fail", 0) || !Is(face + ".zFail", 0) || !Is(face + ".comp", 8))
                    return Reject("The pilot rejects stencil tests or writes.", out reason);
            if (!Is("alphaToMask", 0) || !Is("zWrite", 1) || !Is("zClip", 1) || !Is("zTest", 1, 2, 3, 4, 5, 6, 7, 8) || !Is("culling", 0, 1, 2)
                || !Is("stencilReadMask", 255) || !Is("stencilWriteMask", 255) || !Is("stencilRef", 0))
                return Reject("The pilot rejects alpha-to-coverage or unsupported opaque depth/raster state.", out reason);
            return true;
        }

        internal static bool ValidateVertexInputs(MonoToSpiVertexInputs facts, out string reason)
        {
            reason = null;
            // This is the empirically proved original metadata/binding tuple, not a general interpretation of target code 5.
            if (facts == null || facts.SourceMap != 25 || facts.Channels.Count != 2
                || !facts.Channels.Any(c => c != null && c.Source == 0 && c.Target == 0)
                || !facts.Channels.Any(c => c != null && c.Source == 4 && c.Target == 5))
                return Reject("The pilot requires original VS channel facts: source map 25 and exactly (0->0, 4->5), with no missing or conflicting mappings. Older/unknown input metadata cannot opt in.", out reason);
            var inputs = facts.Inputs;
            if (inputs.Count < 2 || inputs.Count > 3 || inputs.Any(i => i == null)
                || inputs.Select(i => i.Register).Distinct().Count() != inputs.Count
                || !inputs.Any(i => i.Semantic.Equals("POSITION", StringComparison.OrdinalIgnoreCase))
                || !inputs.Any(i => i.Semantic.Equals("TEXCOORD", StringComparison.OrdinalIgnoreCase))
                || inputs.Any(i => i.SystemValue != 0 || i.ComponentType != 3 || i.SemanticIndex != 0 || i.SignatureMask != 15
                    || i.UsedMask != i.ConsumedMask
                    || !(i.Semantic.Equals("POSITION", StringComparison.OrdinalIgnoreCase) && i.Register == 0 && i.DeclaredMask == 7 && i.ConsumedMask == 7
                        || i.Semantic.Equals("TEXCOORD", StringComparison.OrdinalIgnoreCase) && i.Register == 2 && i.DeclaredMask == 3 && i.ConsumedMask == 3
                        || i.Semantic.Equals("COLOR", StringComparison.OrdinalIgnoreCase) && i.Register == 1 && i.DeclaredMask == 0 && i.ConsumedMask == 0)))
                return Reject("Every added VS must consume only float POSITION0.xyz at v0 and TEXCOORD0.xy at v2, with matching ISGN UsedMask and validated declaration/read masks. Only an undeclared, unread float COLOR0 at v1 may remain signature-only; consumed COLOR and other input ABIs are unqualified.", out reason);
            return true;
        }

        internal static bool ValidateMeshLayout(VertexAttributeDescriptor[] attributes, int streamCount, int positionOffset, int uvOffset, int stride, out string reason)
        {
            reason = null;
            if (attributes == null || attributes.Length != 2 || streamCount != 1 || positionOffset != 0 || uvOffset != 12 || stride != 16
                || !(Position(attributes[0]) && Uv(attributes[1]) || Position(attributes[1]) && Uv(attributes[0])))
                return Reject("The pilot requires exactly stream-0 Float32 POSITION x3 at byte 0 and Float16 UV0 x2 at byte 12, one vertex stream of stride 16. Missing channels, other formats/components, offsets, strides or extra attributes are unqualified; no mesh data is synthesized.", out reason);
            return true;
        }

        private static bool Position(VertexAttributeDescriptor a)
            => a.attribute == VertexAttribute.Position && a.format == VertexAttributeFormat.Float32 && a.dimension == 3 && a.stream == 0;
        private static bool Uv(VertexAttributeDescriptor a)
            => a.attribute == VertexAttribute.TexCoord0 && a.format == VertexAttributeFormat.Float16 && a.dimension == 2 && a.stream == 0;

        private static string Atom(string text) => text.Length.ToString(CultureInfo.InvariantCulture) + ":" + text;
        private static string Selector(MonoToSpiVariant v) => v.HardwareTier + "/" + string.Concat(v.GlobalKeywords.Select(Atom)) + "/" + string.Concat(v.LocalKeywords.Select(Atom));
        internal static string Key(MonoToSpiDescriptor d)
            => d == null ? "absent" : Atom(d.SourceVersion) + "/" + d.OriginalMonoOnly + "/"
                + string.Join(";", d.Variants.Select(v => v.Vertex + ":" + v.VersionToken + ":" + Selector(v) + ":" + v.StaticMatrixPair
                    + ":" + v.ObjectToWorldSlot + ":" + v.ObjectBufferBytes + ":" + v.ObjectMatrixOffset + ":" + v.ViewProjectionSlot
                    + ":" + v.SourceFrameBytes + ":" + v.SourceViewProjectionOffset + ":" + v.StereoBufferBytes + ":" + v.StereoViewProjectionOffset
                    + ":" + v.EyeCount + ":" + v.MaterialOnlyFragment + ":" + v.FragmentProgramUnchanged + ":" + v.UsesFragmentDiscard + ":" + InputKey(v.VertexInputs)))
                + "/" + Atom(d.Pass.LightMode) + ":" + d.Pass.SubShaderIndex + ":" + d.Pass.PassIndex + ":" + d.Pass.Lighting + ":" + d.Pass.SeparateBlend + ":" + d.Pass.FogMode
                + "/" + string.Join(";", d.Pass.Values.Select(v => Atom(v.Field) + v.Value.ToString("R", CultureInfo.InvariantCulture) + Atom(v.Property)));
        private static string InputKey(MonoToSpiVertexInputs facts)
            => facts == null ? "absent" : facts.SourceMap + "/" + string.Join(";", facts.Channels.Select(c => c.Source + ":" + c.Target))
                + "/" + string.Join(";", facts.Inputs.Select(i => Atom(i.Semantic) + ":" + i.SemanticIndex + ":" + i.SystemValue + ":" + i.ComponentType
                    + ":" + i.Register + ":" + i.SignatureMask + ":" + i.UsedMask + ":" + i.DeclaredMask + ":" + i.ConsumedMask));
        private static bool Reject(string message, out string reason) { reason = message; return false; }
    }
}
