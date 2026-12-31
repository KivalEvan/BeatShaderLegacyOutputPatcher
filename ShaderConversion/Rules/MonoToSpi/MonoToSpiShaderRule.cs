using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Separate from SPS: no invented SPS record, compatibility MONO alias, or shader-name routing.
    internal static class MonoToSpiShaderRule
    {
        private const string Spi = "STEREO_INSTANCING_ON", Compatibility = "ASSET_PIPELINE_COMPATIBILITY";
        private const string SourceFrame = "UnityPerFrame", TargetFrame = "UnityStereoViewBuffer";
        private const string SourceMatrix = "unity_MatrixVP", TargetMatrix = "unity_StereoMatrixVP";

        internal static ShaderRewrite Patch(AssetTypeValueField tree, string version, bool addTags)
        {
            if (!addTags && StructuralShaderRule.HasOriginalObjectInstancingLabel(tree))
                return TryCandidates(tree, CandidateMode.NestedStandalone, Standard, () => OriginalMonoInstanceBanksRule.PatchStandaloneTypedNativeCohorts(tree, version, addTags),
                    "MONO profiles/native fields", "standalone typed MONO cohorts");
            return Standard();

            ShaderRewrite Standard() => TryCandidates(tree, CandidateMode.Standalone, () => PatchQualified(tree, version, addTags),
                () => MonoToSpiNativeFieldsRule.Patch(tree, version, addTags));
        }

        internal static ShaderRewrite PrepareIntrinsic(AssetTypeValueField tree, string version, bool addTags)
            => WithNativeFieldFallback(tree, () => PrepareIntrinsicQualified(tree, version, addTags),
                () => MonoToSpiNativeFieldsRule.PrepareIntrinsic(tree, version, addTags));

        // Scene preparation opts into the stock two-view camera and shared viewport.
        // Use the same native material for both selectors so authored writes still reach it.
        internal static bool TryPrepareNativeUnlit(AssetTypeValueField tree, string version, out AssetTypeValueField repaired)
        {
            repaired = null;
            try
            {
                var candidate = tree.Clone();
                var source = ReadSource(candidate, version);
                ShaderDependencyRequirements.RequireStandalone(candidate, version);
                var pass = source.Pass;
                Require(!source.Layout.IsMixed && source.Layout.TargetPrograms.Count == 2 && Number(pass, "m_ProgramMask") == 6
                    && !Field(pass, "m_HasInstancingVariant").AsBool, "Native unlit SPI requires one uninstanced D3D11 source pair");
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    var records = Items(Field(pass, stage), "m_SubPrograms");
                    Require(records.Count == 1, "Native unlit SPI requires exactly one record per stage");
                    var record = records[0];
                    Require(Items(record, "m_GlobalKeywordIndices").Count == 0 && Items(record, "m_LocalKeywordIndices").Count == 0
                        && Items(record, "m_TextureParams").Count == 0 && Number(record, "m_ShaderHardwareTier") == 3,
                        "Native unlit SPI requires plain tier-three stages without textures");
                }
                var subshader = Items(source.Form, "m_SubShaders")[0];
                var pipelines = Items(Field(subshader, "m_Tags"), "tags")
                    .Where(tag => string.Equals(Text(tag, "first"), "RenderPipeline", StringComparison.OrdinalIgnoreCase)).ToArray();
                Require(pipelines.Length == 0 || (pipelines.Length == 1 && Text(pipelines[0], "second") == "UniversalPipeline"),
                    "Native unlit SPI preserves the stock URP pass route");

                var proof = PreparePrograms(candidate, version, false, source, markerless: true).Report;
                Require(proof.RuntimeRequirements.Count == 1 && proof.RuntimeRequirements[0].Kind == "MonoToSpiNativeBinding"
                    && proof.RuntimeBufferPlans.Count == 0, "Native unlit SPI requires only the stock eye bank");
                var vertex = proof.MonoToSpi.Variants[0];
                var fragment = proof.MonoToSpi.Variants[1];
                Require(vertex.Vertex && vertex.VersionToken == 0x10040 && vertex.ObjectToWorldSlot == 0
                    && vertex.ObjectBufferBytes == 176 && vertex.ViewProjectionSlot == 1
                    && !fragment.Vertex && fragment.VersionToken == 0x40 && fragment.MaterialOnlyFragment
                    && fragment.FragmentProgramUnchanged && !fragment.UsesFragmentDiscard,
                    "Native unlit SPI requires stock object/VP matrices and an unchanged material-only fragment");
                var inputs = vertex.VertexInputs;
                Require(inputs != null && inputs.SourceMap == 1 && inputs.Channels.Count == 1
                    && inputs.Channels[0].Source == 0 && inputs.Channels[0].Target == 0 && inputs.Inputs.Count == 1,
                    "Native unlit SPI requires the original position-only vertex binding");
                var position = inputs.Inputs[0];
                Require(string.Equals(position.Semantic, "POSITION", StringComparison.OrdinalIgnoreCase) && position.SemanticIndex == 0
                    && position.SystemValue == 0 && position.ComponentType == 3 && position.Register == 0
                    && position.DeclaredMask == 7 && position.ConsumedMask == 7 && position.UsedMask == 7
                    && proof.StageConversions[1].OriginalInputs.All(input => input.ConsumedMask == 0),
                    "Native unlit SPI requires float POSITION.xyz and a fragment without interpolated reads");
                var state = proof.MonoToSpi.Pass;
                Require((state.LightMode.Length == 0 || string.Equals(state.LightMode, "SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase))
                    && !state.Lighting && state.FogMode == -1 && !state.SeparateBlend
                    && state.Values.All(field => field.Property == "<noninit>" && !float.IsNaN(field.Value) && !float.IsInfinity(field.Value)),
                    "Native unlit SPI requires a fixed unlit pass scheduled by stock URP");
                repaired = candidate;
                return true;
            }
            catch (UnsupportedShaderException) { return false; }
        }

        internal static ShaderRewrite PatchInUnadmittedGraph(AssetTypeValueField tree, string version, bool addTags,
            Experimental.OriginalDependencies.OriginalRequiredShaderGraphCoordinator.Context context)
            => WithNativeFieldFallback(tree, () => WithNativeFieldFallback(tree, () => PatchInUnadmittedGraphQualified(tree, version, addTags, context),
                () => MonoToSpiNativeFieldsRule.PatchInUnadmittedGraph(tree, version, addTags, context)),
                () => MonoToSpiNativeFieldsRule.PatchInUnadmittedOriginalBanksGraph(tree, version, addTags, context),
                "MONO profiles/native fields", "MONO original banks");

        private static ShaderRewrite WithNativeFieldFallback(AssetTypeValueField tree, Func<ShaderRewrite> qualified, Func<ShaderRewrite> fallback,
            string qualifiedName = "MONO profiles", string fallbackName = "MONO native fields")
            => TryCandidates(tree, CandidateMode.DeepCopy, qualified, fallback, qualifiedName, fallbackName);

        private enum CandidateMode { DeepCopy, Standalone, NestedStandalone }

        private static ShaderRewrite TryCandidates(AssetTypeValueField tree, CandidateMode mode,
            Func<ShaderRewrite> qualified, Func<ShaderRewrite> fallback,
            string qualifiedName = "MONO profiles", string fallbackName = "MONO native fields")
        {
            // Attempts own their writable metadata. Standalone rules can share
            // original stage records because they clone each row before editing it.
            var original = PublicationRoot(tree);
            // The nested Standard route already creates its own candidate for each attempt.
            if (mode != CandidateMode.NestedStandalone) BeginAttempt();
            try { return qualified(); }
            catch (UnsupportedShaderException qualifiedRejection)
            {
                Restore();
                BeginAttempt();
                try { return fallback(); }
                catch (UnsupportedShaderException fallbackRejection)
                {
                    Restore();
                    throw ShaderRuleDiagnostics.Rejected(new ShaderRuleAttempt(qualifiedName, qualifiedRejection),
                        new ShaderRuleAttempt(fallbackName, fallbackRejection));
                }
                catch { Restore(); throw; }
            }
            catch { Restore(); throw; }

            void BeginAttempt()
            {
                var candidate = mode == CandidateMode.DeepCopy ? original.Clone() : StructuralShaderRule.CopyCandidate(original, forMono: true);
                tree.Children = candidate.Children; tree.Value = candidate.Value;
            }

            void Restore()
            {
                tree.Children = original.Children; tree.Value = original.Value;
            }
        }

        private sealed class Variant
        {
            internal AssetTypeValueField Record;
            internal long[] Global, Local;
            internal uint Version;
            internal string Selector => (Version & 0xffff) + ":" + Number(Record, "m_ShaderHardwareTier") + ":"
                + string.Join(",", Global.OrderBy(i => i)) + "|" + string.Join(",", Local.OrderBy(i => i));
        }

        private static ShaderRewrite PatchQualified(AssetTypeValueField tree, string version, bool addTags)
        {
            if (MonoProceduralParticleRule.IsCandidate(tree, version)) return MonoProceduralParticleRule.Patch(tree, version, addTags);
            if (MonoToSpiPrivateTrailRule.IsCandidate(tree)) return MonoToSpiPrivateTrailRule.Patch(tree, version, addTags);
            if (MonoToSpiMultipassSurfaceRule.IsCandidate(tree)) return MonoToSpiMultipassSurfaceRule.Patch(tree, version, addTags);
            if (MonoToSpiTwoPassRule.IsCandidate(tree)) return MonoToSpiTwoPassRule.Patch(tree, version, addTags);
            if (MonoToSpiStandardRule.IsCandidate(tree)) return MonoToSpiStandardRule.Patch(tree, version, addTags);
            if (MonoToSpiAdvancedUnlitRule.IsCandidate(tree)) return MonoToSpiAdvancedUnlitRule.Patch(tree, version, addTags);
            if (MonoToSpiScreenSpaceProfile.IsCandidate(tree)) return MonoToSpiScreenSpaceProfile.Patch(tree, version, addTags);
            if (MonoToSpiCapturedReflectionRule.IsCandidate(tree, version)) return MonoToSpiCapturedReflectionRule.Patch(tree, version, addTags);
            if (MonoToSpiScreenSpaceFresnelProfile.IsCandidate(tree)) return MonoToSpiScreenSpaceFresnelProfile.Patch(tree, version, addTags);
            if (MonoToSpiStaticParticleRule.IsCandidate(tree, version)) return MonoToSpiStaticParticleRule.Patch(tree, version, addTags);
            if (MonoToSpiAuthoredTimeRule.IsCandidate(tree, version)) return MonoToSpiAuthoredTimeRule.Patch(tree, version, addTags);
            var source = ReadSource(tree, version);
            ShaderDependencyRequirements.RequireStandalone(tree, version);
            return PreparePrograms(tree, version, addTags, source);
        }

        // Preparation proves and rewrites only the intrinsic programs. It does not
        // accept an owner, resolve dependencies, or publish a bundle result.
        private static ShaderRewrite PrepareIntrinsicQualified(AssetTypeValueField tree, string version, bool addTags)
            => MonoProceduralParticleRule.IsCandidate(tree, version) ? MonoProceduralParticleRule.PrepareIntrinsic(tree, version, addTags)
                : MonoToSpiPrivateTrailRule.IsCandidate(tree) ? MonoToSpiPrivateTrailRule.PrepareIntrinsic(tree, version, addTags)
                : MonoToSpiMultipassSurfaceRule.IsCandidate(tree) ? MonoToSpiMultipassSurfaceRule.PrepareIntrinsic(tree, version, addTags)
                : MonoToSpiTwoPassRule.IsCandidate(tree) ? MonoToSpiTwoPassRule.PrepareIntrinsic(tree, version, addTags)
                : MonoToSpiStandardRule.IsCandidate(tree) ? MonoToSpiStandardRule.PrepareIntrinsic(tree, version, addTags)
                : MonoToSpiAdvancedUnlitRule.IsCandidate(tree) ? MonoToSpiAdvancedUnlitRule.PrepareIntrinsic(tree, version, addTags)
                : MonoToSpiScreenSpaceProfile.IsCandidate(tree) ? MonoToSpiScreenSpaceProfile.PrepareIntrinsic(tree, version, addTags)
                : MonoToSpiCapturedReflectionRule.IsCandidate(tree, version) ? MonoToSpiCapturedReflectionRule.PrepareIntrinsic(tree, version, addTags)
                : MonoToSpiScreenSpaceFresnelProfile.IsCandidate(tree) ? MonoToSpiScreenSpaceFresnelProfile.PrepareIntrinsic(tree, version, addTags)
                : MonoToSpiStaticParticleRule.IsCandidate(tree, version) ? MonoToSpiStaticParticleRule.PrepareIntrinsic(tree, version, addTags)
                : MonoToSpiAuthoredTimeRule.IsCandidate(tree, version) ? MonoToSpiAuthoredTimeRule.PrepareIntrinsic(tree, version, addTags)
                : PreparePrograms(tree, version, addTags, ReadSource(tree, version));

        private static ShaderRewrite PatchInUnadmittedGraphQualified(AssetTypeValueField tree, string version, bool addTags,
            Experimental.OriginalDependencies.OriginalRequiredShaderGraphCoordinator.Context context)
        {
            ShaderRewrite rewrite;
            if (MonoProceduralParticleRule.IsCandidate(tree, version)) rewrite = MonoProceduralParticleRule.PatchInUnadmittedGraph(tree, version, addTags, context);
            else if (MonoToSpiPrivateTrailRule.IsCandidate(tree)) rewrite = MonoToSpiPrivateTrailRule.PatchInUnadmittedGraph(tree, version, addTags, context);
            else if (MonoToSpiMultipassSurfaceRule.IsCandidate(tree)) rewrite = MonoToSpiMultipassSurfaceRule.PatchInUnadmittedGraph(tree, version, addTags, context);
            else if (MonoToSpiTwoPassRule.IsCandidate(tree)) rewrite = MonoToSpiTwoPassRule.PatchInUnadmittedGraph(tree, version, addTags, context);
            else if (MonoToSpiStandardRule.IsCandidate(tree)) rewrite = MonoToSpiStandardRule.PatchInUnadmittedGraph(tree, version, addTags, context);
            else if (MonoToSpiAdvancedUnlitRule.IsCandidate(tree)) rewrite = MonoToSpiAdvancedUnlitRule.PatchInUnadmittedGraph(tree, version, addTags, context);
            else if (MonoToSpiScreenSpaceProfile.IsCandidate(tree)) rewrite = MonoToSpiScreenSpaceProfile.PatchInUnadmittedGraph(tree, version, addTags, context);
            else if (MonoToSpiCapturedReflectionRule.IsCandidate(tree, version)) rewrite = MonoToSpiCapturedReflectionRule.PatchInUnadmittedGraph(tree, version, addTags, context);
            else if (MonoToSpiScreenSpaceFresnelProfile.IsCandidate(tree)) rewrite = MonoToSpiScreenSpaceFresnelProfile.PatchInUnadmittedGraph(tree, version, addTags, context);
            else if (MonoToSpiStaticParticleRule.IsCandidate(tree, version)) rewrite = MonoToSpiStaticParticleRule.PatchInUnadmittedGraph(tree, version, addTags, context);
            else if (MonoToSpiAuthoredTimeRule.IsCandidate(tree, version)) rewrite = MonoToSpiAuthoredTimeRule.PatchInUnadmittedGraph(tree, version, addTags, context);
            else
            {
                var source = ReadSource(tree, version);
                context.Validate(tree, version);
                rewrite = PreparePrograms(tree, version, addTags, source);
            }
            var report = rewrite.Report;
            var requirements = report.RuntimeRequirements.ToList();
            requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalShaderGraph", "OriginalExternalShaderRoots",
                "UNFULFILLED original association, native dependency owners/lifetimes, fallback selection, pass scheduling and execution. "
                + "The graph artifact records only an exact offline subject/descendant join. Preserve all original ordered/repeated/signed PPtrs. "
                + "No Shader.Find, label map, host builtin substitution, native ownership qualification or runtime admission is supplied."));
            rewrite.Report = new ShaderConversionReport(report.ShaderName, report.OriginalProgramCount, report.OutputProgramCount,
                report.VertexConversions, report.StageConversions, report.RuntimeBufferPlans, requirements.AsReadOnly(), report.MonoToSpi, report.StructuralStageOccurrences);
            return rewrite;
        }

        private sealed class Source
        {
            internal AssetTypeValueField Form, Pass, NamesArray;
            internal ShaderProgramLayout Layout;
            internal Dictionary<long, string> Names;
        }

        // Keep source/schema validation before the normal dependency guard. A
        // malformed dependent owner must not become an unsupported partial pass.
        private static Source ReadSource(AssetTypeValueField tree, string version)
        {
            var schema = ShaderSerializationSchema.Read(tree);
            Require(schema.HasLocalKeywordArrays && !schema.IsPlayer,
                "MONO-to-SPI requires the supported local-keyword serialization shape");
            var form = Field(tree, "m_ParsedForm"); var subshaders = Items(form, "m_SubShaders");
            Require(subshaders.Count == 1 && Items(subshaders[0], "m_Passes").Count == 1, "MONO-to-SPI requires one executable pass");
            var pass = Items(subshaders[0], "m_Passes")[0];
            Require(Number(pass, "m_Type") == 0 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && !Field(pass, "m_HasProceduralInstancingVariant").AsBool, "MONO-to-SPI does not support capture, UsePass, or procedural instancing");
            var layout = ShaderProgramLayout.Read(tree, 12, version);
            foreach (var stage in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                Require(!layout.TargetRecords(pass, stage).Any(), "MONO-to-SPI does not support " + stage);
            var namesArray = Array(Field(pass, "m_NameIndices")); var names = new Dictionary<long, string>(); var values = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in namesArray.Children)
            {
                var index = Number(pair, "second"); var name = Text(pair, "first");
                RequireValid(index >= 0 && index < int.MaxValue && !names.ContainsKey(index) && values.Add(name), "Invalid shader name indices");
                names.Add(index, name);
            }
            string Name(long index) { RequireValid(names.TryGetValue(index, out var name), "Missing shader name index " + index); return name; }
            var activeKeywords = layout.IsMixed ? new HashSet<string>(layout.TargetKeywords(pass).Select(Name), StringComparer.Ordinal) : values;
            Require(!activeKeywords.Overlaps(new[] { "UNITY_SINGLE_PASS_STEREO", Spi, Compatibility, "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON", "STEREO_MULTIVIEW_ON" }),
                "MONO-to-SPI requires original MONO-only metadata without instancing keywords");
            Require(namesArray.Children.Select(p => Text(p, "first")).SequenceEqual(values.OrderBy(n => n, StringComparer.Ordinal)),
                "MONO-to-SPI requires canonical source name-map ordering");
            return new Source { Form = form, Pass = pass, NamesArray = namesArray, Layout = layout, Names = names };
        }

        private static ShaderRewrite PreparePrograms(AssetTypeValueField tree, string version, bool addTags, Source sourceContext,
            bool markerless = false)
        {
            var form = sourceContext.Form; var pass = sourceContext.Pass; var namesArray = sourceContext.NamesArray;
            var layout = sourceContext.Layout; var names = sourceContext.Names; var subshaders = Items(form, "m_SubShaders");
            string Name(long index) { RequireValid(names.TryGetValue(index, out var name), "Missing shader name index " + index); return name; }
            long Index(string name)
            {
                var existing = names.Where(p => p.Value == name).ToArray(); if (existing.Length != 0) return existing[0].Key;
                var index = names.Keys.DefaultIfEmpty(-1).Max() + 1; RequireLimit(index <= int.MaxValue, "Shader name index overflow");
                names.Add(index, name); AppendPair(namesArray, name, (int)index); return index;
            }
            ShaderInputValidation.ValidateKnownLayout(tree, version);
            var vertexArray = Array(Field(Field(pass, "progVertex"), "m_SubPrograms"));
            var pixelArray = Array(Field(Field(pass, "progFragment"), "m_SubPrograms"));
            var vertices = ReadVariants(vertexArray, 1, Name, layout); var pixels = ReadVariants(pixelArray, 0, Name, layout);
            bool advancedFresnel = MonoToSpiAdvancedFresnelProfile.IsCandidate(pass, Name);
            bool fresnel = !advancedFresnel && MonoToSpiFresnelProfile.IsCandidate(pass, Name);
            bool textureColor = !advancedFresnel && !fresnel && MonoToSpiTextureColorProfile.IsCandidate(pass, Name);
            bool textureTransform = !textureColor && !advancedFresnel && !fresnel && MonoToSpiTextureTransformProfile.IsCandidate(pass, Name);
            bool rainbowSurface = !advancedFresnel && !textureColor && !textureTransform && !fresnel && MonoToSpiRainbowSurfaceProfile.IsCandidate(pass, Name);
            bool cameraSurface = !advancedFresnel && !rainbowSurface && !textureColor && !textureTransform && !fresnel && MonoToSpiCameraSurfaceProfile.IsCandidate(pass, Name);
            bool viewOnlyMatCap = !advancedFresnel && !cameraSurface && !rainbowSurface && !textureColor && !textureTransform && !fresnel && MonoToSpiViewOnlyMatCapProfile.IsCandidate(pass, Name);
            bool matCap = !advancedFresnel && !viewOnlyMatCap && !cameraSurface && !rainbowSurface && !textureColor && !textureTransform && !fresnel && MonoToSpiMatCapProfile.IsCandidate(pass, Name);
            bool metallic = !advancedFresnel && !viewOnlyMatCap && !cameraSurface && !matCap && !rainbowSurface && !textureColor && !textureTransform && !fresnel && MonoToSpiMetallicProfile.IsCandidate(pass, Name);
            bool litGlowSibling = !advancedFresnel && !viewOnlyMatCap && !cameraSurface && !matCap && !rainbowSurface && !textureColor && !textureTransform && !fresnel && !metallic
                && MonoToSpiLitGlowSiblingProfile.IsCandidate(version, pass, Name);
            bool litGlow = !litGlowSibling && !advancedFresnel && !viewOnlyMatCap && !cameraSurface && !matCap && !rainbowSurface && !textureColor && !textureTransform && !fresnel && !metallic && MonoToSpiLitGlowProfile.IsCandidate(pass, Name);
            bool cameraDirection = litGlowSibling || litGlow || metallic;
            bool surface = !advancedFresnel && !viewOnlyMatCap && !cameraSurface && !matCap && !rainbowSurface && !textureColor && !textureTransform && !fresnel && !cameraDirection && MonoToSpiSurfaceProfile.IsCandidate(pass, Name);
            bool debris = !advancedFresnel && !viewOnlyMatCap && !cameraSurface && !matCap && !rainbowSurface && !textureColor && !textureTransform && !fresnel && !cameraDirection && !surface && MonoToSpiDebrisProfile.IsCandidate(pass, Name);
            bool additive = !advancedFresnel && !viewOnlyMatCap && !cameraSurface && !matCap && !rainbowSurface && !textureColor && !textureTransform && !fresnel && !cameraDirection && !surface && !debris
                && MonoToSpiAdditiveProfile.IsCandidate(pass, Name);
            Require(advancedFresnel || cameraSurface || surface || rainbowSurface || vertices.Select(v => v.Selector).OrderBy(s => s, StringComparer.Ordinal).SequenceEqual(pixels.Select(v => v.Selector).OrderBy(s => s, StringComparer.Ordinal)),
                "MONO-to-SPI vertex/pixel feature, tier, and model selectors must match");
            var all = vertices.Concat(pixels).ToArray();
            RequireLimit(all.Length <= UnityProgramTable.MaximumInputProgramCount, "MONO-to-SPI stage record limit exceeded");
            var original = layout.TargetPrograms; var envelopes = original.Select(UnityProgram.Parse).ToArray();
            RequireLimit(original.Count + all.Length <= UnityProgramTable.MaximumOutputProgramCount, "Added SPI programs exceed the output limit");
            RequireValid(all.Select(v => Number(v.Record, "m_BlobIndex")).Distinct().OrderBy(i => i).SequenceEqual(Enumerable.Range(0, original.Count).Select(i => (long)i)),
                "Unreferenced or invalid original MONO program index");
            foreach (var variant in all)
            {
                var envelope = envelopes[(int)Number(variant.Record, "m_BlobIndex")];
                RequireValid(envelope.Version == 201806140 && envelope.ProgramType == Number(variant.Record, "m_GpuProgramType")
                    && envelope.Keywords.SequenceEqual(variant.Global.Select(Name)) && envelope.LocalKeywords.SequenceEqual(variant.Local.Select(Name)), "MONO metadata/envelope mismatch");
                RequirePreserved(envelope.Encode().SequenceEqual(original[(int)Number(variant.Record, "m_BlobIndex")]), "Original MONO envelope cannot round-trip");
            }
            var propertyRecords = Items(Field(form, "m_PropInfo"), "m_Props");
            var properties = ShaderMaterialProperties.Read(propertyRecords, version);
            MonoToSpiAdvancedFresnelProfile.QualifiedOwner advancedFresnelOwner = null;
            if (advancedFresnel)
            {
                Require(!layout.IsMixed, "Advanced Fresnel requires its complete single-backend source");
                advancedFresnelOwner = MonoToSpiAdvancedFresnelProfile.RequireOwner(tree, version, pass,
                    vertices.Select(v => v.Record).ToArray(), pixels.Select(v => v.Record).ToArray(), Name, properties);
            }
            if (fresnel)
            {
                Require(!layout.IsMixed, "Fresnel requires its complete single-backend source");
                MonoToSpiFresnelProfile.RequireOwner(version, pass, vertices.Select(v => v.Record).ToArray(), pixels.Select(v => v.Record).ToArray(), Name, properties);
            }
            if (textureColor)
            {
                Require(!layout.IsMixed, "Texture/color requires its complete single-backend source");
                MonoToSpiTextureColorProfile.RequireOwner(version, pass, vertices.Select(v => v.Record).ToArray(),
                    pixels.Select(v => v.Record).ToArray(), Name, properties, original);
            }
            if (textureTransform)
            {
                Require(!layout.IsMixed, "Texture-transform requires its complete single-backend source");
                MonoToSpiTextureTransformProfile.RequireOwner(version, pass, vertices.Select(v => v.Record).ToArray(), pixels.Select(v => v.Record).ToArray(), Name, properties);
            }
            if (rainbowSurface)
            {
                Require(!layout.IsMixed, "Rainbow surface requires its complete single-backend source");
                MonoToSpiRainbowSurfaceProfile.RequireOwner(version, pass, vertices.Select(v => v.Record).ToArray(), pixels.Select(v => v.Record).ToArray(), Name, properties);
            }
            if (cameraSurface)
            {
                Require(!layout.IsMixed, "Camera surface requires its complete single-backend source");
                MonoToSpiCameraSurfaceProfile.RequireOwner(version, pass, vertices.Select(v => v.Record).ToArray(), pixels.Select(v => v.Record).ToArray(), Name, properties);
            }
            if (viewOnlyMatCap)
            {
                Require(!layout.IsMixed, "View-only MatCap requires its complete single-backend source");
                MonoToSpiViewOnlyMatCapProfile.RequireOwner(version, pass, vertices.Select(v => v.Record).ToArray(), pixels.Select(v => v.Record).ToArray(), Name, properties);
            }
            if (matCap)
            {
                Require(!layout.IsMixed, "MatCap requires its complete single-backend source");
                MonoToSpiMatCapProfile.RequireOwner(version, pass, vertices.Select(v => v.Record).ToArray(), pixels.Select(v => v.Record).ToArray(), Name, properties);
            }
            if (metallic)
            {
                Require(!layout.IsMixed, "Metallic requires its complete single-backend source");
                MonoToSpiMetallicProfile.RequireOwner(version, pass, vertices.Select(v => v.Record).ToArray(), pixels.Select(v => v.Record).ToArray(), Name, properties);
            }
            if (litGlow)
            {
                Require(!layout.IsMixed, "Lit Glow requires its complete single-backend source");
                MonoToSpiLitGlowProfile.RequireOwner(version, pass, vertices.Select(v => v.Record).ToArray(), pixels.Select(v => v.Record).ToArray(), Name, properties);
            }
            if (litGlowSibling)
            {
                Require(!layout.IsMixed, "Lit Glow sibling requires its complete single-backend source");
                MonoToSpiLitGlowSiblingProfile.RequireOwner(version, pass, vertices.Select(v => v.Record).ToArray(),
                    pixels.Select(v => v.Record).ToArray(), Name, properties, original);
            }
            if (surface)
            {
                Require(!layout.IsMixed, "Surface requires its complete single-backend source");
                MonoToSpiSurfaceProfile.RequireOwner(version, pass, vertices.Select(v => v.Record).ToArray(), pixels.Select(v => v.Record).ToArray(), Name, properties);
            }
            if (debris)
            {
                Require(!layout.IsMixed, "Debris requires its complete single-backend source");
                MonoToSpiDebrisProfile.RequireOwner(version, pass, vertices.Select(v => v.Record).ToArray(), pixels.Select(v => v.Record).ToArray(), Name, properties);
            }
            bool vertexAlphaCoverage = false;
            if (additive)
            {
                Require(!layout.IsMixed, "Additive requires its complete single-backend source");
                vertexAlphaCoverage = MonoToSpiAdditiveProfile.RequireOwner(version, pass, vertices.Select(v => v.Record).ToArray(),
                    pixels.Select(v => v.Record).ToArray(), Name, properties, original);
            }
            bool particle = !additive && !litGlowSibling && !advancedFresnel && !viewOnlyMatCap && !cameraSurface && !matCap && !rainbowSurface && !textureColor && !textureTransform && !fresnel && !debris && vertices.Any(v => Items(v.Record, "m_ConstantBuffers").Any(b => Name(Number(b, "m_NameIndex")) == "$Globals"));
            if (particle) MonoToSpiParticleProfile.RequireOwner(version, pass, vertices.Select(v => v.Record).ToArray(), pixels.Select(v => v.Record).ToArray(), Name, properties);
            bool fragmentNativeTime = !textureColor && !additive && !litGlowSibling && !advancedFresnel && !viewOnlyMatCap && !cameraSurface && !matCap && !rainbowSurface && !fresnel && !surface && !particle && pixels.Any(v => Items(v.Record, "m_ConstantBuffers").Any(b => Name(Number(b, "m_NameIndex")) == "UnityPerCamera"));
            bool nativeTimeTrail = fragmentNativeTime && MonoToSpiNativeTimeTrailProfile.IsCandidate(pass, Name);
            bool trail2 = fragmentNativeTime && !nativeTimeTrail && MonoToSpiTrail2Profile.IsCandidate(pass, Name);
            bool nativeTimeTexture = fragmentNativeTime && !nativeTimeTrail && !trail2 && version == "2019.3.15f1"
                && MonoToSpiNativeTimeTextureProfile.IsCandidate(pass, Name);
            bool regularNativeTime = fragmentNativeTime && !nativeTimeTrail && !trail2 && !nativeTimeTexture && MonoToSpiRegularNativeTimeProfile.IsCandidate(pass, Name);
            bool projectionNativeTime = fragmentNativeTime && !nativeTimeTrail && !trail2 && !nativeTimeTexture && !regularNativeTime
                && MonoToSpiProjectionNativeTimeProfile.IsCandidate(pass, Name);
            MonoToSpiNativeTimeTextureProfile.QualifiedOwner nativeTimeTextureOwner = null;
            MonoToSpiRegularNativeTimeProfile.QualifiedOwner regularTimeOwner = null;
            MonoToSpiProjectionNativeTimeProfile.QualifiedOwner projectionTimeOwner = null;
            if (nativeTimeTrail)
            {
                Require(!layout.IsMixed, "Native-time Trail requires its complete single-backend source");
                MonoToSpiNativeTimeTrailProfile.RequireOwner(version, pass, vertices.Select(v => v.Record).ToArray(), pixels.Select(v => v.Record).ToArray(), Name, properties);
            }
            else if (trail2)
            {
                Require(!layout.IsMixed, "Trail2 requires its complete single-backend source");
                MonoToSpiTrail2Profile.RequireOwner(version, pass, vertices.Select(v => v.Record).ToArray(), pixels.Select(v => v.Record).ToArray(), Name, properties);
            }
            else if (nativeTimeTexture)
            {
                Require(!layout.IsMixed, "Native-time texture requires its complete single-backend source");
                nativeTimeTextureOwner = MonoToSpiNativeTimeTextureProfile.RequireOwner(tree, version, pass,
                    vertices.Select(v => v.Record).ToArray(), pixels.Select(v => v.Record).ToArray(), Name, properties, original);
            }
            else if (regularNativeTime)
            {
                Require(!layout.IsMixed, "Regular native-time requires its complete single-backend source");
                regularTimeOwner = MonoToSpiRegularNativeTimeProfile.RequireOwner(tree, version, pass,
                    vertices.Select(v => v.Record).ToArray(), pixels.Select(v => v.Record).ToArray(), Name, properties);
            }
            else if (projectionNativeTime)
            {
                Require(!layout.IsMixed, "Projection native-time requires its complete single-backend source");
                projectionTimeOwner = MonoToSpiProjectionNativeTimeProfile.RequireOwner(tree, version, pass,
                    vertices.Select(v => v.Record).ToArray(), pixels.Select(v => v.Record).ToArray(), Name, properties);
            }
            else if (fragmentNativeTime) RequireNativeTimeOwner(version, pass, vertices, pixels, Name, properties);
            var addedKeywords = markerless ? new[] { Spi } : new[] { Spi, Compatibility };
            var addedIndices = addedKeywords.Select(Index).ToArray();
            var output = new List<byte[]>(original); var conversions = new List<StageConversionReport>(); var requirements = new List<ShaderRuntimeRequirement>();
            var descriptorVariants = new List<MonoToSpiVariant>();
            var advancedFresnelConversions = advancedFresnel ? new List<StageConversionResult>() : null;
            var particleConversions = particle ? new List<StageConversionResult>() : null;
            var additiveConversions = additive ? new List<StageConversionResult>() : null;
            var surfaceConversions = surface ? new List<StageConversionResult>() : null;
            var trail2Conversions = trail2 ? new List<StageConversionResult>() : null;
            var nativeTimeTextureConversions = nativeTimeTexture ? new List<StageConversionResult>() : null;
            var regularTimeConversions = regularNativeTime ? new List<StageConversionResult>() : null;
            var projectionTimeConversions = projectionNativeTime ? new List<StageConversionResult>() : null;
            foreach (var stage in new[] { Tuple.Create(vertexArray, vertices, true), Tuple.Create(pixelArray, pixels, false) })
            {
                var records = stage.Item1.Children.ToList();
                foreach (var variant in stage.Item2)
                {
                    var source = variant.Record; var record = source.Clone(); var envelope = envelopes[(int)Number(source, "m_BlobIndex")].Clone();
                    var edits = new List<BufferBindingEdit>(); StageConversionResult converted;
                    int objectSlot = -1, objectBytes = 0, frameSlot = -1;
                    bool softParticle = particle && MonoToSpiParticleProfile.Soft(source) || additive && MonoToSpiAdditiveProfile.Soft(source);
                    if (stage.Item3)
                    {
                        var plan = advancedFresnel || viewOnlyMatCap || cameraSurface || projectionNativeTime || nativeTimeTexture || matCap || rainbowSurface || textureColor || textureTransform || fresnel || particle || additive || surface || cameraDirection || debris ? null : VertexPlan(source, Name);
                        var nativeTimeTexturePlan = nativeTimeTexture ? nativeTimeTextureOwner.VertexPlan(source, Name) : null;
                        var advancedFresnelPlan = advancedFresnel ? advancedFresnelOwner.Plan(source, true, Name) : null;
                        var projectionTimePlan = projectionNativeTime ? projectionTimeOwner.VertexPlan(source, Name) : null;
                        var textureColorPlan = textureColor ? MonoToSpiTextureColorProfile.VertexPlan(source, Name) : null;
                        var textureTransformPlan = textureTransform ? MonoToSpiTextureTransformProfile.VertexPlan(source, Name) : null;
                        var fresnelPlan = fresnel ? MonoToSpiFresnelProfile.Plan(source, true, Name) : null;
                        var surfacePlan = surface ? MonoToSpiSurfaceProfile.Plan(source, true, Name) : null;
                        var rainbowPlan = rainbowSurface ? MonoToSpiRainbowSurfaceProfile.VertexPlan(source, Name) : null;
                        var matCapPlan = matCap ? MonoToSpiMatCapProfile.VertexPlan(source, Name) : null;
                        var cameraSurfacePlan = cameraSurface ? MonoToSpiCameraSurfaceProfile.VertexPlan(source, Name) : null;
                        var viewOnlyMatCapPlan = viewOnlyMatCap ? MonoToSpiViewOnlyMatCapProfile.VertexPlan(source, Name) : null;
                        var particlePlan = particle ? MonoToSpiParticleProfile.VertexPlan(source, Name) : null;
                        var additivePlan = additive ? MonoToSpiAdditiveProfile.VertexPlan(source, Name) : null;
                        var cameraPlan = cameraDirection ? MonoToSpiLitGlowProfile.VertexPlan(source, Name) : null;
                        var debrisPlan = debris ? MonoToSpiDebrisProfile.VertexPlan(source, Name) : null;
                        objectSlot = nativeTimeTexture ? nativeTimeTexturePlan.ObjectToWorldBuffer : advancedFresnel || projectionNativeTime || textureColor || textureTransform || fresnel || cameraDirection || debris ? 1 : viewOnlyMatCap || cameraSurface || matCap || surface || rainbowSurface ? 0 : particle ? particlePlan.ObjectToWorldBuffer : additive ? additivePlan.ObjectToWorldBuffer : plan.ObjectToWorldBuffer;
                        frameSlot = nativeTimeTexture ? nativeTimeTexturePlan.ViewProjectionBuffer : advancedFresnel || projectionNativeTime || textureColor || textureTransform || fresnel || cameraDirection || debris ? 2 : viewOnlyMatCap || cameraSurface || matCap || surface || rainbowSurface ? 1 : particle ? particlePlan.ViewProjectionBuffer : additive ? additivePlan.ViewProjectionBuffer : plan.ViewProjectionBuffer;
                        objectBytes = (nativeTimeTexture ? nativeTimeTexturePlan.Buffers : advancedFresnel ? advancedFresnelPlan.Buffers : viewOnlyMatCap ? viewOnlyMatCapPlan.Buffers : cameraSurface ? cameraSurfacePlan.Buffers : projectionNativeTime ? projectionTimePlan.Buffers : matCap ? matCapPlan.Buffers : rainbowSurface ? rainbowPlan.Buffers : textureColor ? textureColorPlan.Buffers : textureTransform ? textureTransformPlan.Buffers : fresnel ? fresnelPlan.Buffers : cameraDirection ? cameraPlan.Buffers : debris ? debrisPlan.Buffers : surface ? surfacePlan.Buffers : particle ? particlePlan.Buffers : additive ? additivePlan.Buffers : plan.Buffers).Single(b => b.Register == objectSlot).Rows * 16;
                        var edit = StereoViewProjectionEdit();
                        if (softParticle || advancedFresnel)
                        { edit.ParameterOffsets.Add("unity_MatrixV", 256); edit.ParameterNames.Add("unity_MatrixV", "unity_StereoMatrixV"); edit.ParameterArraySizes.Add("unity_MatrixV", 2); }
                        edits.Add(edit);
                        // Validate and edit the envelope against the untouched source metadata first.
                        envelope.Bindings = UnityBindings.Rewrite(envelope, source, Name, edits, new HashSet<string>());
                        if (cameraDirection) envelope.Bindings = MonoToSpiLitGlowProfile.AddCameraBinding(envelope.Bindings);
                        converted = advancedFresnel ? D3D11MonoToSpiRetargeter.ConvertAdvancedFresnel(envelope.Dxbc,
                            envelopes[(int)Number(pixels[vertices.IndexOf(variant) & 3].Record, "m_BlobIndex")].Dxbc, advancedFresnelPlan)
                            : nativeTimeTexture ? D3D11MonoToSpiRetargeter.ConvertNativeTimeTexture(envelope.Dxbc,
                            envelopes[(int)Number(pixels[vertices.IndexOf(variant)].Record, "m_BlobIndex")].Dxbc, nativeTimeTexturePlan)
                            : projectionNativeTime ? D3D11MonoToSpiRetargeter.ConvertProjectionNativeTime(envelope.Dxbc,
                            envelopes[(int)Number(pixels[vertices.IndexOf(variant)].Record, "m_BlobIndex")].Dxbc, projectionTimePlan)
                            : textureColor ? D3D11MonoToSpiRetargeter.ConvertTextureColor(envelope.Dxbc,
                            envelopes[(int)Number(pixels[0].Record, "m_BlobIndex")].Dxbc, textureColorPlan)
                            : textureTransform ? D3D11MonoToSpiRetargeter.ConvertTextureTransform(envelope.Dxbc,
                            envelopes[(int)Number(pixels[0].Record, "m_BlobIndex")].Dxbc, textureTransformPlan)
                            : fresnel ? D3D11MonoToSpiRetargeter.ConvertFresnel(envelope.Dxbc,
                            envelopes[(int)Number(pixels[vertices.IndexOf(variant)].Record, "m_BlobIndex")].Dxbc, fresnelPlan)
                            : cameraDirection ? D3D11MonoToSpiRetargeter.ConvertLitGlow(envelope.Dxbc,
                            envelopes[(int)Number(pixels[0].Record, "m_BlobIndex")].Dxbc, cameraPlan)
                            : debris ? D3D11MonoToSpiRetargeter.ConvertDebris(envelope.Dxbc,
                                envelopes[(int)Number(pixels[0].Record, "m_BlobIndex")].Dxbc, debrisPlan)
                            : rainbowSurface ? D3D11MonoToSpiRetargeter.ConvertSurface(envelope.Dxbc, rainbowPlan)
                            : cameraSurface ? D3D11MonoToSpiRetargeter.ConvertSurface(envelope.Dxbc, cameraSurfacePlan)
                            : viewOnlyMatCap ? D3D11MonoToSpiRetargeter.ConvertSurface(envelope.Dxbc, viewOnlyMatCapPlan)
                            : matCap ? D3D11MonoToSpiRetargeter.ConvertSurface(envelope.Dxbc, matCapPlan)
                            : surface ? D3D11MonoToSpiRetargeter.ConvertSurface(envelope.Dxbc, surfacePlan) : particle ? D3D11MonoToSpiRetargeter.ConvertParticle(envelope.Dxbc, particlePlan)
                            : additive ? D3D11MonoToSpiRetargeter.ConvertAdditive(envelope.Dxbc, additivePlan) : D3D11MonoToSpiRetargeter.Convert(envelope.Dxbc, plan);
                        if (advancedFresnel) advancedFresnelOwner.RewriteVertexMetadata(record, Name, Index);
                        else if (textureColor) MonoToSpiTextureColorProfile.RewriteVertexMetadata(record, Name, Index);
                        else if (particle) MonoToSpiParticleProfile.RewriteVertexMetadata(record, Name, Index);
                        else if (additive) MonoToSpiAdditiveProfile.RewriteVertexMetadata(record, Name, Index);
                        else RewriteVertexMetadata(record, Name, Index);
                        if (cameraDirection) MonoToSpiLitGlowProfile.AddCameraMetadata(record, Name, Index);
                        requirements.Add(new ShaderRuntimeRequirement("MonoToSpiNativeBinding", TargetFrame,
                            "Unverified native MONO-to-SPI selection and binding: select only the added "
                            + (markerless ? Spi : Spi + " + " + Compatibility) + " variants, bind the native 1056-byte UnityStereoViewBuffer at vertex cb"
                            + frameSlot + " with unity_StereoMatrixVP[2] at byte 512, retain native UnityPerDraw at cb" + objectSlot
                            + ", and prove instance parity/layer delivery on the pinned target. No compatibility MONO buffer alias is added. Reject runtime registration until these obligations are fulfilled; compiler and serialization checks do not prove them.", 0, 0));
                    }
                    else if (advancedFresnel)
                    {
                        var plan = advancedFresnelOwner.Plan(source, false, Name);
                        envelope.Bindings = UnityBindings.Rewrite(envelope, source, Name, edits, new HashSet<string>());
                        envelope.Bindings = advancedFresnelOwner.AddCameraBinding(envelope.Bindings);
                        advancedFresnelOwner.AddCameraMetadata(record, Name, Index);
                        converted = D3D11MonoToSpiRetargeter.ConvertAdvancedFresnel(envelope.Dxbc,
                            envelopes[(int)Number(vertices[pixels.IndexOf(variant)].Record, "m_BlobIndex")].Dxbc, plan);
                    }
                    else if (viewOnlyMatCap)
                    {
                        var plan = MonoToSpiViewOnlyMatCapProfile.FragmentPlan(source, Name);
                        var edit = new BufferBindingEdit { SourceName = SourceFrame, TargetName = TargetFrame, TargetSize = 1056 };
                        edit.ParameterOffsets.Add("unity_MatrixV", 256); edit.ParameterNames.Add("unity_MatrixV", "unity_StereoMatrixV");
                        edit.ParameterArraySizes.Add("unity_MatrixV", 2); edits.Add(edit);
                        envelope.Bindings = UnityBindings.Rewrite(envelope, source, Name, edits, new HashSet<string>());
                        converted = D3D11MonoToSpiRetargeter.ConvertViewOnlyMatCapFragment(envelope.Dxbc,
                            envelopes[(int)Number(vertices[pixels.IndexOf(variant)].Record, "m_BlobIndex")].Dxbc, plan);
                        MonoToSpiViewOnlyMatCapProfile.RewriteFragmentMetadata(record, Name, Index);
                    }
                    else if (cameraSurface)
                    {
                        var plan = MonoToSpiCameraSurfaceProfile.FragmentPlan(source, Name);
                        envelope.Bindings = UnityBindings.Rewrite(envelope, source, Name, edits, new HashSet<string>());
                        envelope.Bindings = MonoToSpiCameraSurfaceProfile.AddCameraBinding(envelope.Bindings, plan);
                        MonoToSpiCameraSurfaceProfile.AddCameraMetadata(record, Name, Index);
                        converted = D3D11MonoToSpiRetargeter.ConvertCameraSurfaceFragment(envelope.Dxbc,
                            envelopes[(int)Number(vertices[pixels.IndexOf(variant)].Record, "m_BlobIndex")].Dxbc, plan);
                    }
                    else if (matCap)
                    {
                        var plan = MonoToSpiMatCapProfile.FragmentPlan(source, Name);
                        var edit = new BufferBindingEdit { SourceName = SourceFrame, TargetName = TargetFrame, TargetSize = 1056 };
                        edit.ParameterOffsets.Add("unity_MatrixV", 256); edit.ParameterNames.Add("unity_MatrixV", "unity_StereoMatrixV");
                        edit.ParameterArraySizes.Add("unity_MatrixV", 2); edits.Add(edit);
                        envelope.Bindings = UnityBindings.Rewrite(envelope, source, Name, edits, new HashSet<string>());
                        converted = D3D11MonoToSpiRetargeter.ConvertMatCapFragment(envelope.Dxbc,
                            envelopes[(int)Number(vertices[pixels.IndexOf(variant)].Record, "m_BlobIndex")].Dxbc, plan);
                        MonoToSpiMatCapProfile.RewriteFragmentMetadata(record, Name, Index);
                    }
                    else if (rainbowSurface)
                    {
                        var plan = MonoToSpiRainbowSurfaceProfile.FragmentPlan(source, Name);
                        envelope.Bindings = UnityBindings.Rewrite(envelope, source, Name, edits, new HashSet<string>());
                        envelope.Bindings = MonoToSpiFresnelProfile.AddCameraBinding(envelope.Bindings);
                        MonoToSpiFresnelProfile.AddCameraMetadata(record, Name, Index);
                        converted = D3D11MonoToSpiRetargeter.ConvertRainbowSurfaceFragment(envelope.Dxbc,
                            envelopes[(int)Number(vertices[pixels.IndexOf(variant)].Record, "m_BlobIndex")].Dxbc, plan);
                    }
                    else if (fresnel)
                    {
                        var plan = MonoToSpiFresnelProfile.Plan(source, false, Name);
                        envelope.Bindings = UnityBindings.Rewrite(envelope, source, Name, edits, new HashSet<string>());
                        envelope.Bindings = MonoToSpiFresnelProfile.AddCameraBinding(envelope.Bindings);
                        MonoToSpiFresnelProfile.AddCameraMetadata(record, Name, Index);
                        converted = D3D11MonoToSpiRetargeter.ConvertFresnel(envelope.Dxbc,
                            envelopes[(int)Number(vertices[pixels.IndexOf(variant)].Record, "m_BlobIndex")].Dxbc, plan);
                    }
                    else if (surface)
                    {
                        var plan = MonoToSpiSurfaceProfile.Plan(source, false, Name);
                        envelope.Bindings = UnityBindings.Rewrite(envelope, source, Name, edits, new HashSet<string>());
                        envelope.Bindings = MonoToSpiSurfaceProfile.AddCameraBinding(envelope.Bindings);
                        MonoToSpiSurfaceProfile.AddCameraMetadata(record, Name, Index);
                        converted = D3D11MonoToSpiRetargeter.ConvertSurface(envelope.Dxbc, plan);
                    }
                    else
                    {
                        var plan = nativeTimeTexture ? nativeTimeTextureOwner.PixelPlan(source, Name) : textureColor ? MonoToSpiTextureColorProfile.PixelPlan(source, Name) : litGlowSibling ? MonoToSpiLitGlowSiblingProfile.PixelPlan(source, Name) : projectionNativeTime ? projectionTimeOwner.PixelPlan(source, Name) : regularNativeTime ? regularTimeOwner.PixelPlan(source, Name) : debris ? MonoToSpiDebrisProfile.PixelPlan(source, Name) : particle ? MonoToSpiParticleProfile.PixelPlan(source, Name) : additive ? MonoToSpiAdditiveProfile.PixelPlan(source, Name, vertexAlphaCoverage) : PixelPlan(source, Name, properties, fragmentNativeTime);
                        envelope.Bindings = UnityBindings.Rewrite(envelope, source, Name, edits,
                            softParticle ? new HashSet<string> { MonoToSpiParticleProfile.Depth } : new HashSet<string>());
                        converted = D3D11ProgramRetargeter.Convert(envelope.Dxbc, plan);
                        if (converted.Success && !softParticle) RequirePreserved(converted.Program.SequenceEqual(envelope.Dxbc), "Original MONO fragment bytecode changed");
                        if (softParticle) SetNumber(Field(Items(record, "m_TextureParams").Single(t => Name(Number(t, "m_NameIndex")) == MonoToSpiParticleProfile.Depth), "m_Dim"), 5);
                        if (fragmentNativeTime && !regularNativeTime && !projectionNativeTime && !nativeTimeTexture) requirements.Add(new ShaderRuntimeRequirement("MonoToSpiFragmentNativeTime", "UnityPerCamera",
                            "UNFULFILLED original 2019.3.2f1 fragment cb1 UnityPerCamera native group: 144 bytes, one Float32 _Time vec4 at byte0, range [0,16). Preserve all 144 original bytes, including unread words and padding, and the original engine time vector's frame, time-scale, pause and lifetime conventions. Retain the same original-frame value for both eyes after its native producer update and before this pass. _Time is not an authored material property: exclude material/renderer overrides of this native field and preserve authored material values in their separate group. A matching name, size or offset does not establish the target ABI, producer identity or actual GPU delivery. Do not recompute a clock, zero padding, bind an alias/replacement buffer, supply defaults, create a provider or admit runtime registration. Original fragment calculations, sampling and pass state are unchanged.", 0, 0));
                    }
                    RequireProgram(converted.RejectionKind, "MONO-to-SPI DXBC: " + string.Join("; ", converted.Diagnostics));
                    RequireValid(converted.Report.VersionToken == variant.Version, "MONO metadata differs from the preserved shader model");
                    if (advancedFresnel) advancedFresnelOwner.RequireInputs(converted.Report, stage.Item3);
                    if (nativeTimeTrail) MonoToSpiNativeTimeTrailProfile.RequireInputs(converted.Report, stage.Item3);
                    if (debris) MonoToSpiDebrisProfile.RequireInputs(converted.Report, stage.Item3);
                    if (trail2) MonoToSpiTrail2Profile.RequireInputs(converted.Report, stage.Item3, variant.Local.Length != 0);
                    if (rainbowSurface) MonoToSpiRainbowSurfaceProfile.RequireInputs(converted.Report, stage.Item3);
                    if (matCap) MonoToSpiMatCapProfile.RequireInputs(converted.Report, stage.Item3);
                    if (cameraSurface) MonoToSpiCameraSurfaceProfile.RequireInputs(converted.Report, stage.Item3, source, Name);
                    if (viewOnlyMatCap) MonoToSpiViewOnlyMatCapProfile.RequireInputs(converted.Report, stage.Item3, source, Name);
                    if (regularNativeTime) regularTimeOwner.RequireInputs(converted.Report, stage.Item3);
                    if (nativeTimeTexture) nativeTimeTextureOwner.RequireInputs(converted.Report, stage.Item3);
                    if (projectionNativeTime) projectionTimeOwner.RequireInputs(converted.Report, stage.Item3);
                    if (converted.Report.WritesFragmentDepth)
                        requirements.Add(new ShaderRuntimeRequirement("FragmentDepthOutput", "SV_Depth",
                            "Unfulfilled depth-target and scheduling obligation: preserve this original pass's depth convention, depth/stencil attachment (including the correct SPI eye slice), viewport depth range, comparison/write state, draw conditions and timing. The original scalar depth writes, arithmetic and discard/control paths are retained; do not replace them with interpolated position depth or a color-only draw. No native depth-target service or runtime admission is supplied.", 0, 0));
                    descriptorVariants.Add(new MonoToSpiVariant(stage.Item3, variant.Version, (int)Number(source, "m_ShaderHardwareTier"),
                        variant.Global.Select(Name), variant.Local.Select(Name), objectSlot, objectBytes, frameSlot, converted.Report.UsesFragmentDiscard,
                        stage.Item3 ? DescribeVertexInputs(source, converted.Report) : null, materialOnlyFragment: !advancedFresnel && !viewOnlyMatCap && !cameraSurface && !matCap && !rainbowSurface && !fresnel && !surface && !debris && !fragmentNativeTime && !softParticle,
                        fragmentProgramUnchanged: !stage.Item3 && converted.Program.SequenceEqual(envelope.Dxbc)));
                    if (advancedFresnel) advancedFresnelConversions.Add(converted);
                    if (particle) particleConversions.Add(converted);
                    if (additive) additiveConversions.Add(converted);
                    if (surface) surfaceConversions.Add(converted);
                    if (trail2) trail2Conversions.Add(converted);
                    if (regularNativeTime) regularTimeConversions.Add(converted);
                    if (nativeTimeTexture) nativeTimeTextureConversions.Add(converted);
                    if (projectionNativeTime) projectionTimeConversions.Add(converted);
                    converted.Report.AssociatePrograms((int)Number(source, "m_BlobIndex"), envelope.Dxbc, converted.Program);
                    envelope.Dxbc = converted.Program;
                    envelope.Keywords = envelope.Keywords.Concat(addedKeywords).ToArray();
                    AppendKeywords(record, addedIndices);
                    SetNumber(Field(record, "m_BlobIndex"), output.Count);
                    SetNumber(Field(record, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements") | (1L << 11) | (stage.Item3 ? 1L << 21 : 0));
                    RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings),
                        "Added SPI envelope and binding metadata disagree");
                    records.Add(record); output.Add(envelope.Encode()); conversions.Add(converted.Report);
                }
                ReplaceArray(stage.Item1, records);
            }
            if (advancedFresnel)
            {
                for (int i = 0; i < vertices.Count; i++)
                {
                    int pixel = i & 3;
                    advancedFresnelOwner.RequirePair(envelopes[(int)Number(vertices[i].Record, "m_BlobIndex")].Dxbc,
                        envelopes[(int)Number(pixels[pixel].Record, "m_BlobIndex")].Dxbc,
                        advancedFresnelConversions[i], advancedFresnelConversions[vertices.Count + pixel]);
                }
                requirements.AddRange(advancedFresnelOwner.Requirements());
            }
            if (rainbowSurface)
            {
                for (int i = 0; i < vertices.Count; i++)
                {
                    var vertex = vertices[i];
                    var projected = vertex.Global.Where(keyword => Name(keyword) != MonoToSpiRainbowSurfaceProfile.VertexFeature).ToArray();
                    int j = pixels.FindIndex(pixel => pixel.Global.SequenceEqual(projected) && pixel.Local.SequenceEqual(vertex.Local)
                        && Number(pixel.Record, "m_ShaderHardwareTier") == Number(vertex.Record, "m_ShaderHardwareTier")
                        && (pixel.Version & 0xffff) == (vertex.Version & 0xffff));
                    Require(j >= 0, "Rainbow surface selector has no original fragment link");
                    MonoToSpiRainbowSurfaceProfile.RequirePair(envelopes[(int)Number(vertex.Record, "m_BlobIndex")].Dxbc,
                        envelopes[(int)Number(pixels[j].Record, "m_BlobIndex")].Dxbc,
                        MonoToSpiRainbowSurfaceProfile.VertexPlan(vertex.Record, Name), MonoToSpiRainbowSurfaceProfile.FragmentPlan(pixels[j].Record, Name));
                }
                requirements.AddRange(MonoToSpiRainbowSurfaceProfile.Requirements());
            }
            if (cameraSurface)
            {
                foreach (var vertex in vertices)
                {
                    var projected = vertex.Global.Where(keyword => Name(keyword) != MonoToSpiCameraSurfaceProfile.VertexFeature).ToArray();
                    int j = pixels.FindIndex(pixel => pixel.Global.SequenceEqual(projected) && pixel.Local.SequenceEqual(vertex.Local)
                        && Number(pixel.Record, "m_ShaderHardwareTier") == Number(vertex.Record, "m_ShaderHardwareTier")
                        && (pixel.Version & 0xffff) == (vertex.Version & 0xffff));
                    Require(j >= 0, "Camera surface selector has no original fragment link");
                    MonoToSpiCameraSurfaceProfile.RequirePair(envelopes[(int)Number(vertex.Record, "m_BlobIndex")].Dxbc,
                        envelopes[(int)Number(pixels[j].Record, "m_BlobIndex")].Dxbc,
                        MonoToSpiCameraSurfaceProfile.VertexPlan(vertex.Record, Name), MonoToSpiCameraSurfaceProfile.FragmentPlan(pixels[j].Record, Name));
                }
                requirements.AddRange(MonoToSpiCameraSurfaceProfile.Requirements());
            }
            if (viewOnlyMatCap)
            {
                for (int i = 0; i < vertices.Count; i++) MonoToSpiViewOnlyMatCapProfile.RequirePair(
                    envelopes[(int)Number(vertices[i].Record, "m_BlobIndex")].Dxbc,
                    envelopes[(int)Number(pixels[i].Record, "m_BlobIndex")].Dxbc,
                    MonoToSpiViewOnlyMatCapProfile.VertexPlan(vertices[i].Record, Name), MonoToSpiViewOnlyMatCapProfile.FragmentPlan(pixels[i].Record, Name));
                requirements.AddRange(MonoToSpiViewOnlyMatCapProfile.Requirements());
            }
            if (surface)
            {
                for (int i = 0; i < vertices.Count; i++)
                {
                    var vertex = vertices[i];
                    var projected = vertex.Global.Where(k => Name(k) != MonoToSpiSurfaceProfile.VertexFeature).ToArray();
                    int j = pixels.FindIndex(p => p.Global.SequenceEqual(projected) && p.Local.SequenceEqual(vertex.Local)
                        && Number(p.Record, "m_ShaderHardwareTier") == Number(vertex.Record, "m_ShaderHardwareTier") && (p.Version & 0xffff) == (vertex.Version & 0xffff));
                    Require(j >= 0, "Surface selector has no proved fragment link");
                    MonoParticleProgramProof.ValidateSurfacePair(envelopes[(int)Number(vertex.Record, "m_BlobIndex")].Dxbc,
                        envelopes[(int)Number(pixels[j].Record, "m_BlobIndex")].Dxbc, surfaceConversions[i], surfaceConversions[vertices.Count + j]);
                }
                requirements.AddRange(MonoToSpiSurfaceProfile.Requirements());
            }
            if (particle)
            {
                for (int i = 0; i < 2; i++) MonoParticleProgramProof.ValidatePair(
                    envelopes[(int)Number(vertices[i].Record, "m_BlobIndex")].Dxbc, envelopes[(int)Number(pixels[i].Record, "m_BlobIndex")].Dxbc,
                    particleConversions[i], particleConversions[i + 2], i == 1);
                requirements.AddRange(MonoToSpiParticleProfile.Requirements());
            }
            if (litGlow) requirements.Add(MonoToSpiLitGlowProfile.Requirement());
            if (additive)
            {
                for (int i = 0; i < 2; i++) MonoAdditiveProgramProof.ValidatePair(
                    envelopes[(int)Number(vertices[i].Record, "m_BlobIndex")].Dxbc, envelopes[(int)Number(pixels[i].Record, "m_BlobIndex")].Dxbc,
                    additiveConversions[i], additiveConversions[i + 2], i == 1, vertexAlphaCoverage);
                requirements.AddRange(MonoToSpiAdditiveProfile.Requirements(version, vertexAlphaCoverage));
            }
            if (litGlowSibling) requirements.Add(MonoToSpiLitGlowSiblingProfile.Requirement(version, pixels[0].Record, Name));
            if (fresnel) requirements.AddRange(MonoToSpiFresnelProfile.Requirements(version, vertices.Count));
            if (textureColor) requirements.Add(MonoToSpiTextureColorProfile.Requirement(version));
            if (textureTransform) requirements.Add(new ShaderRuntimeRequirement("OriginalTextureTransformDraw", "Original2019_3TextureTransform",
                "UNFULFILLED original texture-transform draw and native binding. Preserve the authored Texture2D, sampler, complete material group and generated texture transform, object matrix, mesh position/UV/color streams, transparent pass state, renderer overrides and draw lifetime. Populate only the reported per-eye VP words from source-equivalent native values. Conversion supplies no default transform, material, texture, native draw producer or runtime admission.", 0, 0));
            if (metallic) requirements.Add(MonoToSpiMetallicProfile.Requirement(version));
            if (matCap) requirements.AddRange(MonoToSpiMatCapProfile.Requirements());
            if (debris) requirements.AddRange(MonoToSpiDebrisProfile.Requirements());
            if (nativeTimeTrail)
            {
                requirements.Add(MonoToSpiNativeTimeTrailProfile.Requirement());
                requirements.Add(MonoToSpiNativeTimeTrailProfile.InstancingRequirement());
            }
            if (trail2)
            {
                for (int i = 0; i < vertices.Count; i++) MonoToSpiTrail2Profile.RequirePair(
                    envelopes[(int)Number(vertices[i].Record, "m_BlobIndex")].Dxbc, trail2Conversions[i], trail2Conversions[vertices.Count + i]);
                requirements.Add(MonoToSpiTrail2Profile.Requirement());
                requirements.Add(MonoToSpiTrail2Profile.InstancingRequirement());
            }
            if (nativeTimeTexture)
            {
                for (int i = 0; i < vertices.Count; i++) nativeTimeTextureOwner.RequirePair(
                    envelopes[(int)Number(vertices[i].Record, "m_BlobIndex")].Dxbc,
                    envelopes[(int)Number(pixels[i].Record, "m_BlobIndex")].Dxbc,
                    nativeTimeTextureConversions[i], nativeTimeTextureConversions[vertices.Count + i]);
                requirements.AddRange(nativeTimeTextureOwner.Requirements());
            }
            if (regularNativeTime)
            {
                for (int i = 0; i < vertices.Count; i++) regularTimeOwner.RequirePair(
                    envelopes[(int)Number(vertices[i].Record, "m_BlobIndex")].Dxbc,
                    envelopes[(int)Number(pixels[i].Record, "m_BlobIndex")].Dxbc,
                    regularTimeConversions[i], regularTimeConversions[vertices.Count + i]);
                requirements.AddRange(regularTimeOwner.Requirements());
            }
            if (projectionNativeTime)
            {
                for (int i = 0; i < vertices.Count; i++) projectionTimeOwner.RequirePair(
                    envelopes[(int)Number(vertices[i].Record, "m_BlobIndex")].Dxbc,
                    envelopes[(int)Number(pixels[i].Record, "m_BlobIndex")].Dxbc,
                    projectionTimeConversions[i], projectionTimeConversions[vertices.Count + i]);
                requirements.AddRange(projectionTimeOwner.Requirements());
            }
            ReplaceArray(namesArray, namesArray.Children.OrderBy(p => Text(p, "first"), StringComparer.Ordinal).ToList());
            var tags = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags");
            var lightModes = tags.Where(p => Text(p, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(p => Text(p, "second")).ToArray();
            RequireValid(lightModes.Length <= 1, "Duplicate pass LightMode tags");
            var mode = lightModes.SingleOrDefault() ?? "";
            Require(new[] { "", "FORWARDBASE", "SRPDEFAULTUNLIT", "UNIVERSALFORWARD", "UNIVERSALFORWARDONLY" }.Contains(mode.ToUpperInvariant()),
                "MONO-to-SPI does not support authored lighting or shadow pass routing");
            if (mode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)) requirements.Add(new ShaderRuntimeRequirement("PassRouting", mode,
                "Schedule the preserved original ForwardBase pass explicitly; stock URP does not route this legacy LightMode.", 0, 0));
            if (!markerless)
                requirements.Add(new ShaderRuntimeRequirement("MaterialKeyword", Compatibility,
                    "Enable only on consumer-owned material copies after the MonoToSpiNativeBinding requirement is fulfilled. The added variants are SPI-only; original MONO variants remain unmarked and no compatibility MONO alias is supplied."));
            var passState = DescribeState(Field(pass, "m_State"), mode);
            bool nativeTextureSprite = !layout.IsMixed && vertices.Count == 1 && pixels.Count == 1
                && vertices[0].Global.Length == 0 && vertices[0].Local.Length == 0
                && pixels[0].Global.Length == 0 && pixels[0].Local.Length == 0
                && requirements.All(value => value.Kind == "MonoToSpiNativeBinding" || value.Kind == "MaterialKeyword")
                && MonoToSpiNativeTextureSpriteProfile.Matches(form, subshaders[0], pass, passState, properties,
                    vertices[0].Record, pixels[0].Record, Name,
                    envelopes[(int)Number(vertices[0].Record, "m_BlobIndex")].Dxbc,
                    envelopes[(int)Number(pixels[0].Record, "m_BlobIndex")].Dxbc);
            var descriptor = new MonoToSpiDescriptor(version, descriptorVariants, passState, nativeTextureSprite);
            if (addTags)
            {
                AddTag(Field(subshaders[0], "m_Tags"), "RenderPipeline", "UniversalPipeline");
                AddTag(Field(Field(pass, "m_State"), "m_Tags"), "LIGHTMODE", "SRPDEFAULTUNLIT");
            }
            layout.Write(output);
            return new ShaderRewrite { OriginalPrograms = original, OutputPrograms = output,
                Report = new ShaderConversionReport(Text(form, "m_Name"), original.Count, output.Count, new List<ConversionReport>().AsReadOnly(), conversions.AsReadOnly(),
                    runtimeRequirements: requirements.GroupBy(r => r.Kind + "\0" + r.Detail, StringComparer.Ordinal).Select(g => g.First()).ToList().AsReadOnly(), monoToSpi: descriptor) };
        }

        private static MonoToSpiVertexInputs DescribeVertexInputs(AssetTypeValueField record, StageConversionReport report)
        {
            // Optional evidence only: unknown input metadata must not narrow backend conversion eligibility.
            var metadata = record["m_Channels"];
            if (metadata.IsDummy || report.OriginalInputs == null) return null;
            var map = metadata["m_SourceMap"]; var channels = metadata["m_Channels"];
            if (map.IsDummy || map.Value?.ValueType != AssetValueType.Int32 || channels.IsDummy) return null;
            var array = channels.TemplateField.IsArray ? channels : channels["Array"];
            if (array.IsDummy || !array.TemplateField.IsArray || array.Value?.ValueType != AssetValueType.Array) return null;
            var facts = new List<MonoToSpiChannel>();
            foreach (var channel in array.Children)
            {
                var source = channel["source"]; var target = channel["target"];
                if (source.IsDummy || target.IsDummy || source.Value?.ValueType != AssetValueType.Int8 || target.Value?.ValueType != AssetValueType.Int8) return null;
                facts.Add(new MonoToSpiChannel(source.AsSByte, target.AsSByte));
            }
            return new MonoToSpiVertexInputs(report.OriginalInputs, map.AsInt, facts);
        }

        private static MonoToSpiPassState DescribeState(AssetTypeValueField state, string mode)
        {
            var values = new List<MonoToSpiStateValue>();
            void Add(string path, AssetTypeValueField field) => values.Add(new MonoToSpiStateValue(path, Field(field, "val").AsFloat, Text(field, "name")));
            for (int i = 0; i < 8; i++)
                foreach (var key in new[] { "srcBlend", "destBlend", "srcBlendAlpha", "destBlendAlpha", "blendOp", "blendOpAlpha", "colMask" })
                    Add("rtBlend" + i + "." + key, Field(Field(state, "rtBlend" + i), key));
            foreach (var key in new[] { "zClip", "zTest", "zWrite", "culling", "offsetFactor", "offsetUnits", "alphaToMask", "stencilReadMask", "stencilWriteMask", "stencilRef" })
                Add(key, Field(state, key));
            foreach (var face in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
                foreach (var key in new[] { "pass", "fail", "zFail", "comp" }) Add(face + "." + key, Field(Field(state, face), key));
            return new MonoToSpiPassState(mode, Field(state, "lighting").AsBool, Field(state, "rtSeparateBlend").AsBool, (int)Number(state, "fogMode"), values);
        }

        private static List<Variant> ReadVariants(AssetTypeValueField array, int stage, Func<long, string> name, ShaderProgramLayout layout)
        {
            Require(array.Children.Any(layout.IsTarget), "Missing MONO vertex or pixel stage");
            RequireLimit(array.Children.Count <= UnityProgramTable.MaximumInputProgramCount, "MONO stage variant limit exceeded");
            var variants = new List<Variant>(); var selectors = new HashSet<string>(StringComparer.Ordinal);
            foreach (var record in array.Children.Where(layout.IsTarget))
            {
                var global = Items(record, "m_GlobalKeywordIndices").Select(Number).ToArray(); var local = Items(record, "m_LocalKeywordIndices").Select(Number).ToArray();
                RequireLimit(global.Length + local.Length <= 254, "Two added SPI keywords exceed the variant keyword limit");
                var keywords = global.Concat(local).Select(name).ToArray();
                RequireValid(keywords.All(k => k.Length > 0) && keywords.Distinct(StringComparer.Ordinal).Count() == keywords.Length, "Duplicate or empty MONO variant keyword");
                var type = Number(record, "m_GpuProgramType"); var sm4 = type == (stage == 1 ? 15 : 17); var sm5 = type == (stage == 1 ? 16 : 18);
                Require(sm4 || sm5, "MONO-to-SPI only supports metadata-proved SM4.0/SM5.0 vertex/pixel programs");
                Require(Number(record, "m_ShaderHardwareTier") >= 0 && Number(record, "m_ShaderHardwareTier") <= 3, "Unsupported MONO hardware tier");
                var variant = new Variant { Record = record, Global = global, Local = local, Version = (uint)stage << 16 | (sm5 ? 0x50u : 0x40u) };
                Require(selectors.Add(variant.Selector), "Ambiguous duplicate MONO feature/model/tier selector"); variants.Add(variant);
            }
            return variants;
        }

        private static void NoLooseBindings(AssetTypeValueField record)
        {
            foreach (var key in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, key).Count == 0, "Unsupported MONO-to-SPI binding: " + key);
            var buffers = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            RequireValid(buffers.Count == bindings.Count && buffers.Select(b => Number(b, "m_NameIndex")).Distinct().Count() == buffers.Count
                && bindings.Select(b => Number(b, "m_NameIndex")).Distinct().Count() == bindings.Count
                && bindings.Select(b => Number(b, "m_Index")).Distinct().Count() == bindings.Count, "Duplicate or missing MONO constant-buffer binding");
        }

        private static int Slot(AssetTypeValueField record, AssetTypeValueField buffer)
        {
            var binding = Items(record, "m_ConstantBufferBindings").SingleOrDefault(b => Number(b, "m_NameIndex") == Number(buffer, "m_NameIndex"));
            RequireValid(binding != null && Number(binding, "m_Index") >= 0 && Number(binding, "m_Index") < 15, "Invalid MONO buffer slot");
            return (int)Number(binding, "m_Index");
        }

        private static MonoToSpiVertexPlan VertexPlan(AssetTypeValueField record, Func<long, string> name)
        {
            NoLooseBindings(record); Require(Items(record, "m_TextureParams").Count == 0, "MONO vertex resources are unsupported");
            var buffers = Items(record, "m_ConstantBuffers"); Require(buffers.Count == 2, "MONO vertex requires two matrix buffers");
            var slots = new List<ConstantBufferSlot>(); int objectSlot = -1, frameSlot = -1;
            foreach (var buffer in buffers)
            {
                var perDraw = name(Number(buffer, "m_NameIndex")) == "UnityPerDraw";
                Require(perDraw || name(Number(buffer, "m_NameIndex")) == SourceFrame, "Unsupported MONO vertex engine buffer");
                var matrices = Items(buffer, "m_MatrixParams"); var size = Number(buffer, "m_Size");
                Require(matrices.Count == 1 && Items(buffer, "m_VectorParams").Count == 0 && Items(buffer, "m_StructParams").Count == 0
                    && (perDraw ? size == 160 || size == 176 : size == 368), "Unsupported MONO matrix buffer layout");
                var matrix = matrices[0]; var row = perDraw ? 0 : 17;
                Require(name(Number(matrix, "m_NameIndex")) == (perDraw ? "unity_ObjectToWorld" : SourceMatrix) && Number(matrix, "m_Index") == row * 16
                    && Number(matrix, "m_ArraySize") == 0 && Number(matrix, "m_Type") == 0 && Number(matrix, "m_RowCount") == 4, "Unsupported MONO matrix semantic/layout");
                var slot = Slot(record, buffer); if (perDraw) objectSlot = slot; else frameSlot = slot;
                slots.Add(new ConstantBufferSlot(slot, (int)size / 16, Enumerable.Range(0, (int)size / 16).Select(r => r >= row && r < row + 4 ? 15 : 0)));
            }
            RequireValid(objectSlot >= 0 && frameSlot >= 0, "Missing MONO matrix semantic buffer");
            return new MonoToSpiVertexPlan(slots, objectSlot, frameSlot);
        }

        private static void RequireNativeTimeOwner(string version, AssetTypeValueField pass, List<Variant> vertices, List<Variant> pixels,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(version == "2019.3.2f1" && vertices.Count == 1 && pixels.Count == 1
                && vertices.Concat(pixels).All(v => v.Global.Length == 0 && v.Local.Length == 0
                    && Number(v.Record, "m_ShaderHardwareTier") == 3 && Number(v.Record, "m_ShaderRequirements") == 1)
                && vertices[0].Version == 0x10040 && pixels[0].Version == 0x40
                && Number(pass, "m_ProgramMask") == 6 && !Field(pass, "m_HasInstancingVariant").AsBool,
                "Unqualified original MONO native-time owner/selectors");
            Require(!properties.ContainsKey("_Time"), "Original MONO native time cannot be material-owned");
            var vertex = VertexPlan(vertices[0].Record, name);
            Require(vertex.ObjectToWorldBuffer == 0 && vertex.ViewProjectionBuffer == 1
                && vertex.Buffers.Single(b => b.Register == 0).Rows == 11, "Unqualified native-time owner vertex bindings");
            var fragment = pixels[0].Record; NoLooseBindings(fragment); var buffers = Items(fragment, "m_ConstantBuffers");
            Require(buffers.Count == 2 && name(Number(buffers[0], "m_NameIndex")) == "$Globals"
                && name(Number(buffers[1], "m_NameIndex")) == "UnityPerCamera"
                && Slot(fragment, buffers[0]) == 0, "Unqualified native-time material group");
            // Authored fields and textures have no fixed engine ABI. Prove their
            // ownership, complete ranges and dimensions from this original owner;
            // retain the independently qualified native time layout unchanged.
            PixelPlan(fragment, name, properties, true);
        }

        private static ProgramRetargetingPlan PixelPlan(AssetTypeValueField record, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, bool nativeTime)
        {
            NoLooseBindings(record); var buffers = new List<ConstantBufferSlot>();
            foreach (var buffer in Items(record, "m_ConstantBuffers"))
            {
                if (nativeTime && name(Number(buffer, "m_NameIndex")) == "UnityPerCamera")
                {
                    var fields = Items(buffer, "m_VectorParams");
                    Require(Number(buffer, "m_Size") == 144 && Slot(record, buffer) == 1
                        && Items(buffer, "m_MatrixParams").Count == 0 && Items(buffer, "m_StructParams").Count == 0 && fields.Count == 1
                        && name(Number(fields[0], "m_NameIndex")) == "_Time" && Number(fields[0], "m_Index") == 0
                        && Number(fields[0], "m_Type") == 0 && Number(fields[0], "m_ArraySize") == 0 && Number(fields[0], "m_Dim") == 4,
                        "Unqualified original MONO fragment native-time layout");
                    buffers.Add(new ConstantBufferSlot(1, 9, new[] { 15, 0, 0, 0, 0, 0, 0, 0, 0 }));
                    continue;
                }
                Require(name(Number(buffer, "m_NameIndex")) == "$Globals" && Items(buffer, "m_MatrixParams").Count == 0 && Items(buffer, "m_StructParams").Count == 0,
                    "MONO pixel requires material-only scalar/vector buffers");
                var size = Number(buffer, "m_Size"); RequireValid(size > 0 && size % 16 == 0, "Invalid MONO material buffer size");
                RequireLimit(size <= 65536, "MONO material buffer exceeds the size limit"); var masks = new int[size / 16];
                foreach (var parameter in Items(buffer, "m_VectorParams"))
                {
                    var semantic = name(Number(parameter, "m_NameIndex")); var dim = Number(parameter, "m_Dim"); var offset = Number(parameter, "m_Index");
                    // Vector properties may feed narrower compiled float vectors. Keep the native field width and exclude every unreported component.
                    var material = properties.TryGetValue(semantic, out var property) && (Number(property, "m_Type") == 0 && dim == 4
                        || Number(property, "m_Type") == 1 && dim >= 1 && dim <= 4 || (Number(property, "m_Type") == 2 || Number(property, "m_Type") == 3) && dim == 1);
                    var scale = semantic.EndsWith("_ST", StringComparison.Ordinal) && dim == 4 && properties.TryGetValue(semantic.Substring(0, semantic.Length - 3), out var texture) && Number(texture, "m_Type") == 4;
                    Require((material || scale) && Number(parameter, "m_Type") == 0 && Number(parameter, "m_ArraySize") == 0, "Unsupported non-material MONO pixel field: " + semantic);
                    RequireValid(offset >= 0 && offset % 4 == 0 && dim >= 1 && dim <= 4 && offset % 16 / 4 + dim <= 4 && offset + dim * 4 <= size, "Invalid MONO material field range");
                    var mask = ((1 << (int)dim) - 1) << (int)(offset % 16 / 4);
                    RequireValid((masks[offset / 16] & mask) == 0, "Overlapping MONO material fields"); masks[offset / 16] |= mask;
                }
                buffers.Add(new ConstantBufferSlot(Slot(record, buffer), (int)size / 16, masks));
            }
            var textures = new List<TextureSlot>(); var samplers = new HashSet<int>();
            foreach (var texture in Items(record, "m_TextureParams"))
            {
                var semantic = name(Number(texture, "m_NameIndex"));
                Require(properties.TryGetValue(semantic, out var property) && Number(property, "m_Type") == 4 && Number(Field(property, "m_DefTexture"), "m_TexDim") == 2
                    && Number(texture, "m_Dim") == 2 && !Field(texture, "m_MultiSampled").AsBool, "MONO pixel texture requires an exact material Texture2D");
                var slot = Number(texture, "m_Index"); var sampler = Number(texture, "m_SamplerIndex");
                RequireValid(slot >= 0 && slot < 128 && sampler >= -1 && sampler < 16, "Invalid MONO texture/sampler slot");
                textures.Add(new TextureSlot((int)slot, 3)); if (sampler >= 0) samplers.Add((int)sampler);
            }
            return new ProgramRetargetingPlan(0, buffers, textures, samplers, new BufferScalarLocation[0], null, new StereoRowMapping[0]);
        }

        internal static BufferBindingEdit StereoViewProjectionEdit()
        {
            var edit = new BufferBindingEdit { SourceName = SourceFrame, TargetName = TargetFrame, TargetSize = 1056 };
            edit.ParameterOffsets.Add(SourceMatrix, 512); edit.ParameterNames.Add(SourceMatrix, TargetMatrix); edit.ParameterArraySizes.Add(SourceMatrix, 2);
            return edit;
        }

        internal static void RewriteVertexMetadata(AssetTypeValueField record, Func<long, string> name, Func<string, long> index)
        {
            var buffer = Items(record, "m_ConstantBuffers").Single(b => name(Number(b, "m_NameIndex")) == SourceFrame);
            var binding = Items(record, "m_ConstantBufferBindings").Single(b => Number(b, "m_NameIndex") == Number(buffer, "m_NameIndex"));
            var targetIndex = index(TargetFrame); SetNumber(Field(buffer, "m_NameIndex"), targetIndex); SetNumber(Field(buffer, "m_Size"), 1056);
            SetNumber(Field(binding, "m_NameIndex"), targetIndex);
            var matrix = Items(buffer, "m_MatrixParams")[0]; SetNumber(Field(matrix, "m_NameIndex"), index(TargetMatrix));
            SetNumber(Field(matrix, "m_Index"), 512); SetNumber(Field(matrix, "m_ArraySize"), 2);
        }

        internal static void AppendKeywords(AssetTypeValueField record, params long[] indices)
        {
            var array = Array(Field(record, "m_GlobalKeywordIndices"));
            Require(array.TemplateField.Children.Count == 2 && array.TemplateField.Children[1].Type == "UInt16"
                && !array.TemplateField.Children[1].IsArray && array.TemplateField.Children[1].Children.Count == 0, "Unsupported global keyword element schema");
            var records = array.Children.ToList();
            foreach (var index in indices)
            {
                RequireLimit(index >= 0 && index <= ushort.MaxValue, "Added keyword exceeds UInt16 name-index range");
                records.Add(new AssetTypeValueField { TemplateField = array.TemplateField.Children[1], Value = new AssetTypeValue((ushort)index), Children = new List<AssetTypeValueField>() });
            }
            ReplaceArray(array, records);
        }

        private static void AddTag(AssetTypeValueField tags, string name, string value)
        {
            var array = Array(Field(tags, "tags"));
            Require(!array.Children.Any(p => Text(p, "first").Equals(name, StringComparison.OrdinalIgnoreCase)), "Existing " + name + " tag is preserved; optional tag insertion cannot replace it");
            AppendPair(array, name, value);
        }
    }
}
