using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Partial output must not hide a known-format error behind an earlier feature
    // rejection (for example, a dependency or unsupported lighting profile).
    internal static class ShaderInputValidation
    {
        // The dependency scope keeps the validated original read-only while trying
        // private candidates. A retry may have changed declarations or stage data,
        // so even a clone from the same template must match every source value.
        [ThreadStatic] private static ValidatedSource current;

        internal sealed class ValidatedSource : IDisposable
        {
            private readonly ValidatedSource previous;
            private readonly AssetTypeValueField source;
            private readonly string version;

            internal ValidatedSource(AssetTypeValueField source, string version)
            {
                this.source = source;
                this.version = version;
                previous = current;
                current = this;
            }

            public void Dispose() => current = previous;

            internal bool Matches(AssetTypeValueField candidate, string candidateVersion)
                => version == candidateVersion && SameTree(source, candidate);

            private static bool SameTree(AssetTypeValueField a, AssetTypeValueField b)
            {
                if (ReferenceEquals(a, b)) return true;
                if (a.TemplateField != b.TemplateField || a.IsDummy != b.IsDummy
                    || a.Children.Count != b.Children.Count || a.Value?.ValueType != b.Value?.ValueType) return false;
                if (a.Value?.AsObject is byte[] bytes)
                {
                    if (!(b.Value.AsObject is byte[] other) || !bytes.AsSpan().SequenceEqual(other)) return false;
                }
                else if (!Equals(a.Value?.AsObject, b.Value?.AsObject)) return false;
                for (int i = 0; i < a.Children.Count; i++)
                    if (!SameTree(a.Children[i], b.Children[i])) return false;
                return true;
            }
        }

        // Only a single legacy D3D11 table with no shader dependencies can be
        // held this way. Unknown schemas and mixed/player inputs retain their policy.
        internal static bool LargeStandaloneStage(AssetTypeValueField tree)
        {
            if (!ShaderSerializationSchema.TryRead(tree, out var schema) || schema.IsPlayer || schema.EntrySize != 8)
                return false;
            var platforms = Items(tree, "platforms");
            if (platforms.Count != 1 || Number(platforms[0]) != 4 || Items(tree, "m_Dependencies").Count != 0)
                return false;
            var form = Field(tree, "m_ParsedForm");
            if (Items(form, "m_Dependencies").Count != 0) return false;
            foreach (var sub in Items(form, "m_SubShaders"))
            foreach (var pass in Items(sub, "m_Passes"))
            {
                if (Items(Field(pass, "progVertex"), "m_SubPrograms").Count > UnityProgramTable.MaximumInputProgramCount
                    || Items(Field(pass, "progFragment"), "m_SubPrograms").Count > UnityProgramTable.MaximumInputProgramCount)
                    return true;
            }
            return false;
        }

        internal static void ValidateKnownLayout(AssetTypeValueField tree, string version, ShaderProgramLayout decodedLayout = null,
            bool preserveOnly = false)
        {
            if (decodedLayout == null && !preserveOnly && current != null && current.Matches(tree, version))
            {
                Core.ConversionMeasurements.Add("conversion.shader-layout.validation-hits");
                return;
            }
            ShaderSerializationSchema schema;
            try { schema = ShaderSerializationSchema.Read(tree); }
            catch (UnsupportedShaderException) { return; }
            if (schema.IsPlayer)
            {
                InspectSupportedParts(() => Unity2021ShaderSchema.Inspect(tree, validatePartial: true));
                return;
            }
            int entrySize = schema.EntrySize;
            var subshaders = Items(Field(tree, "m_ParsedForm"), "m_SubShaders");
            RequireLimit(subshaders.Count <= 16, "Invalid subshader count");
            // Recognized storage can retain fallback-only or programless pass metadata.
            // An empty table is canonical only when it has no stored stage records;
            // this validates absence, without supplying an executable or pass semantics.
            var layout = decodedLayout;
            if (layout == null)
            {
                bool allowEmpty = HasNoStoredStageRecords(tree, entrySize);
                if (preserveOnly) layout = ShaderProgramLayout.Read(tree, entrySize, version, preserveOnly: true);
                else InspectSupportedParts(() => layout = ShaderProgramLayout.Read(tree, entrySize, version, allowEmpty: allowEmpty));
            }
            if (layout == null) return; // Unknown platform/segment layout is not a malformed known layout.
            var programs = layout.TargetProgramViews;

            var envelopes = new UnityProgram[programs.Count];
            for (var index = 0; index < programs.Count; index++)
            {
                var slot = index;
                InspectSupportedParts(() =>
                {
                    var envelope = UnityProgram.ParseView(programs[slot]);
                    RequireValid(LegacyUnlitRule.HasCompatibleEnvelope(schema, envelope.Version), "Subprogram envelope version does not match the Unity class schema");
                    RequirePreserved(envelope.Encode().AsSpan().SequenceEqual(programs[slot].Span), "Subprogram envelope cannot round-trip exactly");
                    envelopes[slot] = envelope;
                    var validation = ShaderConversion.Core.D3D11ProgramValidator.Validate(envelope.Dxbc);
                    if (validation.Success || validation.RejectionKind == ShaderConversion.Core.ProgramRejectionKind.Unsupported)
                        envelope.RequireMetadataModel();
                    RequireProgram(validation.RejectionKind, "DXBC: " + string.Join("; ", validation.Diagnostics));
                });
            }

            int remainingRecords = UnityProgramTable.MaximumPreservedProgramCount;
            var used = new HashSet<long>();
            foreach (var subshader in subshaders)
            {
                var passes = Items(subshader, "m_Passes");
                RequireLimit(passes.Count <= 64, "Invalid shader pass count");
                foreach (var pass in passes)
                {
                    var names = new Dictionary<long, string>();
                    var values = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var pair in Items(pass, "m_NameIndices"))
                    {
                        var index = Number(pair, "second");
                        var value = Text(pair, "first");
                        RequireValid(index >= 0 && index <= int.MaxValue && !names.ContainsKey(index) && values.Add(value), "Invalid shader name indices");
                        names.Add(index, value);
                    }
                    string Name(long index)
                    {
                        if (!names.TryGetValue(index, out var name))
                            throw new ShaderValidationException("Missing shader name index " + index);
                        return name;
                    }
                    foreach (var stage in entrySize == 8
                        ? new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain" }
                        : new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" })
                    {
                        var records = Items(Field(pass, stage), "m_SubPrograms");
                        if (preserveOnly)
                        {
                            remainingRecords -= records.Count;
                            RequireLimit(remainingRecords >= 0, "Preserved shader variant limit exceeded");
                        }
                        else RequireLimit(records.Count <= UnityProgramTable.MaximumInputProgramCount, "Stage variant limit exceeded");
                        foreach (var record in records)
                        {
                            var index = Number(record, "m_BlobIndex");
                            bool target = layout.IsTarget(record);
                            if (target)
                            {
                                RequireValid(index >= 0 && index < programs.Count, "Invalid subprogram blob index");
                                used.Add(index);
                            }
                            var global = Items(record, entrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(Number).ToArray();
                            var local = entrySize == 8 ? new long[0] : Items(record, "m_LocalKeywordIndices").Select(Number).ToArray();
                            RequireLimit(global.Length + local.Length <= 256, "Shader variant exceeds the 256-keyword limit");
                            var keywords = global.Concat(local).Select(Name).ToArray();
                            RequireValid(keywords.All(k => k.Length > 0) && keywords.Distinct(StringComparer.Ordinal).Count() == keywords.Length, "Duplicate or empty shader variant keyword");
                            if (!target) continue; // Foreign buffer/resource layouts are not D3D11 binding metadata.
                            if (LegacyMetaPassProfile.IsMeta(pass, version)) LegacyMetaPassProfile.ValidateControlBounds(record, Name);
                            ValidateMetadata(record, Name);
                            var envelope = envelopes[(int)index];
                            if (envelope == null) continue;
                            RequireValid(envelope.ProgramType == Number(record, "m_GpuProgramType")
                                && envelope.Keywords.SequenceEqual(global.Select(Name))
                                && envelope.LocalKeywords.SequenceEqual(local.Select(Name)), "Program metadata/envelope mismatch");
                            InspectSupportedParts(() => UnityBindings.Validate(envelope, record, Name));
                        }
                    }
                }
            }
            RequireValid(used.Count == programs.Count, "Unreferenced or invalid original program indices");
        }

        internal static bool HasNoStoredStageRecords(AssetTypeValueField tree, int entrySize)
        {
            var stages = entrySize == 8
                ? new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain" }
                : new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" };
            return Items(Field(tree, "m_ParsedForm"), "m_SubShaders").SelectMany(s => Items(s, "m_Passes"))
                .All(pass => stages.All(stage => Items(Field(pass, stage), "m_SubPrograms").Count == 0));
        }

        private static void ValidateMetadata(AssetTypeValueField record, Func<long, string> name)
        {
            var buffers = Items(record, "m_ConstantBuffers");
            RequireValid(buffers.Select(b => name(Number(b, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == buffers.Count, "Duplicate Unity binding metadata name");
            foreach (var buffer in buffers)
            {
                var size = Number(buffer, "m_Size");
                RequireValid(size > 0 && size % 16 == 0, "Invalid constant-buffer layout: " + name(Number(buffer, "m_NameIndex")));
                RequireLimit(size <= 65536, "Invalid constant-buffer layout: " + name(Number(buffer, "m_NameIndex")));
                InspectSupportedParts(() => UnityConstantBufferStructures.Validate(buffer, name));
                foreach (var kind in new[] { "m_VectorParams", "m_MatrixParams" })
                foreach (var field in Items(buffer, kind))
                {
                    name(Number(field, "m_NameIndex"));
                    var offset = Number(field, "m_Index");
                    var count = Number(field, "m_ArraySize");
                    RequireValid(offset >= 0 && count >= 0 && offset < size, "Invalid constant-buffer parameter range");
                    RequireLimit(count <= 4096, "Constant-buffer parameter array exceeds the supported size");
                    var dimension = Number(field, kind == "m_VectorParams" ? "m_Dim" : "m_RowCount");
                    // Unknown numeric or matrix layouts remain feature rejections. Do
                    // not infer an element width from a layout that is not understood.
                    if (Number(field, "m_Type") > 1 || dimension < 1 || dimension > 4) continue;
                    var width = kind == "m_MatrixParams" ? 16 * dimension : count > 0 ? 16 : 4 * dimension;
                    RequireValid(offset + Math.Max(1, count) * width <= size, "Constant-buffer parameter exceeds its layout");
                }
            }
            foreach (var binding in Items(record, "m_ConstantBufferBindings"))
            {
                name(Number(binding, "m_NameIndex"));
                var slot = Number(binding, "m_Index");
                RequireValid(slot >= 0 && slot < 15, "Invalid constant-buffer slot");
            }
            foreach (var texture in Items(record, "m_TextureParams"))
            {
                name(Number(texture, "m_NameIndex"));
                var slot = Number(texture, "m_Index"); var sampler = Number(texture, "m_SamplerIndex");
                RequireValid(slot >= 0 && slot < 128 && sampler >= -1 && sampler < 16, "Invalid material texture or sampler slot");
            }
            foreach (var sampler in Items(record, "m_Samplers"))
                RequireValid(Number(sampler, "bindPoint") >= 0 && Number(sampler, "bindPoint") < 16, "Unsupported inline sampler descriptor or slot");
        }

        internal static void ValidateMetaControlBounds(AssetTypeValueField tree, string version)
        {
            if (version != "2018.1.6f1") return;
            foreach (var pass in Items(Field(tree, "m_ParsedForm"), "m_SubShaders").SelectMany(s => Items(s, "m_Passes")))
            {
                if (!LegacyMetaPassProfile.IsMeta(pass, version)) continue;
                var pairs = Items(pass, "m_NameIndices");
                RequireValid(pairs.Select(p => Number(p, "second")).Distinct().Count() == pairs.Count, "Duplicate Meta name index");
                var names = pairs.ToDictionary(p => Number(p, "second"), p => Text(p, "first"));
                string Name(long index) { RequireValid(names.TryGetValue(index, out var name), "Missing Meta name index"); return name; }
                foreach (var stage in new[] { "progVertex", "progFragment" })
                foreach (var record in Items(Field(pass, stage), "m_SubPrograms").Where(r => Number(r, "m_GpuProgramType") == 15 || Number(r, "m_GpuProgramType") == 17))
                    LegacyMetaPassProfile.ValidateControlBounds(record, Name);
            }
        }

        private static void InspectSupportedParts(Action inspect)
        {
            try { inspect(); }
            catch (UnsupportedShaderException) { }
        }
    }
}
