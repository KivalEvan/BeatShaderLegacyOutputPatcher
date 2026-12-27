using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Complete original capture owner. Viewer additions are SPI; shadow additions
    // remain MONO and retain the original light/face/slice projection.
    internal static class MonoProceduralParticleRule
    {
        private const string Spi = "STEREO_INSTANCING_ON", Compatibility = "ASSET_PIPELINE_COMPATIBILITY";
        internal static bool IsCandidate(AssetTypeValueField tree, string version) => MonoProceduralParticleProfile.IsCandidate(tree, version);
        internal static ShaderRewrite Patch(AssetTypeValueField tree, string version, bool addTags)
        {
            var owner = MonoProceduralParticleProfile.RequireOwner(tree, version);
            ShaderDependencyRequirements.RequireStandalone(tree, version);
            return Prepare(tree, version, addTags, owner);
        }
        internal static ShaderRewrite PrepareIntrinsic(AssetTypeValueField tree, string version, bool addTags)
            => Prepare(tree, version, addTags, MonoProceduralParticleProfile.RequireOwner(tree, version));
        internal static ShaderRewrite PatchInUnadmittedGraph(AssetTypeValueField tree, string version, bool addTags,
            Experimental.OriginalDependencies.OriginalRequiredShaderGraphCoordinator.Context context)
        {
            var owner = MonoProceduralParticleProfile.RequireOwner(tree, version);
            context.Validate(tree, version);
            return Prepare(tree, version, addTags, owner);
        }
        private static ShaderRewrite Prepare(AssetTypeValueField tree, string version, bool addTags, MonoProceduralParticleProfile.Owner owner)
        {
            var original = owner.Layout.TargetPrograms; var output = new List<byte[]>(original);
            var conversions = new List<StageConversionReport>(); var runtime = new Dictionary<string, RuntimeBufferPlan>(StringComparer.Ordinal);
            var requirements = Requirements(version, owner).ToList(); var nativeLayouts = new HashSet<string>(StringComparer.Ordinal);
            for (int pi = 1; pi < 3; pi++)
            {
                bool shadow = pi == 1; var pass = owner.Passes[pi]; var names = owner.Names[pi]; var nameArray = Array(Field(pass, "m_NameIndices"));
                string Name(long index) { RequireValid(names.TryGetValue(index, out var value), "Missing MONO particle name index"); return value; }
                long Index(string name)
                {
                    foreach (var pair in names) if (pair.Value == name) return pair.Key;
                    long index = names.Keys.DefaultIfEmpty(-1).Max() + 1; RequireLimit(index <= ushort.MaxValue, "MONO particle name-index overflow");
                    names.Add(index, name); AppendPair(nameArray, name, (int)index); return index;
                }
                long marker = Index(Compatibility), spi = shadow ? -1 : Index(Spi);
                for (int si = 0; si < 2; si++)
                {
                    bool vertex = si == 0; var array = Array(Field(Field(pass, vertex ? "progVertex" : "progFragment"), "m_SubPrograms"));
                    var records = array.Children.ToList();
                    for (int i = 0; i < owner.Records[pi][si].Length; i++)
                    {
                        var source = owner.Records[pi][si][i]; var old = source.Field; var record = old.Clone(); var envelope = source.Envelope.Clone();
                        var fragment = vertex ? MonoProceduralParticleProfile.PairedFragment(source, owner.Records[pi][1]) : null;
                        var converted = vertex ? D3D11MonoToSpiRetargeter.ConvertMonoProceduralParticle(envelope.Dxbc, fragment.Envelope.Dxbc, MonoProceduralParticleProfile.VertexPlan(source, fragment))
                            : D3D11ProgramRetargeter.Convert(envelope.Dxbc, source.Plan);
                        RequireProgram(converted.RejectionKind, "MONO particle DXBC: " + string.Join("; ", converted.Diagnostics));
                        if (!vertex || shadow) RequirePreserved(converted.Program.SequenceEqual(source.Envelope.Dxbc), "Original particle fragment/shadow bytecode changed");
                        var edits = new List<BufferBindingEdit>();
                        foreach (var native in source.NativeGroups)
                        {
                            if (nativeLayouts.Add(pi + ":" + native.LayoutId)) requirements.Add(new ShaderRuntimeRequirement("MonoProceduralParticleNativeGroup", native.SourceBufferName,
                                "UNFULFILLED preserve complete original " + version + " native group, every declared/unread word and padding, source material/renderer/native precedence and draw lifetime. No replacement native buffer or reconstructed values are supplied.", 0, pi, nativeBuffer: native));
                            if (vertex && shadow && native.SourceBufferName != "$Globals")
                            {
                                string alias = ShadowAlias(version, native.SourceBufferName, native.ByteSize);
                                edits.Add(new BufferBindingEdit { SourceName = native.SourceBufferName, TargetName = alias, TargetSize = native.ByteSize });
                                runtime[alias] = new RuntimeBufferPlan(native.SourceBufferName, alias, native.ByteSize, native.Members.Select(m => m.Parameter).ToArray(), RuntimeBufferLifetime.Draw);
                            }
                            else if (vertex && !shadow && native.SourceBufferName == "UnityPerFrame")
                            {
                                var edit = new BufferBindingEdit { SourceName = "UnityPerFrame", TargetName = "UnityStereoViewBuffer", TargetSize = 1056 };
                                foreach (var member in native.Members)
                                {
                                    var field = member.Parameter; string target = field.Semantic == "unity_MatrixV" ? "unity_StereoMatrixV" : "unity_StereoMatrixVP";
                                    edit.ParameterNames[field.Semantic] = target; edit.ParameterOffsets[field.Semantic] = field.Semantic == "unity_MatrixV" ? 256 : 512;
                                    edit.ParameterArraySizes[field.Semantic] = 2;
                                }
                                edits.Add(edit);
                                var targetMembers = native.Members.Select(member => new RuntimeNativeBufferMember(
                                    new RuntimeBufferParameter(edit.ParameterNames[member.Parameter.Semantic], edit.ParameterOffsets[member.Parameter.Semantic].Value,
                                        4, matrixRows: 4, arrayCount: 2), false,
                                    "UNFULFILLED exact original declared source matrix values for the corresponding eye; no inferred matrix or producer.")).ToArray();
                                var targetNative = new RuntimeNativeBufferPlan("UnityStereoViewBuffer", 1056, targetMembers);
                                if (nativeLayouts.Add(pi + ":target:" + targetNative.LayoutId)) requirements.Add(new ShaderRuntimeRequirement(
                                    "MonoProceduralParticleViewerNativeBuffer", targetNative.SourceBufferName,
                                    "UNFULFILLED exact native1056 target and same-eye copies of only the original declared V/VP fields. Preserve original complete source groups separately; no reconstructed fields, zero/default padding, custom buffer producer or runtime admission.",
                                    0, pi, nativeBuffer: targetNative));
                            }
                        }
                        envelope.Bindings = UnityBindings.Rewrite(envelope, old, Name, edits, new HashSet<string>(), source.Plan.ProceduralParticle);
                        foreach (var edit in edits)
                        {
                            var group = Items(record, "m_ConstantBuffers").Single(g => Name(Number(g, "m_NameIndex")) == edit.SourceName);
                            var binding = Items(record, "m_ConstantBufferBindings").Single(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex"));
                            SetNumber(Field(group, "m_NameIndex"), Index(edit.TargetName)); SetNumber(Field(binding, "m_NameIndex"), Index(edit.TargetName));
                            SetNumber(Field(group, "m_Size"), edit.TargetSize);
                            foreach (var field in Items(group, "m_MatrixParams"))
                            {
                                string semantic = Name(Number(field, "m_NameIndex"));
                                if (edit.ParameterNames.TryGetValue(semantic, out var target)) SetNumber(Field(field, "m_NameIndex"), Index(target));
                                if (edit.ParameterOffsets.TryGetValue(semantic, out int? offset)) SetNumber(Field(field, "m_Index"), offset.Value);
                                if (edit.ParameterArraySizes.TryGetValue(semantic, out int count)) SetNumber(Field(field, "m_ArraySize"), count);
                            }
                        }
                        envelope.Dxbc = converted.Program;
                        envelope.Keywords = envelope.Keywords.Concat(shadow ? new[] { Compatibility } : new[] { Spi, Compatibility }).ToArray();
                        AppendKeywords(record, shadow ? new[] { marker } : new[] { spi, marker });
                        SetNumber(Field(record, "m_BlobIndex"), output.Count);
                        if (!shadow) SetNumber(Field(record, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements") | 1L << 11 | (vertex ? 1L << 21 : 0));
                        RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>(), source.Plan.ProceduralParticle)
                            .SequenceEqual(envelope.Bindings), "Added MONO particle envelope/binding disagreement");
                        output.Add(envelope.Encode()); records.Add(record); conversions.Add(converted.Report);
                    }
                    ReplaceArray(array, records);
                }
                ReplaceArray(nameArray, nameArray.Children.OrderBy(n => Text(n, "first"), StringComparer.Ordinal).ToList());
            }
            if (addTags)
            {
                var tags = Array(Field(Field(owner.Subshader, "m_Tags"), "tags"));
                Require(!tags.Children.Any(t => Text(t, "first").Equals("RenderPipeline", StringComparison.OrdinalIgnoreCase)), "Existing RenderPipeline tag is preserved");
                AppendPair(tags, "RenderPipeline", "UniversalPipeline");
            }
            owner.Layout.Write(output);
            return new ShaderRewrite { OriginalPrograms = original, OutputPrograms = output,
                Report = new ShaderConversionReport(Text(owner.Form, "m_Name"), original.Count, output.Count, new List<ConversionReport>().AsReadOnly(),
                    conversions.AsReadOnly(), runtime.Values.OrderBy(p => p.BindingName, StringComparer.Ordinal).ToList().AsReadOnly(), requirements.AsReadOnly(), monoToSpi: null) };
        }
        private static string ShadowAlias(string version, string semantic, int size)
            => "AssetPipelineOriginalMonoParticleShadow_" + version.Replace('.', '_') + "_" + semantic + "_" + size;
        private static void AppendKeywords(AssetTypeValueField record, long[] indices)
        {
            var array = Array(Field(record, "m_GlobalKeywordIndices"));
            Require(array.TemplateField.Children.Count == 2 && array.TemplateField.Children[1].Type == "UInt16" && !array.TemplateField.Children[1].IsArray,
                "Unsupported MONO particle keyword schema"); var values = array.Children.ToList();
            foreach (long index in indices) values.Add(new AssetTypeValueField { TemplateField = array.TemplateField.Children[1], Value = new AssetTypeValue((ushort)index), Children = new List<AssetTypeValueField>() });
            ReplaceArray(array, values);
        }
        private static IEnumerable<ShaderRuntimeRequirement> Requirements(string version, MonoProceduralParticleProfile.Owner owner)
        {
            int originalCount = owner.Programs.Length;
            int shadowCount = owner.Records[1].Sum(stage => stage.Length), viewerCount = owner.Records[2].Sum(stage => stage.Length);
            yield return new ShaderRuntimeRequirement("NamedGrabPass", "_GrabTexture",
                "UNFULFILLED exact original initial named capture side effect, source framebuffer/viewport/order/lifetime/alias precedence and dependency context. Preserve capture pass0 byte-for-byte even though these compiled fragments do not sample it. No host camera-color texture, capture producer, scheduler or runtime admission is supplied.", 0, 0);
            yield return new ShaderRuntimeRequirement("OriginalStereoModeSelection", Compatibility,
                "UNFULFILLED original " + version + " MONO-only particle family. Keep all" + originalCount + " original programs/records and append" + originalCount + ":" + viewerCount + " ForwardBase SPI and" + shadowCount + " compatibility-only MONO ShadowCaster. Preserve all ordered static/procedural, alpha, soft, depth/cube selectors, model/tier/requirements and both true instancing capability flags. Forward adds STEREO_INSTANCING_ON + ASSET_PIPELINE_COMPATIBILITY; shadow adds only ASSET_PIPELINE_COMPATIBILITY and disables viewer stereo modes. No fabricated source SPS modes, selection provider or runtime admission. MonoToSpi is null because not every appended stage is SPI.");
            yield return new ShaderRuntimeRequirement("MonoProceduralParticleViewer", "UnityStereoViewBuffer",
                "UNFULFILLED same-eye original native viewer draw ABI: source UnityPerFrame368 VP Float32x4x4@272 maps to native1056 StereoMatrixVP[2]@512 with64-byte eye stride. Soft VS also retains its compiled V.z columns from MatrixV@144 as StereoMatrixV[2]@256; original UnityPerCamera144 ProjectionParams.x@80 remains unchanged and requires exact source orientation for each actual eye. Preserve complete original native groups/words/padding and unused projected/depth outputs; no depth texture/fading term is invented. Source PS stays byte-exact with unchanged producer/consumer lanes and no new eye input. Require consecutive paired physical shader-entry IDs P=2*V+E, parity/layer agreement, original interpolator delivery and OPTIONS3 layer support. No view-from-VP reconstruction, host matrix/default/native producer or runtime admission.", 0, 2);
            yield return new ShaderRuntimeRequirement("MonoProceduralParticleStructuredDraw", "unity_ParticleInstanceData",
                "UNFULFILLED genuine original procedural SRV t0 stride56, view identity/content/capacity/record origin/read/OOB/draw ordering and entry sequence. Float3x4 transform occupies bytes0..47; packed UInt32 RGBA48 and Float32 animation52 retain original GPU inverse/RCP, UBFE, mesh-color and flipbook arithmetic. Original UInt32 SV_InstanceID v4 plus unchanged Int32 UnityDrawCallInfo BaseInstanceID bits retains modulo-UInt32 IADD; preserve the complete original16-byte group including unread count/padding without base/capacity assumptions. Viewer uses logical P>>1 before the original base addition and E=P&1; prove widened physical mapping representability for each actual draw. Generated x eye, y logical instance and z matrix stride remain distinct. Compatibility MONO shadow uses the original unshifted entry ID and light/face/slice projection. Static variants remain static apart from added viewer parity/layer. No particle/base/resource/draw producer, host reconstruction or runtime admission is supplied.");
            yield return new ShaderRuntimeRequirement("MonoProceduralParticleShadowDraw", "SHADOWCASTER",
                "UNFULFILLED original light/face/slice draw producer, targets/depth convention/viewport/bias/clamp/scheduling/lifetime. Added compatibility MONO shadow preserves original single MatrixVP@272, UnityLighting768 LightPos0@0, UnityShadows416 bias@80, static Draw176 ObjectToWorld/WorldToObject or procedural native SRV/base, all original numeric bits/words/unread fields/padding and private full-size aliases. Preserve native/material precedence and original attachments/pass state. Never use viewer-eye projection or duplicate light projection per eye. No shadow producer or runtime admission.", 0, 1);
            if (owner.Records[1][0].Any(r => r.Procedural && r.Alpha))
            {
                var dither = new RuntimeNativeTexturePlan("_DitherMaskLOD", 3,
                    "UNFULFILLED original procedural alpha ShadowCaster Texture3D t1/s1 identity/view/content/mips/sampler/draw lifetime and source-property precedence. Keep exact original screen-coordinate sample and NZ discard; no generated/native substitute or runtime admission.");
                yield return new ShaderRuntimeRequirement("MonoProceduralParticleDither", dither.BindingName, dither.RequiredValue, 0, 1, nativeTexture: dither);
            }
            yield return new ShaderRuntimeRequirement("MonoProceduralParticlePassRouting", "FORWARDBASE",
                "UNFULFILLED exact original capture→ShadowCaster→ForwardBase order, all original tags/render states, transparent scheduling, target/resource/material overrides, ordered/repeated dependency pointers, externals and fallback resolution. Stock URP routing and native fallback identities are not inferred. All30 property trees/defaults/hidden controls remain preserved; ordinary MainTex stays Texture2D t0/s0 and authored transforms/color remain exact. No pass/native/capture/provider admission.");
        }
    }
}
