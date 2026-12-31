using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal sealed class ShaderRewrite
    {
        internal ShaderConversionReport Report;
        internal ProgramEntries OriginalProgramViews;
        internal ProgramEntries OutputProgramViews;
        internal List<byte[]> OriginalPrograms
        {
            get => OriginalProgramViews.AsArrays();
            set => OriginalProgramViews = new ProgramEntries(value);
        }
        internal List<byte[]> OutputPrograms
        {
            get => OutputProgramViews.AsArrays();
            set => OutputProgramViews = new ProgramEntries(value);
        }
        internal ShaderProgramLayout DeferredProgramTable;
    }

    internal static class LegacyUnlitRule
    {
        private const string StereoKeyword = "UNITY_SINGLE_PASS_STEREO";
        private const string SpiKeyword = "STEREO_INSTANCING_ON";
        private const int MaximumKeywordCount = 256;

        private sealed class StageVariant
        {
            internal AssetTypeValueField Record;
            internal long[] Keywords;
            internal long[] LocalKeywords;
            internal long HardwareTier;
            internal bool Stereo;
        }

        private sealed class KeywordFamily
        {
            internal StageVariant Mono;
            internal StageVariant Stereo;
        }

        private sealed class StageData
        {
            internal AssetTypeValueField Array;
            internal List<StageVariant> Variants;
            internal List<KeywordFamily> Families;
        }

        private sealed class VertexRewrite
        {
            internal AssetTypeValueField Record;
            internal byte[] Program;
            internal ConversionReport Report;
        }

        internal static int EntrySize(AssetTypeValueField tree) => ShaderSerializationSchema.Read(tree).EntrySize;

        internal static bool HasProceduralInstancingVariant(AssetTypeValueField pass)
            => ShaderSerializationSchema.ProceduralInstancing(pass);

        internal static bool HasCompatibleEnvelope(ShaderSerializationSchema schema, int envelopeVersion)
            => schema.SupportsEnvelope(envelopeVersion);

        // These observed layouts qualify only the original MONO path, not the
        // earlier 2019.4 mixed-backend, larger-table, or stereo-coexistence rules.
        internal static bool IsLate2019MonoLayout(string version)
            => version == "2019.4.40f1" || version == "2019.4.41f2";

        internal static List<byte[]> Programs(AssetTypeValueField tree, int entrySize, bool converted = false, bool allowEmpty = false, string version = null)
            => ShaderProgramLayout.Read(tree, entrySize, version, converted, allowEmpty).TargetPrograms;

        // Structural, original-player, authored-primary and MONO routes require a runtime-owned
        // compatibility keyword or native dispatch. Keep them on the general conversion path.
        internal static ShaderRewrite PatchDirectStandalone(AssetTypeValueField tree, string version, bool addTags)
        {
            Require(!IsLate2019MonoLayout(version), "This source layout is handled by the runtime-dependent MONO route.");
            var rewrite = PatchLegacy(tree, version, addTags);
            Require(rewrite.Report.RuntimeRequirements.Count == 0 && rewrite.Report.RuntimeBufferPlans.Count == 0,
                "The standalone shader requires additional runtime services.");
            return rewrite;
        }

        internal static ShaderRewrite Patch(AssetTypeValueField tree, string version, bool addTags, bool deferProgramTable = false,
            bool preferOriginalPlayerCamera = false, bool preferNativeUrp = false, bool allowNativeUrpCameraDepth = false)
        {
            if (ShaderSerializationSchema.Read(tree).IsPlayer)
            {
                UnsupportedShaderException originalSpiRejection = null;
                // Preserve the existing narrow append and its successful output ABI.
                if (version == "2021.3.16f1")
                {
                    var isolated = tree.Clone();
                    try
                    {
                        var appended = Unity2021OriginalSpiRule.Patch(isolated, addTags);
                        if (preferOriginalPlayerCamera)
                        {
                            var source = tree.Clone();
                            try
                            {
                                var original = Unity2021OriginalSourceRule.PatchStandalone(source, version, addTags);
                                tree.Children = source.Children; tree.Value = source.Value;
                                return original;
                            }
                            catch (UnsupportedShaderException)
                            {
                                // The compact append remains the valid conversion if the complete source replay cannot qualify.
                            }
                        }
                        tree.Children = isolated.Children; tree.Value = isolated.Value;
                        return appended;
                    }
                    catch (UnsupportedShaderException rejection) { originalSpiRejection = rejection; }
                }
                var standalone = tree.Clone();
                try
                {
                    var appended = Unity2021OriginalSourceRule.PatchStandalone(standalone, version, addTags);
                    tree.Children = standalone.Children; tree.Value = standalone.Value;
                    return appended;
                }
                catch (UnsupportedShaderException rejection)
                {
                    if (originalSpiRejection != null)
                        throw ShaderRuleDiagnostics.Rejected(
                            new ShaderRuleAttempt("Original player SPI append", originalSpiRejection),
                            new ShaderRuleAttempt("Standalone player source", rejection));
                    throw;
                }
            }
            // A rejected rule must not leave metadata edits for the next rule or caller.
            AssetTypeValueField candidate;
            ShaderRewrite rewrite;
            if (IsLate2019MonoLayout(version))
            {
                candidate = PublicationRoot(tree);
                rewrite = MonoToSpiShaderRule.Patch(candidate, version, addTags);
            }
            else try
            {
                // Check the original shape before allocating an editable pass tree.
                RequireLegacyShape(tree, version);
                candidate = tree.Clone();
                rewrite = PatchLegacyPass(candidate, version, addTags);
                Require(rewrite.Report.RuntimeRequirements.Count == 0, "Legacy pass routing requires explicit compatibility variants");
            }
            catch (UnsupportedShaderException legacyRejection)
            {
                // Preserve an existing direct success. Only replace a runtime-dependent
                // conversion when all selected stages can consume native URP globals.
                candidate = StructuralShaderRule.CopyCandidate(tree);
                if (preferNativeUrp && StructuralShaderRule.CanTryNativeCamera(tree))
                {
                    try
                    {
                        rewrite = StructuralShaderRule.PatchNativeCamera(candidate, tree, version, deferProgramTable, allowNativeUrpCameraDepth);
                        tree.Children = candidate.Children;
                        tree.Value = candidate.Value;
                        return rewrite;
                    }
                    catch (UnsupportedShaderException) { candidate = StructuralShaderRule.CopyCandidate(tree); }
                }
                try { rewrite = StructuralShaderRule.Patch(candidate, version, addTags, deferProgramTable); }
                catch (UnsupportedShaderException originalRejection)
                {
                    candidate = PublicationRoot(tree);
                    try { rewrite = MonoToSpiShaderRule.Patch(candidate, version, addTags); }
                    catch (UnsupportedShaderException monoRejection)
                    {
                        if (!addTags && OriginalSpiSourceRule.TryPatchStandaloneCapture(tree, version, out var capture))
                            return capture;
                        if (!StructuralShaderRule.HasOriginalObjectInstancingLabel(tree))
                            throw ShaderRuleDiagnostics.Rejected(
                                new ShaderRuleAttempt("Legacy", legacyRejection),
                                new ShaderRuleAttempt("Structural", originalRejection),
                                new ShaderRuleAttempt("MONO", monoRejection));
                        candidate = StructuralShaderRule.CopyCandidate(tree);
                        try { rewrite = StructuralShaderRule.PatchRetainingObjectInstancing(candidate, version, addTags, deferProgramTable); }
                        catch (UnsupportedShaderException instanceSelectionRejection)
                        {
                            throw ShaderRuleDiagnostics.Rejected(
                                new ShaderRuleAttempt("Legacy", legacyRejection),
                                new ShaderRuleAttempt("Structural", originalRejection),
                                new ShaderRuleAttempt("MONO", monoRejection),
                                new ShaderRuleAttempt("retained object-instancing selection", instanceSelectionRejection));
                        }
                    }
                }
            }
            tree.Children = candidate.Children;
            tree.Value = candidate.Value;
            return rewrite;
        }

        internal static ShaderRewrite PatchLegacy(AssetTypeValueField tree, string version, bool addTags)
        {
            RequireLegacyShape(tree, version);
            return PatchLegacyPass(tree, version, addTags);
        }

        private static void RequireLegacyShape(AssetTypeValueField tree, string version)
        {
            Require(!ShaderSerializationSchema.Read(tree).IsPlayer, "Player program/parameter serialization requires its separately qualified conversion route");
            var form = Field(tree, "m_ParsedForm");
            ShaderDependencyRequirements.RequireStandalone(tree, version);
            Require(Items(form, "m_SubShaders").Count == 1, "Only one subshader is supported");
            var subshader = Items(form, "m_SubShaders")[0];
            Require(Items(subshader, "m_Passes").Count == 1, "Multiple passes require separate conversion rules");
            var pass = Items(subshader, "m_Passes")[0];
            Require(Number(pass, "m_Type") == 0 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == "", "UsePass/GrabPass is unsupported");
            Require(!HasProceduralInstancingVariant(pass), "Procedural instancing requires a separate rule");
        }

        private static ShaderRewrite PatchLegacyPass(AssetTypeValueField tree, string version, bool addTags)
        {
            var schema = ShaderSerializationSchema.Read(tree);
            var entrySize = schema.EntrySize;
            var keywordField = entrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
            var form = Field(tree, "m_ParsedForm");
            var subshader = Items(form, "m_SubShaders")[0];
            var pass = Items(subshader, "m_Passes")[0];
            var layout = ShaderProgramLayout.Read(tree, entrySize, version);
            var stages = new List<string> { "progGeometry", "progHull", "progDomain" };
            if (entrySize == 12) stages.Add("progRayTracing");
            foreach (var stage in stages) Require(!layout.TargetRecords(pass, stage).Any(), "Unsupported stage " + stage);
            var nameArray = Array(Field(pass, "m_NameIndices"));
            var names = new Dictionary<long, string>();
            var nameValues = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in nameArray.Children)
            {
                var index = Number(pair, "second");
                var value = Text(pair, "first");
                RequireValid(index >= 0 && !names.ContainsKey(index) && nameValues.Add(value), "Invalid or duplicate shader name indices");
                RequireLimit(index <= int.MaxValue - 2, "Invalid or duplicate shader name indices");
                names.Add(index, value);
            }
            string Name(long index)
            {
                RequireValid(names.ContainsKey(index), "Missing shader name index " + index);
                return names[index];
            }
            var stereoKeywords = names.Where(p => p.Value == StereoKeyword).Select(p => p.Key).ToArray();
            Require(stereoKeywords.Length == 1, "Missing or duplicated original single-pass-stereo keyword");
            var activeKeywords = layout.IsMixed ? new HashSet<string>(layout.TargetKeywords(pass).Select(Name), StringComparer.Ordinal) : nameValues;
            Require(!activeKeywords.Contains(SpiKeyword), "Shader already has SPI metadata");
            var stereoIndex = stereoKeywords[0];
            var vertex = ReadStage(pass, "progVertex", 15, entrySize, keywordField, stereoIndex, Name, layout);
            var fragment = ReadStage(pass, "progFragment", 17, entrySize, keywordField, stereoIndex, Name, layout);
            ShaderHardwareTierPairing.RequireStageCoverage(vertex.Variants, fragment.Variants,
                v => v.HardwareTier, v => v.Keywords, v => v.LocalKeywords);
            Require(vertex.Variants.Count + fragment.Variants.Count <= UnityProgramTable.MaximumInputProgramCount, "Original shader stage records exceed the 1024-program limit");
            var records = vertex.Variants.Concat(fragment.Variants).Select(v => v.Record).ToArray();
            // This route preserves all declarations and never interprets Inspector drawers.
            var originalPropertyBytes = Field(form, "m_PropInfo").WriteToByteArray(false);
            var properties = ShaderMaterialProperties.ReadOriginal(Items(Field(form, "m_PropInfo"), "m_Props"), version);
            foreach (var program in fragment.Variants) CheckFragment(program.Record, Name, properties);
            foreach (var program in vertex.Variants) CheckVertex(program.Record, Name);
            var original = layout.TargetProgramViews;
            var indices = records.Select(p => Number(p, "m_BlobIndex")).ToArray();
            RequireValid(indices.All(i => i >= 0 && i < original.Count), "Invalid subprogram blob index");
            Require(indices.Distinct().OrderBy(i => i).SequenceEqual(Enumerable.Range(0, original.Count).Select(i => (long)i)),
                "Unreferenced program records are unsupported");
            var outputCount = original.Count + vertex.Families.Count + fragment.Families.Count;
            RequireLimit(outputCount <= UnityProgramTable.MaximumOutputProgramCount, "Added SPI families would exceed the 2048-program output limit");
            var envelopes = original.Select(UnityProgram.ParseView).ToArray();
            for (var index = 0; index < original.Count; index++)
            {
                RequireValid(HasCompatibleEnvelope(schema, envelopes[index].Version), "Subprogram envelope version does not match the Unity class schema");
                RequirePreserved(envelopes[index].Encode().AsSpan().SequenceEqual(original[index].Span), "Subprogram envelope cannot round-trip exactly");
            }
            foreach (var variant in vertex.Variants.Concat(fragment.Variants))
            {
                var envelope = envelopes[(int)Number(variant.Record, "m_BlobIndex")];
                RequireValid(envelope.ProgramType == Number(variant.Record, "m_GpuProgramType")
                    && envelope.Keywords.SequenceEqual(variant.Keywords.Select(Name))
                    && envelope.LocalKeywords.SequenceEqual(variant.LocalKeywords.Select(Name)), "Program metadata/envelope mismatch");
            }
            foreach (var family in fragment.Families)
            {
                Require(envelopes[(int)Number(family.Mono.Record, "m_BlobIndex")].Dxbc.SequenceEqual(envelopes[(int)Number(family.Stereo.Record, "m_BlobIndex")].Dxbc),
                    "Stereo fragment math differs for feature family; a fragment stereo rule is required");
                RequireNumberedFragmentOutputs(envelopes[(int)Number(family.Stereo.Record, "m_BlobIndex")].Dxbc);
            }
            var nextIndex = checked((int)names.Keys.Max() + 1);
            var existingSpi = names.Where(p => p.Value == SpiKeyword).ToArray();
            var spiIndex = existingSpi.Length == 0 ? nextIndex : (int)existingSpi[0].Key;
            var existingView = names.Where(p => p.Value == "UnityStereoViewBuffer").ToArray();
            var viewIndex = existingView.Length == 0 ? nextIndex + (existingSpi.Length == 0 ? 1 : 0) : (int)existingView[0].Key;
            var output = new List<ReadOnlyMemory<byte>>(outputCount);
            output.AddRange(original);
            var vertexRecords = vertex.Array.Children.ToList();
            var fragmentRecords = fragment.Array.Children.ToList();
            var conversions = new List<ConversionReport>();
            foreach (var family in vertex.Families)
            {
                var rewrite = ConvertVertex(family, envelopes[(int)Number(family.Stereo.Record, "m_BlobIndex")], Name, keywordField, stereoIndex, spiIndex, viewIndex, output.Count);
                vertexRecords.Add(rewrite.Record);
                output.Add(rewrite.Program);
                conversions.Add(rewrite.Report);
            }
            foreach (var family in fragment.Families)
            {
                var spiFragment = family.Stereo.Record.Clone();
                var envelope = envelopes[(int)Number(family.Stereo.Record, "m_BlobIndex")].Clone();
                envelope.Keywords = envelope.Keywords.Select(k => k == StereoKeyword ? SpiKeyword : k).ToArray();
                SetNumber(Field(spiFragment, "m_BlobIndex"), output.Count);
                ReplaceStereoKeyword(spiFragment, keywordField, stereoIndex, spiIndex);
                fragmentRecords.Add(spiFragment);
                output.Add(envelope.Encode());
            }
            ReplaceArray(vertex.Array, vertexRecords);
            ReplaceArray(fragment.Array, fragmentRecords);
            if (existingSpi.Length == 0) AppendPair(nameArray, SpiKeyword, spiIndex);
            if (existingView.Length == 0) AppendPair(nameArray, "UnityStereoViewBuffer", viewIndex);
            ReplaceArray(nameArray, nameArray.Children.OrderBy(pair => Text(pair, "first"), StringComparer.Ordinal).ToList());
            if (addTags)
            {
                AddTag(Field(subshader, "m_Tags"), "RenderPipeline", "UniversalPipeline");
                AddTag(Field(Field(pass, "m_State"), "m_Tags"), "LIGHTMODE", "SRPDEFAULTUNLIT");
            }
            layout.WriteViews(output);
            RequirePreserved(originalPropertyBytes.SequenceEqual(Field(form, "m_PropInfo").WriteToByteArray(false)),
                "Legacy unlit conversion changed an original property declaration or Inspector attribute");
            var runtimeRequirements = new List<ShaderRuntimeRequirement>();
            foreach (var tag in Items(Field(Field(pass, "m_State"), "m_Tags"), "tags"))
            {
                if (!Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)) continue;
                var mode = Text(tag, "second");
                if (mode != "" && !new[] { "SRPDEFAULTUNLIT", "UNIVERSALFORWARD", "UNIVERSALFORWARDONLY" }.Contains(mode.ToUpperInvariant()))
                    runtimeRequirements.Add(new ShaderRuntimeRequirement("PassRouting", mode, "Schedule the original pass explicitly; stock URP forward drawing does not route this legacy LightMode. No lighting or pass-equivalence substitution was performed."));
            }
            return new ShaderRewrite { OriginalProgramViews = original, OutputProgramViews = new ProgramEntries(output), Report = new ShaderConversionReport(Text(form, "m_Name"), original.Count, output.Count, conversions.AsReadOnly(), runtimeRequirements: runtimeRequirements.AsReadOnly()) };
        }

        private static void RequireNumberedFragmentOutputs(byte[] program)
        {
            Require(BitConverter.ToUInt32(program, 20) == 1, "Unsupported legacy fragment container version");
            var validation = D3D11ProgramValidator.Validate(program);
            if (validation.RejectionKind != ProgramRejectionKind.Unsupported)
                RequireProgram(validation.RejectionKind, "Legacy fragment DXBC: " + string.Join("; ", validation.Diagnostics));
            // The v1 container is bounded even when an opcode is unsupported.
            // SV_Depth uses UINT_MAX, not a color register. This unmarked copy path cannot
            // express its runtime obligation; let the isolated structural fallback handle it.
            for (var i = 0; i < BitConverter.ToInt32(program, 28); i++)
            {
                var offset = BitConverter.ToInt32(program, 32 + 4 * i);
                if (BitConverter.ToUInt32(program, offset) != 0x4e47534f) continue; // OSGN
                Require(BitConverter.ToUInt32(program, offset + 12) == 8, "Unsupported legacy fragment signature table");
                var count = BitConverter.ToInt32(program, offset + 8);
                for (var entry = 0; entry < count; entry++)
                    Require(BitConverter.ToUInt32(program, offset + 16 + entry * 24 + 16) != uint.MaxValue,
                        "Special fragment output requires explicit compatibility variants and a runtime contract");
            }
        }

        private static StageData ReadStage(AssetTypeValueField pass, string stageName, int programType, int entrySize, string keywordField, long stereoIndex, Func<long, string> name, ShaderProgramLayout layout)
        {
            var array = Array(Field(Field(pass, stageName), "m_SubPrograms"));
            Require(array.Children.Any(layout.IsTarget), "Unsupported " + stageName + " variant count");
            RequireLimit(array.Children.Count <= UnityProgramTable.MaximumInputProgramCount, "Unsupported " + stageName + " variant count");
            var variants = new List<StageVariant>();
            var mono = new Dictionary<string, StageVariant>(StringComparer.Ordinal);
            var stereo = new Dictionary<string, StageVariant>(StringComparer.Ordinal);
            string FamilyKey(StageVariant variant) => ShaderHardwareTierPairing.Family(variant.HardwareTier,
                variant.Keywords.Where(k => k != stereoIndex), variant.LocalKeywords);
            foreach (var record in array.Children.Where(layout.IsTarget))
            {
                Require(Number(record, "m_GpuProgramType") == programType, "Only SM4 vertex/fragment programs are supported");
                var tier = Number(record, "m_ShaderHardwareTier");
                Require(tier >= 0 && tier <= 3, "Unsupported shader hardware tier");
                if (entrySize == 8) Require(!record.Children.Any(f => f.FieldName == "m_GlobalKeywordIndices" || f.FieldName == "m_LocalKeywordIndices"), "Unexpected 2018.1 keyword schema");
                var keywordItems = Items(record, keywordField);
                var localItems = entrySize == 12 ? Items(record, "m_LocalKeywordIndices") : new List<AssetTypeValueField>();
                RequireLimit(keywordItems.Count <= MaximumKeywordCount && localItems.Count <= MaximumKeywordCount - keywordItems.Count, "Shader variant exceeds the 256-keyword limit");
                var keywords = keywordItems.Select(Number).ToArray();
                var localKeywords = localItems.Select(Number).ToArray();
                var allNames = keywords.Concat(localKeywords).Select(name).ToArray();
                RequireValid(allNames.Distinct(StringComparer.Ordinal).Count() == allNames.Length && allNames.All(k => k.Length > 0), "Duplicate or empty shader variant keyword");
                Require(!allNames.Any(k => k == "INSTANCING_ON" || k == "PROCEDURAL_INSTANCING_ON" || k == "DOTS_INSTANCING_ON" || k == "STEREO_MULTIVIEW_ON"), "Object instancing, procedural instancing, or multiview keywords require separate rules");
                Require(!localKeywords.Contains(stereoIndex), "The engine stereo keyword must be global");
                var variant = new StageVariant { Record = record, Keywords = keywords, LocalKeywords = localKeywords,
                    HardwareTier = tier, Stereo = keywords.Contains(stereoIndex) };
                var family = FamilyKey(variant);
                var target = variant.Stereo ? stereo : mono;
                Require(!target.ContainsKey(family), "Ambiguous " + stageName + " " + (variant.Stereo ? "SPS" : "mono") + " feature family");
                target.Add(family, variant);
                variants.Add(variant);
            }
            Require(mono.Count == stereo.Count && mono.Keys.All(stereo.ContainsKey), "Unpaired mono/SPS feature family in " + stageName);
            // Pair by sets, but append SPI records in original SPS order, never dictionary order.
            var families = variants.Where(v => v.Stereo).Select(v => new KeywordFamily { Mono = mono[FamilyKey(v)], Stereo = v }).ToList();
            return new StageData { Array = array, Variants = variants, Families = families };
        }

        private static VertexRewrite ConvertVertex(KeywordFamily family, UnityProgram source, Func<long, string> Name, string keywordField, long stereoIndex, int spiIndex, int viewIndex, int blobIndex)
        {
            var monoVertex = family.Mono.Record;
            var stereoVertex = family.Stereo.Record;
            var eyeBuffers = Items(stereoVertex, "m_ConstantBuffers").Where(cb => Name(Number(cb, "m_NameIndex")) == "UnityStereoEyeIndex").ToArray();
            Require(eyeBuffers.Length == 1 && Items(eyeBuffers[0], "m_VectorParams").Count == 1, "Unsupported stereo eye binding");
            var eye = Items(eyeBuffers[0], "m_VectorParams")[0];
            Require(Name(Number(eye, "m_NameIndex")) == "unity_StereoEyeIndex" && Number(eye, "m_Index") == 0 && Number(eye, "m_Type") == 1 && Number(eye, "m_Dim") == 1 && Number(eye, "m_ArraySize") == 0,
                "Unsupported stereo eye parameter layout");
            AssetTypeValueField Binding(AssetTypeValueField buffer)
            {
                var bindings = Items(stereoVertex, "m_ConstantBufferBindings").Where(b => Number(b, "m_NameIndex") == Number(buffer, "m_NameIndex")).ToArray();
                RequireValid(bindings.Length == 1, "Missing or duplicated stereo constant-buffer slot");
                return bindings[0];
            }
            var eyeBinding = Binding(eyeBuffers[0]);
            var viewBuffers = Items(stereoVertex, "m_ConstantBuffers").Where(cb => Name(Number(cb, "m_NameIndex")) == "UnityStereoGlobals").ToArray();
            Require(viewBuffers.Length == 1 && Number(viewBuffers[0], "m_Size") == 1088 && Items(viewBuffers[0], "m_VectorParams").Count <= 1 && Items(viewBuffers[0], "m_MatrixParams").Count == 1,
                "Unsupported stereo view buffer metadata");
            var view = viewBuffers[0];
            var stereoCamera = Items(view, "m_VectorParams").Count == 1;
            if (stereoCamera)
            {
                var camera = Items(view, "m_VectorParams")[0];
                Require(Name(Number(camera, "m_NameIndex")) == "unity_StereoWorldSpaceCameraPos" && Number(camera, "m_Index") == 1024 && Number(camera, "m_ArraySize") == 2 && Number(camera, "m_Type") == 0 && Number(camera, "m_Dim") == 3,
                    "Unsupported stereo camera parameter metadata");
            }
            Require(Items(monoVertex, "m_ConstantBuffers").Count(cb => Name(Number(cb, "m_NameIndex")) == "UnityPerCamera") == (stereoCamera ? 1 : 0)
                && Items(stereoVertex, "m_ConstantBuffers").All(cb => Name(Number(cb, "m_NameIndex")) != "UnityPerCamera"), "Mono and stereo camera bindings are inconsistent");
            var matrix = Items(view, "m_MatrixParams")[0];
            Require(Name(Number(matrix, "m_NameIndex")) == "unity_StereoMatrixVP" && Number(matrix, "m_Index") == 384 && Number(matrix, "m_ArraySize") == 2 && Number(matrix, "m_RowCount") == 4 && Number(matrix, "m_Type") == 0,
                "Unsupported stereo view matrix metadata");
            var viewBinding = Binding(view);
            var spiVertex = stereoVertex.Clone();
            var spiEnvelope = source.Clone();
            var conversion = D3D11StereoConverter.Convert(spiEnvelope.Dxbc);
            RequireProgram(conversion.RejectionKind, "DXBC: " + string.Join("; ", conversion.Diagnostics));
            RequireValid(conversion.Report.EyeBufferRegister == Number(eyeBinding, "m_Index") && conversion.Report.StereoBufferRegister == Number(viewBinding, "m_Index"), "Constant-buffer metadata does not match the verified bytecode slots");
            RequireValid(conversion.Report.StereoCameraPositionPreserved == stereoCamera, "Stereo camera metadata does not match the verified bytecode layout");
            spiEnvelope.Dxbc = conversion.Program;
            spiEnvelope.Bindings = UnityProgram.RelocateStereoBindings(spiEnvelope.Bindings, stereoCamera);
            spiEnvelope.Keywords = spiEnvelope.Keywords.Select(k => k == StereoKeyword ? SpiKeyword : k).ToArray();
            var viewNameIndex = Number(view, "m_NameIndex");
            foreach (var buffer in Items(spiVertex, "m_ConstantBuffers").Where(cb => Number(cb, "m_NameIndex") == viewNameIndex))
            {
                SetNumber(Field(buffer, "m_NameIndex"), viewIndex);
                SetNumber(Field(buffer, "m_Size"), 1056);
                SetNumber(Field(Items(buffer, "m_MatrixParams")[0], "m_Index"), 512);
            }
            foreach (var binding in Items(spiVertex, "m_ConstantBufferBindings").Where(b => Number(b, "m_NameIndex") == viewNameIndex)) SetNumber(Field(binding, "m_NameIndex"), viewIndex);
            SetNumber(Field(spiVertex, "m_BlobIndex"), blobIndex);
            ReplaceStereoKeyword(spiVertex, keywordField, stereoIndex, spiIndex);
            SetNumber(Field(spiVertex, "m_ShaderRequirements"), Number(spiVertex, "m_ShaderRequirements") | (1L << 11) | (1L << 21));
            return new VertexRewrite { Record = spiVertex, Program = spiEnvelope.Encode(), Report = conversion.Report };
        }

        private static void ReplaceStereoKeyword(AssetTypeValueField record, string keywordField, long stereoIndex, int spiIndex)
        {
            foreach (var keyword in Items(record, keywordField))
                if (Number(keyword) == stereoIndex) SetNumber(keyword, spiIndex);
        }

        private static void AddTag(AssetTypeValueField tags, string name, string value)
        {
            var array = Array(Field(tags, "tags"));
            Require(!array.Children.Any(pair => string.Equals(Text(pair, "first"), name, StringComparison.OrdinalIgnoreCase)), "Existing " + name + " tag is outside the legacy rule");
            AppendPair(array, name, value);
        }

        private static void CheckFragment(AssetTypeValueField program, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            foreach (var key in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" }) Require(Items(program, key).Count == 0, "Fragment has unsupported non-material bindings: " + key);
            foreach (var buffer in Items(program, "m_ConstantBuffers"))
            {
                Require(name(Number(buffer, "m_NameIndex")) == "$Globals", "Fragment depends on non-material constant buffer " + name(Number(buffer, "m_NameIndex")));
                Require(Items(buffer, "m_MatrixParams").Count == 0 && ShaderSerializationSchema.ConstantBufferStructures(buffer).Count == 0, "Fragment has matrix or structured bindings");
                foreach (var parameter in Items(buffer, "m_VectorParams"))
                {
                    var parameterName = name(Number(parameter, "m_NameIndex"));
                    Require(properties.ContainsKey(parameterName) || (parameterName.EndsWith("_ST", StringComparison.Ordinal) && properties.ContainsKey(parameterName.Substring(0, parameterName.Length - 3))), "Fragment depends on non-property global " + parameterName);
                }
            }
            foreach (var texture in Items(program, "m_TextureParams"))
            {
                var textureName = name(Number(texture, "m_NameIndex"));
                Require(properties.ContainsKey(textureName) && Number(properties[textureName], "m_Type") == 4 && Number(texture, "m_Dim") == 2, "Unsupported fragment texture binding " + textureName + " (dimension " + Number(texture, "m_Dim") + ")");
            }
        }

        private static void CheckVertex(AssetTypeValueField program, Func<long, string> name)
        {
            var allowed = new HashSet<string>(new[] { "UnityPerCamera", "UnityPerDraw", "UnityPerFrame", "UnityStereoGlobals", "UnityStereoEyeIndex", "unity_ObjectToWorld", "unity_WorldToObject", "_WorldSpaceCameraPos", "unity_MatrixVP", "unity_StereoMatrixVP", "unity_StereoWorldSpaceCameraPos", "unity_StereoEyeIndex" }, StringComparer.Ordinal);
            foreach (var key in new[] { "m_VectorParams", "m_MatrixParams", "m_TextureParams", "m_BufferParams", "m_UAVParams", "m_Samplers" }) Require(Items(program, key).Count == 0, "Vertex has unsupported global bindings");
            foreach (var buffer in Items(program, "m_ConstantBuffers"))
            {
                var bufferName = name(Number(buffer, "m_NameIndex"));
                Require(allowed.Contains(bufferName) && ShaderSerializationSchema.ConstantBufferStructures(buffer).Count == 0, "Vertex has unsupported constant buffer " + bufferName);
                var parameters = Items(buffer, "m_VectorParams").Concat(Items(buffer, "m_MatrixParams"));
                Require(parameters.All(parameter => allowed.Contains(name(Number(parameter, "m_NameIndex")))), "Vertex has non-transform or non-stereo bindings");
                if (bufferName == "UnityPerDraw" && Number(buffer, "m_Size") == 176)
                {
                    // Verified 2019.3 metadata has a larger unused tail; URP keeps these two matrices at bytes 0 and 64.
                    var matrices = Items(buffer, "m_MatrixParams");
                    Require(Items(buffer, "m_VectorParams").Count == 0 && matrices.Count > 0
                        && matrices.Select(p => name(Number(p, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == matrices.Count
                        && matrices.All(p => (name(Number(p, "m_NameIndex")) == "unity_ObjectToWorld" && Number(p, "m_Index") == 0
                            || name(Number(p, "m_NameIndex")) == "unity_WorldToObject" && Number(p, "m_Index") == 64)
                            && Number(p, "m_ArraySize") == 0 && Number(p, "m_Type") == 0 && Number(p, "m_RowCount") == 4),
                        "Unsupported extended transform buffer metadata");
                }
                if (bufferName == "UnityPerCamera")
                {
                    Require(Number(buffer, "m_Size") == 144 && Items(buffer, "m_MatrixParams").Count == 0 && Items(buffer, "m_VectorParams").Count == 1, "Unsupported mono camera buffer metadata");
                    var camera = Items(buffer, "m_VectorParams")[0];
                    Require(name(Number(camera, "m_NameIndex")) == "_WorldSpaceCameraPos" && Number(camera, "m_Index") == 64 && Number(camera, "m_ArraySize") == 0 && Number(camera, "m_Type") == 0 && Number(camera, "m_Dim") == 3, "Unsupported mono camera parameter metadata");
                }
                foreach (var parameter in parameters)
                {
                    var parameterName = name(Number(parameter, "m_NameIndex"));
                    if (parameterName == "unity_WorldToObject") Require(bufferName == "UnityPerDraw" && (Number(buffer, "m_Size") == 160 || Number(buffer, "m_Size") == 176) && Number(parameter, "m_Index") == 64 && Number(parameter, "m_ArraySize") == 0 && Number(parameter, "m_Type") == 0 && Number(parameter, "m_RowCount") == 4, "Unsupported normal matrix metadata");
                    if (parameterName == "_WorldSpaceCameraPos") Require(bufferName == "UnityPerCamera", "Mono camera parameter is outside UnityPerCamera");
                    if (parameterName == "unity_StereoWorldSpaceCameraPos") Require(bufferName == "UnityStereoGlobals", "Stereo camera parameter is outside UnityStereoGlobals");
                }
            }
        }
    }
}
