using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion.Unity
{
    /// <summary>One deterministic private constant-buffer binding for an authenticated complete native layout.</summary>
    /// <remarks>The original Shader and program prefix remain unchanged. This aliases only appended private shadow
    /// records/envelopes; register, extent, typed fields and executable DXBC words do not change. A name is shared only
    /// by identical complete descriptors, including stage-specific declared-member subsets. No native delivery is inferred.</remarks>
    public sealed class PreviewRetainedMonoShadowBufferAlias
    {
        internal PreviewRetainedMonoShadowBufferAlias(RuntimeNativeBufferPlan layout, bool nativeBuiltIns = false)
        { SourceLayout = layout; BindingName = nativeBuiltIns ? layout.SourceBufferName : "_ShaderConversion_ShadowCB_" + layout.LayoutId; }
        /// <summary>Exact original semantic group, extent, typed members and layout identity.</summary>
        public RuntimeNativeBufferPlan SourceLayout { get; }
        /// <summary>Private name derived from the complete authenticated source layout identity.</summary>
        public string BindingName { get; }
        internal string Identity => SourceLayout.SourceBufferName + ":" + SourceLayout.ByteSize + ":" + SourceLayout.LayoutId + ":" + BindingName;
    }

    public sealed partial class PreviewMonoShaderContract
    {
        private static void RequireFreshRetainedShadowAliases(AssetTypeValueField source, IEnumerable<PreviewRetainedMonoShadowBufferAlias> aliases, bool nativeBuiltIns = false)
        {
            var names = new HashSet<string>(Items(Get(source, "m_ParsedForm"), "m_SubShaders")
                .SelectMany(subshader => Items(subshader, "m_Passes")).SelectMany(pass => Items(pass, "m_NameIndices"))
                .Select(pair => Get(pair, "first").AsString), StringComparer.Ordinal);
            if (nativeBuiltIns)
                Require(aliases.All(alias => names.Contains(alias.BindingName)), "An original native shadow buffer name is absent from the source Shader.");
            else Require(aliases.All(alias => !names.Contains(alias.BindingName)), "A deterministic private shadow buffer name already exists in the source Shader.");
        }

        internal static PreviewRetainedMonoShadowBufferAlias[] RetainedShadowBufferAliases(IEnumerable<OriginalSpsSourceBuffer> buffers, bool nativeBuiltIns = false)
            => buffers.Where(buffer => buffer.Layout.SourceBufferName != "$Globals" && buffer.Layout.SourceBufferName != "UnityPerMaterial"
                    && !buffer.Layout.Members.Any(member => member.IsMaterialProperty))
                .GroupBy(buffer => buffer.Layout.LayoutId, StringComparer.Ordinal)
                .Select(group => new PreviewRetainedMonoShadowBufferAlias(group.First().Layout, nativeBuiltIns))
                .OrderBy(alias => alias.BindingName, StringComparer.Ordinal).ToArray();

        internal static string[] RetainedShadowBindingNames(IEnumerable<PreviewRetainedMonoShadowBufferAlias> aliases,
            PreviewRetainedMonoShadowMetadata.Buffer merged)
        {
            var selected = aliases.Where(alias => alias.SourceLayout.SourceBufferName == merged.Name).ToArray();
            Require(selected.Length != 0 && selected.All(alias => alias.SourceLayout.ByteSize == merged.Bytes
                && alias.SourceLayout.Members.All(member => merged.Fields.Any(field => SameRetainedShadowField(field, member.Parameter)))),
                "Private shadow aliases disagree with the authenticated merged semantic bank: " + merged.Name + ".");
            return selected.Select(alias => alias.BindingName).Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        }

        // UnityBindings performs checked span edits in the original envelope. Metadata is renamed only after that
        // independent source/envelope agreement, and the renamed record/envelope pair is validated again without edits.
        private static PreviewRetainedMonoShadowBufferAlias[] AliasRetainedShadowBindings(AssetTypeValueField pass,
            AssetTypeValueField originalRecord, AssetTypeValueField privateRecord, UnityProgram envelope,
            IEnumerable<OriginalSpsSourceBuffer> buffers, bool nativeBuiltIns = false)
        {
            var aliases = RetainedShadowBufferAliases(buffers, nativeBuiltIns);
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            var bindings = typeof(ShaderConversionReport).Assembly.GetType("ShaderConversion.UnityBindings", true);
            var rewrite = bindings.GetMethod("Rewrite", ProofMembers);
            var editType = rewrite.GetParameters()[3].ParameterType.GetGenericArguments()[0];
            if (nativeBuiltIns)
            {
                var noNativeEdits = Array.CreateInstance(editType, 0);
                byte[] original = (byte[])InvokeProof(bindings, "Rewrite", envelope, originalRecord,
                    (Func<long, string>)(index => names[index]), noNativeEdits, new HashSet<string>(), null);
                byte[] nativeReplay = (byte[])InvokeProof(bindings, "Rewrite", envelope, privateRecord,
                    (Func<long, string>)(index => names[index]), noNativeEdits, new HashSet<string>(), null);
                Require(original.SequenceEqual(nativeReplay) && original.SequenceEqual(envelope.Bindings),
                    "Original native shadow metadata and binding envelope changed.");
                return aliases;
            }
            var edits = Array.CreateInstance(editType, aliases.Length);
            for (int at = 0; at < aliases.Length; at++)
            {
                var alias = aliases[at]; var edit = Activator.CreateInstance(editType, true);
                editType.GetField("SourceName", ProofMembers).SetValue(edit, alias.SourceLayout.SourceBufferName);
                editType.GetField("TargetName", ProofMembers).SetValue(edit, alias.BindingName);
                editType.GetField("TargetSize", ProofMembers).SetValue(edit, alias.SourceLayout.ByteSize);
                edits.SetValue(edit, at);
            }
            byte[] rewritten = (byte[])InvokeProof(bindings, "Rewrite", envelope, originalRecord,
                (Func<long, string>)(index => names[index]), edits, new HashSet<string>(), null);
            envelope.Bindings = rewritten;
            var field = Get(pass, "m_NameIndices"); var nameArray = field.TemplateField.IsArray ? field : Get(field, "Array");
            foreach (var alias in aliases)
            {
                long[] existing = names.Where(pair => pair.Value == alias.BindingName).Select(pair => pair.Key).ToArray();
                Require(existing.Length <= 1, "Private shadow alias is ambiguous in its native name map.");
                int nameIndex;
                if (existing.Length != 0) nameIndex = checked((int)existing[0]);
                else
                {
                    nameIndex = checked((int)names.Keys.Max() + 1);
                    var pair = nameArray.Children[0].Clone(); Get(pair, "first").AsString = alias.BindingName; Get(pair, "second").AsInt = nameIndex;
                    nameArray.Children.Add(pair); names.Add(nameIndex, alias.BindingName);
                }
                foreach (string bank in new[] { "m_ConstantBuffers", "m_ConstantBufferBindings" })
                {
                    var entry = Items(privateRecord, bank).Single(value => names[Number(value, "m_NameIndex")] == alias.SourceLayout.SourceBufferName);
                    Get(entry, "m_NameIndex").AsInt = nameIndex;
                }
            }
            nameArray.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(nameArray.Children.Count));
            var noEdits = Array.CreateInstance(editType, 0);
            byte[] replay = (byte[])InvokeProof(bindings, "Rewrite", envelope, privateRecord,
                (Func<long, string>)(index => names[index]), noEdits, new HashSet<string>(), null);
            Require(replay.SequenceEqual(rewritten), "Private shadow alias metadata and native envelope do not independently agree.");
            return aliases;
        }

        // The VS/PS private copy retains the entire converted prefix and every old metadata record. Its added MONO
        // records use the existing compatibility marker, independently of the retained stereo compatibility records.
        private static Action AppendRetainedShadowAliasPrograms(AssetTypeValueField original, AssetTypeValueField derived,
            PreviewRetainedMonoShadowMetadata metadata, ShaderConversionReport report, string version)
        {
            var schema = ReadSerializationSchema(original); bool legacy = UsesLegacyKeywordSchema(original);
            var layout = ShaderMetadataAccess.ReadLayout(original, schema.EntrySize, version, true, false);
            Require(!layout.IsMixed, "Private shadow aliases require the complete D3D11 program table.");
            var programs = layout.TargetPrograms.ToArray();
            Require(programs.Length == report.OutputProgramCount, "Private shadow aliases lost the complete converted program prefix.");
            var sourcePass = Items(Items(Get(original, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes")[metadata.Proof.PassIndex];
            var privatePass = Items(Items(Get(derived, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes")[metadata.Proof.PassIndex];
            var names = Items(sourcePass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            int marker = checked((int)names.Single(pair => pair.Value == SupportContract.Keyword).Key);
            var stages = new[] { metadata.Proof.Vertex, metadata.Proof.Pixel };
            RequireFreshRetainedShadowAliases(original, RetainedShadowBufferAliases(stages.SelectMany(stage => stage.Buffers)));
            var output = programs.Select(program => (byte[])program.Clone()).ToList();
            for (int at = 0; at < stages.Length; at++)
            {
                string stageName = at == 0 ? "progVertex" : "progFragment"; var stage = stages[at];
                var records = ShaderMetadataAccess.TargetRecords(layout, sourcePass, stageName);
                var record = records.Single(value => Number(value, "m_BlobIndex") == stage.OriginalProgramIndex);
                Require(PreviewCameraCaptureArtifact.Hash(record.WriteToByteArray(false)) == stage.RecordSha256
                    && PreviewCameraCaptureArtifact.Hash(programs[stage.OriginalProgramIndex]) == stage.EnvelopeSha256,
                    "Private shadow aliases lost an authenticated original MONO record or envelope.");
                var envelope = ReadTessellationEnvelope(programs[stage.OriginalProgramIndex], record, names, legacy, schema);
                var added = record.Clone(); Get(added, "m_BlobIndex").AsInt = output.Count;
                var keywordField = Get(added, legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices");
                var keys = keywordField.TemplateField.IsArray ? keywordField : Get(keywordField, "Array");
                var key = keys.Children.Count != 0 ? keys.Children[0].Clone() : ValueBuilder.DefaultValueFieldFromArrayTemplate(keys.TemplateField);
                key.AsInt = marker; keys.Children.Add(key);
                keys.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(keys.Children.Count));
                envelope.Keywords = stage.GlobalKeywords.Concat(new[] { SupportContract.Keyword }).ToArray();
                AliasRetainedShadowBindings(privatePass, record, added, envelope, stage.Buffers);
                Require(PreviewCameraCaptureArtifact.Hash(envelope.Dxbc) == stage.DxbcSha256,
                    "Private shadow aliases changed original executable DXBC.");
                output.Add(EncodeTessellationEnvelope(envelope));
                var field = Get(Get(privatePass, stageName), "m_SubPrograms"); var array = field.TemplateField.IsArray ? field : Get(field, "Array");
                array.Children.Add(added); array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(array.Children.Count));
            }
            var targetLayout = ShaderMetadataAccess.ReadLayout(derived, schema.EntrySize, version, true, false);
            ShaderMetadataAccess.WritePrograms(targetLayout, output.ToArray());
            return () =>
            {
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    var targetField = Get(Get(privatePass, stage), "m_SubPrograms"); var sourceField = Get(Get(sourcePass, stage), "m_SubPrograms");
                    var target = targetField.TemplateField.IsArray ? targetField : Get(targetField, "Array");
                    var source = sourceField.TemplateField.IsArray ? sourceField : Get(sourceField, "Array");
                    target.Children = source.Children; target.Value = source.Value;
                }
                var targetNames = Get(privatePass, "m_NameIndices"); var sourceNames = Get(sourcePass, "m_NameIndices");
                var targetArray = targetNames.TemplateField.IsArray ? targetNames : Get(targetNames, "Array");
                var sourceArray = sourceNames.TemplateField.IsArray ? sourceNames : Get(sourceNames, "Array");
                targetArray.Children = sourceArray.Children; targetArray.Value = sourceArray.Value;
                var restored = ShaderMetadataAccess.ReadLayout(derived, schema.EntrySize, version, true, false);
                ShaderMetadataAccess.WritePrograms(restored, programs);
            };
        }
    }
}
