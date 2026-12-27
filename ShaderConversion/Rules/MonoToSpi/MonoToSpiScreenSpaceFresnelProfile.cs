using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Qualify the complete original static owner before either added stage is emitted.
    internal static class MonoToSpiScreenSpaceFresnelProfile
    {
        private const string Spi = "STEREO_INSTANCING_ON", Compatibility = "ASSET_PIPELINE_COMPATIBILITY";
        private static readonly string[] PropertyNames = { "_BackgroundTexture", "_FresnelStrength", "_Color", "_CustomColors", "_GrayscaleTexture", "_Fresnel", "_Cutoff" };
        private static readonly int[] PropertyTypes = { 4, 2, 0, 2, 2, 2, 3 };
        private static readonly int[] PropertyFlags = { 0, 0, 0, 0, 0, 0, 1 };
        private static readonly string[][] PropertyAttributes = { new string[] {  }, new string[] {  }, new string[] {  }, new string[] { "MaterialToggle" }, new string[] { "MaterialToggle" }, new string[] { "MaterialToggle" }, new string[] {  } };
        private sealed class FieldSpec
        {
            internal FieldSpec(string name, int offset, int dimension, int array) { Name = name; Offset = offset; Dimension = dimension; Array = array; }
            internal string Name; internal int Offset, Dimension, Array;
        }
        private sealed class GroupSpec
        {
            internal GroupSpec(string name, int bytes, FieldSpec[] vectors, FieldSpec[] matrices)
            { Name = name; Bytes = bytes; Vectors = vectors; Matrices = matrices; }
            internal string Name; internal int Bytes; internal FieldSpec[] Vectors, Matrices;
        }

        internal static bool IsCandidate(AssetTypeValueField tree)
        {
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            return subs.Count == 1 && Items(subs[0], "m_Passes").Count == 1
                && Items(Field(form, "m_PropInfo"), "m_Props").Select(p => Text(p, "m_Name")).SequenceEqual(PropertyNames);
        }

        private static void RequireOwner(AssetTypeValueField tree, string version)
        {
            Require(version == "2019.3.2f1" && LegacyUnlitRule.EntrySize(tree) == 12
                && Field(tree, "m_ShaderIsBaked").AsBool && Items(tree, "platforms").Select(Number).SequenceEqual(new[] { 4L })
                && Items(tree, "m_Dependencies").Count == 2 && ShaderSerializationSchema.NonModifiableTextures(tree).Count == 0,
                "Unqualified screen-space Fresnel original source/backend/dependencies");
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 1 && Number(subs[0], "m_LOD") == 0
                && Items(form, "m_Dependencies").Count == 0 && Text(form, "m_FallbackName") == "Diffuse",
                "Screen-space Fresnel requires its complete original single-pass owner");
            RequireTags(Field(subs[0], "m_Tags"), new[] { "RenderType", "Opaque" });
            var properties = Items(Field(form, "m_PropInfo"), "m_Props"); ShaderMaterialProperties.Read(properties, version);
            Require(properties.Count == PropertyNames.Length, "Unqualified screen-space Fresnel complete material cohort");
            for (int i = 0; i < properties.Count; i++) Require(Text(properties[i], "m_Name") == PropertyNames[i]
                && Number(properties[i], "m_Type") == PropertyTypes[i] && Number(properties[i], "m_Flags") == PropertyFlags[i]
                && Items(properties[i], "m_Attributes").Select(a => a.AsString).SequenceEqual(PropertyAttributes[i])
                && Number(Field(properties[i], "m_DefTexture"), "m_TexDim") == (PropertyTypes[i] == 4 ? 2 : 1),
                "Unqualified screen-space Fresnel original property: " + PropertyNames[i]);
            var dependencies = Items(tree, "m_Dependencies");
            Require((Number(dependencies[0], "m_FileID") == 1 || Number(dependencies[0], "m_FileID") == 2)
                && Number(dependencies[0], "m_FileID") == Number(dependencies[1], "m_FileID")
                && Number(dependencies[0], "m_PathID") == 7 && Number(dependencies[1], "m_PathID") == 6,
                "Unqualified screen-space Fresnel ordered original dependency PPtrs");
            RequirePass(Items(subs[0], "m_Passes").Single());
        }

        private static void RequireTags(AssetTypeValueField tags, string[] expected)
            => Require(Items(tags, "tags").SelectMany(t => new[] { Text(t, "first"), Text(t, "second") }).SequenceEqual(expected),
                "Unqualified screen-space Fresnel ordered tags");

        private static void Value(AssetTypeValueField field, float value, string name = "<noninit>")
            => Require(Field(field, "val").AsFloat == value && Text(field, "name") == name, "Unqualified screen-space Fresnel state: " + field.FieldName);

        private static void RequirePass(AssetTypeValueField pass)
        {
            Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 && Text(pass, "m_Name") == ""
                && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified screen-space Fresnel pass/capability flags");
            RequireTags(Field(pass, "m_Tags"), new string[0]); var state = Field(pass, "m_State");
            Require(Text(state, "m_Name") == "FORWARD" && !Field(state, "lighting").AsBool && !Field(state, "rtSeparateBlend").AsBool
                && Number(state, "m_LOD") == 0 && Number(state, "fogMode") == -1, "Unqualified screen-space Fresnel original state selection");
            RequireTags(Field(state, "m_Tags"), new[] { "LIGHTMODE", "FORWARDBASE", "RenderType", "Opaque", "SHADOWSUPPORT", "true" });
            Value(Field(state, "zClip"), 1); Value(Field(state, "zTest"), 4); Value(Field(state, "zWrite"), 1);
            Value(Field(state, "culling"), 2);
            foreach (string field in new[] { "offsetFactor", "offsetUnits", "alphaToMask" }) Value(Field(state, field), 0);
            for (int i = 0; i < 8; i++)
            {
                var blend = Field(state, "rtBlend" + i);
                Value(Field(blend, "srcBlend"), 1); Value(Field(blend, "srcBlendAlpha"), 1);
                Value(Field(blend, "destBlend"), 0); Value(Field(blend, "destBlendAlpha"), 0);
                Value(Field(blend, "blendOp"), 0); Value(Field(blend, "blendOpAlpha"), 0); Value(Field(blend, "colMask"), 15);
            }
            foreach (string face in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
                foreach (string operation in new[] { "pass", "fail", "zFail", "comp" }) Value(Field(Field(state, face), operation), operation == "comp" ? 8 : 0);
            Value(Field(state, "stencilReadMask"), 255); Value(Field(state, "stencilWriteMask"), 255); Value(Field(state, "stencilRef"), 0);
            foreach (string field in new[] { "fogStart", "fogEnd", "fogDensity" }) Value(Field(state, field), 0, "unity_Fog" + field.Substring(3));
            var fog = Field(state, "fogColor"); Require(Text(fog, "name") == "unity_FogColor", "Unqualified screen-space Fresnel fog binding");
            foreach (string component in new[] { "x", "y", "z", "w" }) Value(Field(fog, component), 0);
        }

        private static MonoToSpiScreenSpaceFresnelPlan Plan(AssetTypeValueField record, bool vertex, Func<long, string> name)
        {
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Unqualified screen-space Fresnel loose/structured inputs");
            var expected = Groups(vertex); var actual = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(actual.Count == expected.Length && bindings.Count == expected.Length, "Unqualified screen-space Fresnel complete native groups");
            for (int i = 0; i < expected.Length; i++)
            {
                var group = actual[i]; var spec = expected[i];
                Require(name(Number(group, "m_NameIndex")) == spec.Name && Number(group, "m_Size") == spec.Bytes
                    && Number(bindings[i], "m_NameIndex") == Number(group, "m_NameIndex") && Number(bindings[i], "m_Index") == i
                    && Items(group, "m_StructParams").Count == 0, "Unqualified screen-space Fresnel ordered native binding: " + spec.Name);
                Fields(group, spec.Vectors, false, name); Fields(group, spec.Matrices, true, name);
            }
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == (vertex ? 3 : 0) && pairs.Count == (vertex ? 2 : 0)
                && pairs.Select((p, i) => Number(p, "source") == new[] { 0,1 }[i] && Number(p, "target") == new[] { 0,1 }[i]).All(b => b),
                "Unqualified screen-space Fresnel preserved mesh channels");
            var textures = Items(record, "m_TextureParams"); Require(textures.Count == (vertex ? 0 : 1), "Unqualified screen-space Fresnel original resource count");
            for (int i = 0; i < textures.Count; i++) Require(name(Number(textures[i], "m_NameIndex")) == new[] { "_BackgroundTexture" }[i]
                && Number(textures[i], "m_Index") == i && Number(textures[i], "m_SamplerIndex") == 0 && Number(textures[i], "m_Dim") == 2
                && !Field(textures[i], "m_MultiSampled").AsBool, "Unqualified screen-space Fresnel authored Texture2D/sampler correspondence");
            int[][] masks = vertex ? new[] { new[] { 0,0,0,0,0,1,0,0,0 }, new[] { 15,15,15,15,7,7,7,0,0,0,0 },
                new[] { 0,0,0,0,0,0,0,0,0,4,4,4,4,0,0,0,0,15,15,15,15,0,0 } }
                : new[] { new[] { 0,0,15 }, new[] { 0,0,0,0,7,0,0,0,0 }, new[] { 1,15,3 } };
            return new MonoToSpiScreenSpaceFresnelPlan(vertex ? 1 : 0, masks.Select((mask, slot) => new ConstantBufferSlot(slot, mask.Length, mask)));
        }

        private static void Fields(AssetTypeValueField group, FieldSpec[] expected, bool matrices, Func<long, string> name)
        {
            var fields = Items(group, matrices ? "m_MatrixParams" : "m_VectorParams"); Require(fields.Count == expected.Length, "Unqualified screen-space Fresnel field count");
            for (int i = 0; i < fields.Count; i++) Require(name(Number(fields[i], "m_NameIndex")) == expected[i].Name
                && Number(fields[i], "m_Index") == expected[i].Offset && Number(fields[i], "m_Type") == 0
                && Number(fields[i], "m_ArraySize") == expected[i].Array && Number(fields[i], matrices ? "m_RowCount" : "m_Dim") == expected[i].Dimension,
                "Unqualified screen-space Fresnel Float32 field: " + expected[i].Name);
        }

        private static void RewriteVertexMetadata(AssetTypeValueField record, MonoToSpiScreenSpaceFresnelPlan plan, Func<string, long> index)
        {
            var frame = Items(record, "m_ConstantBuffers")[2]; var binding = Items(record, "m_ConstantBufferBindings")[2];
            SetNumber(Field(frame, "m_NameIndex"), index("UnityStereoViewBuffer")); SetNumber(Field(frame, "m_Size"), 1056);
            SetNumber(Field(binding, "m_NameIndex"), Number(frame, "m_NameIndex"));
            foreach (var matrix in Items(frame, "m_MatrixParams"))
            {
                bool view = Number(matrix, "m_Index") == 144;
                SetNumber(Field(matrix, "m_NameIndex"), index(view ? "unity_StereoMatrixV" : "unity_StereoMatrixVP"));
                SetNumber(Field(matrix, "m_Index"), view ? 256 : 512); SetNumber(Field(matrix, "m_ArraySize"), 2);
            }
        }

        private static void AddCameraMetadata(AssetTypeValueField record, Func<string, long> index)
        {
            var group = Items(record, "m_ConstantBuffers")[1].Clone(); var camera = Items(group, "m_VectorParams")[0];
            SetNumber(Field(camera, "m_NameIndex"), index("unity_StereoWorldSpaceCameraPos")); SetNumber(Field(camera, "m_Index"), 1024); SetNumber(Field(camera, "m_ArraySize"), 2);
            ReplaceArray(Array(Field(group, "m_VectorParams")), new List<AssetTypeValueField> { camera });
            SetNumber(Field(group, "m_NameIndex"), index("UnityStereoViewBuffer")); SetNumber(Field(group, "m_Size"), 1056);
            var binding = Items(record, "m_ConstantBufferBindings")[1].Clone(); SetNumber(Field(binding, "m_NameIndex"), Number(group, "m_NameIndex")); SetNumber(Field(binding, "m_Index"), 3);
            ReplaceArray(Array(Field(record, "m_ConstantBuffers")), Items(record, "m_ConstantBuffers").Concat(new[] { group }).ToList());
            ReplaceArray(Array(Field(record, "m_ConstantBufferBindings")), Items(record, "m_ConstantBufferBindings").Concat(new[] { binding }).ToList());
        }

        private static byte[] AddCameraBinding(byte[] original, MonoToSpiScreenSpaceFresnelPlan plan)
        {
            Require(plan.Stage == 0, "Screen-space Fresnel camera binding requires original fragment plan");
            int cursor = 0; var groups = Groups(false);
            int Integer() { RequireValid(cursor <= original.Length - 4, "Truncated screen-space Fresnel binding"); int n = BitConverter.ToInt32(original, cursor); cursor += 4; return n; }
            string Name()
            {
                int count = Integer(); RequireValid(count >= 0 && count <= original.Length - cursor, "Invalid screen-space Fresnel binding string"); string name;
                try { name = new UTF8Encoding(false, true).GetString(original, cursor, count); }
                catch (DecoderFallbackException) { throw new ShaderValidationException("Invalid screen-space Fresnel binding UTF-8"); }
                long end = ((long)cursor + count + 3) & ~3L; RequireValid(end <= original.Length, "Truncated screen-space Fresnel binding padding"); cursor = (int)end; return name;
            }
            RequireValid(Integer() == 0 && Integer() == 0, "Unexpected screen-space Fresnel fragment channels"); int groupAt = cursor;
            RequireValid(Integer() == 4, "Unexpected screen-space Fresnel envelope group count");
            RequireValid(Name() == "" && Integer() == 0 && Integer() == 0 && Integer() == 0, "Unexpected screen-space Fresnel empty envelope group");
            foreach (var group in groups)
            {
                RequireValid(Name() == group.Name && Integer() == group.Bytes && Integer() == group.Vectors.Length, "Unexpected screen-space Fresnel envelope group");
                foreach (var field in group.Vectors) RequireValid(Name() == field.Name && Enumerable.Range(0, 6).Select(_ => Integer()).SequenceEqual(
                    new[] { 0, 1, field.Dimension, 0, field.Array, field.Offset }), "Unexpected screen-space Fresnel envelope vector");
                RequireValid(Integer() == 0, "Unexpected screen-space Fresnel envelope structures");
            }
            int bindingAt = cursor; RequireValid(Integer() == 4, "Unexpected screen-space Fresnel envelope binding count");
            for (int i = 0; i < 1; i++) RequireValid(Name() == new[] { "_BackgroundTexture" }[i]
                && Integer() == 0 && Integer() == i && Integer() == 0 && Integer() == 4,
                "Unexpected screen-space Fresnel envelope Texture2D/sampler binding");
            for (int i = 0; i < 3; i++) RequireValid(Name() == groups[i].Name && Integer() == 1 && Integer() == i && Integer() == 0,
                "Unexpected screen-space Fresnel envelope constant-buffer binding");
            RequireValid(cursor == original.Length, "Unexpected screen-space Fresnel trailing bindings");
            using (var stream = new MemoryStream()) using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                void Text(string value) { byte[] bytes = Encoding.UTF8.GetBytes(value); writer.Write(bytes.Length); writer.Write(bytes); while ((stream.Position & 3) != 0) writer.Write((byte)0); }
                writer.Write(original, 0, groupAt); writer.Write(5); writer.Write(original, groupAt + 4, bindingAt - groupAt - 4);
                Text("UnityStereoViewBuffer"); writer.Write(1056); writer.Write(1); Text("unity_StereoWorldSpaceCameraPos");
                foreach (int word in new[] { 0, 1, 3, 0, 2, 1024 }) writer.Write(word);
                writer.Write(0); writer.Write(5); writer.Write(original, bindingAt + 4, original.Length - bindingAt - 4);
                Text("UnityStereoViewBuffer"); writer.Write(1); writer.Write(3); writer.Write(0); return stream.ToArray();
            }
        }

        private sealed class Source
        {
            internal AssetTypeValueField Form, Subshader, Pass;
            internal Dictionary<long, string> Names;
            internal ShaderProgramLayout Layout;
            internal UnityProgram[] Programs;
            internal MonoToSpiScreenSpaceFresnelPlan[] Plans;
        }

        internal static ShaderRewrite Patch(AssetTypeValueField tree, string version, bool addTags)
        {
            var source = ReadSource(tree, version); ShaderDependencyRequirements.RequireStandalone(tree, version);
            return Prepare(source, addTags);
        }

        internal static ShaderRewrite PrepareIntrinsic(AssetTypeValueField tree, string version, bool addTags)
            => Prepare(ReadSource(tree, version), addTags);

        internal static ShaderRewrite PatchInUnadmittedGraph(AssetTypeValueField tree, string version, bool addTags,
            Experimental.OriginalDependencies.OriginalRequiredShaderGraphCoordinator.Context context)
        {
            var source = ReadSource(tree, version); context.Validate(tree, version); return Prepare(source, addTags);
        }

        private static Source ReadSource(AssetTypeValueField tree, string version)
        {
            ShaderInputValidation.ValidateKnownLayout(tree, version); RequireOwner(tree, version);
            var form = Field(tree, "m_ParsedForm"); var sub = Items(form, "m_SubShaders").Single(); var pass = Items(sub, "m_Passes").Single();
            var layout = ShaderProgramLayout.Read(tree, 12, version); Require(!layout.IsMixed, "Screen-space Fresnel requires complete original D3D11 source");
            var programs = layout.TargetPrograms.Select(UnityProgram.Parse).ToArray(); Require(programs.Length == 12, "Unqualified screen-space Fresnel original program count");
            foreach (string stage in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                Require(!layout.TargetRecords(pass, stage).Any(), "Unsupported screen-space Fresnel executable stage: " + stage);
            var names = new Dictionary<long, string>(); var entries = Items(pass, "m_NameIndices");
            foreach (var pair in entries)
            {
                long index = Number(pair, "second"); string name = Text(pair, "first");
                RequireValid(index >= 0 && index <= ushort.MaxValue && !names.ContainsKey(index) && !names.ContainsValue(name), "Invalid screen-space Fresnel original name map");
                names.Add(index, name);
            }
            Require(entries.Select(e => Text(e, "first")).SequenceEqual(names.Values.OrderBy(n => n, StringComparer.Ordinal))
                && !names.Values.Intersect(new[] { Spi, Compatibility, "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "INSTANCING_ON",
                    "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON" }).Any(), "Screen-space Fresnel requires canonical original static MONO names");
            string Name(long index) { RequireValid(names.TryGetValue(index, out var name), "Missing screen-space Fresnel name index"); return name; }
            var plans = new MonoToSpiScreenSpaceFresnelPlan[12];
            foreach (bool vertex in new[] { true, false })
            {
                var records = Items(Field(pass, vertex ? "progVertex" : "progFragment"), "m_SubPrograms");
                Require(records.Count == (vertex ? 8 : 4), "Screen-space Fresnel requires its complete original static selectors");
                for (int i = 0; i < records.Count; i++)
                {
                    int index = (vertex ? 0 : 8) + i; var record = records[i]; var global = Selectors(i);
                    Require(Number(record, "m_BlobIndex") == index && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17)
                        && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == 227
                        && Items(record, "m_GlobalKeywordIndices").Select(k => Name(Number(k))).SequenceEqual(global)
                        && Items(record, "m_LocalKeywordIndices").Count == 0,
                        "Unqualified screen-space Fresnel original selector/model/tier/alias graph");
                    var envelope = programs[index]; RequireValid(envelope.Version == 201806140 && envelope.ProgramType == (vertex ? 15 : 17)
                        && envelope.Keywords.SequenceEqual(global) && envelope.LocalKeywords.Length == 0, "Screen-space Fresnel metadata/envelope selector mismatch");
                    RequirePreserved(envelope.Encode().SequenceEqual(layout.TargetPrograms[index]), "Original screen-space Fresnel envelope cannot round-trip");
                    RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings),
                        "Original screen-space Fresnel metadata/envelope bindings disagree");
                    plans[index] = Plan(record, vertex, Name);
                }
            }
            for (int i = 0; i < 8; i++)
            {
                var proof = D3D11MonoToSpiRetargeter.ValidateScreenSpaceFresnelSource(programs[i].Dxbc, programs[8 + i % 4].Dxbc, plans[i], plans[8 + i % 4]);
                RequireProgram(proof.RejectionKind, "Screen-space Fresnel original pair/source: " + string.Join("; ", proof.Diagnostics));
            }
            return new Source { Form = form, Subshader = sub, Pass = pass, Names = names, Layout = layout, Programs = programs, Plans = plans };
        }

        private static ShaderRewrite Prepare(Source source, bool addTags)
        {
            var original = source.Layout.TargetPrograms; var output = new List<byte[]>(original); var results = new StageConversionResult[12];
            for (int i = 0; i < 12; i++)
            {
                int partner = i < 8 ? 8 + i % 4 : i - 8; results[i] = D3D11MonoToSpiRetargeter.ConvertScreenSpaceFresnel(source.Programs[i].Dxbc,
                    source.Programs[partner].Dxbc, source.Plans[i], source.Plans[partner]);
                RequireProgram(results[i].RejectionKind, "Screen-space Fresnel DXBC: " + string.Join("; ", results[i].Diagnostics));
                Require(!results[i].Report.UsesFragmentDiscard && !results[i].Report.WritesFragmentDepth
                    && results[i].Report.StereoInstancing && results[i].Report.EyeInputRegister >= 0, "Unqualified screen-space Fresnel added stage behavior");
            }
            for (int i = 0; i < 8; i++) RequirePreserved(results[i].Report.EyeOutputRegister == results[8 + i % 4].Report.EyeInputRegister,
                "Screen-space Fresnel paired eye carriers differ");
            var names = source.Names; var nameArray = Array(Field(source.Pass, "m_NameIndices"));
            string Name(long index) { RequireValid(names.TryGetValue(index, out var name), "Missing screen-space Fresnel name index"); return name; }
            long Index(string name)
            {
                foreach (var pair in names) if (pair.Value == name) return pair.Key;
                long index = names.Keys.DefaultIfEmpty(-1).Max() + 1; RequireLimit(index <= ushort.MaxValue, "Screen-space Fresnel name-index overflow");
                names.Add(index, name); AppendPair(nameArray, name, (int)index); return index;
            }
            long spi = Index(Spi), marker = Index(Compatibility);
            foreach (bool vertex in new[] { true, false })
            {
                var array = Array(Field(Field(source.Pass, vertex ? "progVertex" : "progFragment"), "m_SubPrograms")); var records = array.Children.ToList();
                foreach (var old in array.Children)
                {
                    int index = (int)Number(old, "m_BlobIndex"); var record = old.Clone(); var envelope = source.Programs[index].Clone(); var plan = source.Plans[index];
                    if (vertex)
                    {
                        var edit = new BufferBindingEdit { SourceName = "UnityPerFrame", TargetName = "UnityStereoViewBuffer", TargetSize = 1056 };
                        edit.ParameterNames.Add("unity_MatrixV", "unity_StereoMatrixV"); edit.ParameterOffsets.Add("unity_MatrixV", 256); edit.ParameterArraySizes.Add("unity_MatrixV", 2);
                        edit.ParameterNames.Add("unity_MatrixVP", "unity_StereoMatrixVP"); edit.ParameterOffsets.Add("unity_MatrixVP", 512); edit.ParameterArraySizes.Add("unity_MatrixVP", 2);
                        envelope.Bindings = UnityBindings.Rewrite(envelope, old, Name, new[] { edit }, new HashSet<string>());
                        RewriteVertexMetadata(record, plan, Index);
                    }
                    else
                    {
                        envelope.Bindings = AddCameraBinding(envelope.Bindings, plan); AddCameraMetadata(record, Index);
                        RequirePreserved(!results[index].Program.SequenceEqual(envelope.Dxbc), "Screen-space Fresnel fragment camera was not changed");
                    }
                    envelope.Dxbc = results[index].Program; envelope.Keywords = envelope.Keywords.Concat(new[] { Spi, Compatibility }).ToArray();
                    AppendKeywords(record, new[] { spi, marker }); SetNumber(Field(record, "m_ShaderRequirements"), 227 | 1L << 11 | (vertex ? 1L << 21 : 0));
                    RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings),
                        "Added screen-space Fresnel metadata/envelope bindings disagree");
                    SetNumber(Field(record, "m_BlobIndex"), output.Count); output.Add(envelope.Encode()); records.Add(record);
                }
                ReplaceArray(array, records);
            }
            ReplaceArray(nameArray, nameArray.Children.OrderBy(n => Text(n, "first"), StringComparer.Ordinal).ToList());
            RequirePreserved(output.Count == 24 && output.Take(12).Select((bytes, i) => bytes.SequenceEqual(original[i])).All(equal => equal),
                "Screen-space Fresnel original program prefix changed");
            if (addTags) AppendPair(Array(Field(Field(source.Subshader, "m_Tags"), "tags")), "RenderPipeline", "UniversalPipeline");
            source.Layout.Write(output);
            return new ShaderRewrite { OriginalPrograms = original, OutputPrograms = output,
                Report = new ShaderConversionReport(Text(source.Form, "m_Name"), 12, 24, new List<ConversionReport>().AsReadOnly(),
                    results.Select(r => r.Report).ToList().AsReadOnly(), new List<RuntimeBufferPlan>().AsReadOnly(), Requirements().ToList().AsReadOnly(), monoToSpi: null) };
        }

        private static void AppendKeywords(AssetTypeValueField record, long[] indices)
        {
            var array = Array(Field(record, "m_GlobalKeywordIndices")); Require(array.TemplateField.Children.Count == 2
                && array.TemplateField.Children[1].Type == "UInt16" && !array.TemplateField.Children[1].IsArray, "Unsupported screen-space Fresnel keyword schema");
            var records = array.Children.ToList();
            foreach (long index in indices) records.Add(new AssetTypeValueField { TemplateField = array.TemplateField.Children[1],
                Value = new AssetTypeValue((ushort)index), Children = new List<AssetTypeValueField>() });
            ReplaceArray(array, records);
        }

        private static string[] Selectors(int index)
        {
            var names = new List<string> { "DIRECTIONAL" };
            if ((index & 1) != 0) names.Add("LIGHTPROBE_SH");
            if ((index & 2) != 0) names.Add("SHADOWS_SCREEN");
            if ((index & 4) != 0) names.Add("VERTEXLIGHT_ON");
            return names.ToArray();
        }

        private static IEnumerable<ShaderRuntimeRequirement> Requirements()
        {
            yield return new ShaderRuntimeRequirement("ScreenSpaceFresnelOriginalSelection", "FORWARDBASE",
                "UNFULFILLED exact original2019.3.2f1 static single-pass selector graph, authored true instancing capability/false procedural capability, seven properties, opaque render state and original ordered dependencies. Preserve all twelve original envelopes/records, DIRECTIONAL/LIGHTPROBE_SH/SHADOWS_SCREEN and VS-only VERTEXLIGHT_ON selectors; append only SPI+compatibility pairs without a feature cross-product. Actual retained stages have no object-instance inputs or light/shadow resources. Preserve the two original dependency PPtrs with fileID1 or2 and pathID7/6 plus Diffuse fallback as source labels, never host identities. No executable instancing expansion, dependency/native provider, scheduler or admission is supplied.", 0, 0);
            yield return new ShaderRuntimeRequirement("ScreenSpaceFresnelPairedEyeProjection", "UnityStereoViewBuffer",
                "UNFULFILLED original full Draw176 ObjectToWorld0/WorldToObject64, Frame368 V144/VP272 and Camera144 ProjectionParams80 with exact POSITION.w, world position, normalized normal and screen-coordinate/V.z math. Added VS nativeStereo1056 V[2]256 and VP[2]512 at slot2 have64-byte eye strides. Source ProjectionParams.x remains unchanged and requires original projection orientation for both eyes, clip/viewport/rasterizer agreement, native same-eye V/VP and screen varying. No reconstructed orientation scalar, viewport or matrices, defaults or delivery is supplied.", 0, 0);
            yield return new ShaderRuntimeRequirement("ScreenSpaceFresnelSameEyeCamera", "UnityStereoViewBuffer",
                "UNFULFILLED added PS nativeStereo1056 CameraPos[2]1024 at slot3 with16-byte eye stride, same-eye V/VP/camera/varying/layer/instance parity and D3D11 OPTIONS3. Only original camera.xyz operands move; fragment DXBC is changed and is not material-only. Preserve full source Camera144 CameraPos64, complete original groups/padding, screen division and V.z scale, original ordinary Background t0/s0 Texture2D sampling, grayscale comparisons/MOVC, Fresnel and authored color math. No native values, camera reconstruction, provider, defaults, delivery or admission is supplied.", 0, 0);
            foreach (bool vertex in new[] { true, false }) foreach (var group in Groups(vertex))
            {
                bool material = group.Name == "$Globals" || group.Name == "Props";
                var fields = group.Vectors.Select(f => new RuntimeNativeBufferMember(new RuntimeBufferParameter(f.Name, f.Offset, f.Dimension, arrayCount: f.Array),
                    material, material ? null : "UNFULFILLED exact original native producer and complete group"))
                    .Concat(group.Matrices.Select(f => new RuntimeNativeBufferMember(new RuntimeBufferParameter(f.Name, f.Offset, f.Dimension,
                        matrixRows: f.Dimension, arrayCount: f.Array), false, "UNFULFILLED exact original native draw/view matrix producer")));
                yield return new ShaderRuntimeRequirement("ScreenSpaceFresnelOriginalBuffer", group.Name,
                    "UNFULFILLED original complete group including unread words/lanes/padding, exact authored/native ownership, texture ST/material/renderer overrides and native precedence. All original material, transform, normal, projection, screen/V.z, Fresnel and sample math remains unchanged except eye addressing. No replacement values, host producer or runtime admission is supplied.", 0, 0,
                    nativeBuffer: new RuntimeNativeBufferPlan(group.Name, group.Bytes, fields.ToArray()));
            }
        }

        private static GroupSpec[] Groups(bool vertex)
            => vertex ? new[]
            {
                new GroupSpec("UnityPerCamera", 144, new FieldSpec[] { new FieldSpec("_ProjectionParams", 80, 4, 0) }, new FieldSpec[] {  }),
                new GroupSpec("UnityPerDraw", 176, new FieldSpec[] {  }, new FieldSpec[] { new FieldSpec("unity_ObjectToWorld", 0, 4, 0), new FieldSpec("unity_WorldToObject", 64, 4, 0) }),
                new GroupSpec("UnityPerFrame", 368, new FieldSpec[] {  }, new FieldSpec[] { new FieldSpec("unity_MatrixV", 144, 4, 0), new FieldSpec("unity_MatrixVP", 272, 4, 0) }),
            } : new[]
            {
                new GroupSpec("$Globals", 48, new FieldSpec[] { new FieldSpec("_BackgroundTexture_ST", 32, 4, 0) }, new FieldSpec[] {  }),
                new GroupSpec("UnityPerCamera", 144, new FieldSpec[] { new FieldSpec("_WorldSpaceCameraPos", 64, 3, 0) }, new FieldSpec[] {  }),
                new GroupSpec("Props", 48, new FieldSpec[] { new FieldSpec("_FresnelStrength", 0, 1, 0), new FieldSpec("_Color", 16, 4, 0), new FieldSpec("_GrayscaleTexture", 32, 1, 0), new FieldSpec("_Fresnel", 36, 1, 0) }, new FieldSpec[] {  }),
            };
    }
}
