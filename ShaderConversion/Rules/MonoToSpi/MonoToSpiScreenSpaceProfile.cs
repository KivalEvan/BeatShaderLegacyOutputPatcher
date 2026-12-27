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
    internal static class MonoToSpiScreenSpaceProfile
    {
        private const string Spi = "STEREO_INSTANCING_ON", Compatibility = "ASSET_PIPELINE_COMPATIBILITY";
        private static readonly string[] PropertyNames = { "_Color", "_CustomColors", "_Glow", "_Sparkle", "_Scale", "_Bias", "_Keyword0", "_Keyword1", "_Keyword14", "_RgbSpeed", "_Float2", "_BackgroundTexture", "_BackgroundSpeed", "_DistortionTexture", "_DisplacementIntensity", "_DisplaceSpeed", "_TopTexture", "_SparkleTexture", "_FresnelTexture", "_FresnelSpeed", "_Power2", "_Scale2", "_Float4" };
        private static readonly int[] PropertyTypes = { 0, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 4, 1, 4, 3, 1, 4, 4, 4, 1, 2, 2, 2 };
        private static readonly string[][] PropertyAttributes = { new string[] { "Header(Color  Glow  Settings)" }, new string[] { "Toggle" }, new string[] {  }, new string[] { "Header(_)" }, new string[] {  }, new string[] {  }, new string[] { "Header(_)", "Header(RGB Settings)", "Header(NOTE Rgb type True means that the rgb will be a shift while False means a gradient)", "Toggle(_KEYWORD0_ON)" }, new string[] { "Toggle(_KEYWORD1_ON)" }, new string[] { "Toggle(_KEYWORD14_ON)" }, new string[] {  }, new string[] {  }, new string[] { "Header(_)", "Header(Texture Settings)", "Header(Honestly just throw enough space textures at it until it looks good)" }, new string[] {  }, new string[] {  }, new string[] {  }, new string[] {  }, new string[] {  }, new string[] {  }, new string[] { "Header(_)", "Header(Fresnel Settings)" }, new string[] {  }, new string[] {  }, new string[] {  }, new string[] {  } };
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
            Require(version == "2019.3.15f1" && LegacyUnlitRule.EntrySize(tree) == 12
                && Field(tree, "m_ShaderIsBaked").AsBool && Items(tree, "platforms").Select(Number).SequenceEqual(new[] { 4L })
                && Items(tree, "m_Dependencies").Count == 0 && ShaderSerializationSchema.NonModifiableTextures(tree).Count == 0,
                "Unqualified screen-space original source/backend/dependencies");
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 1 && Number(subs[0], "m_LOD") == 100
                && Items(form, "m_Dependencies").Count == 0 && Text(form, "m_FallbackName") == "",
                "Screen-space requires its complete original single-pass owner");
            RequireTags(Field(subs[0], "m_Tags"), new[] { "QUEUE", "Geometry", "RenderType", "Opaque" });
            var properties = Items(Field(form, "m_PropInfo"), "m_Props"); ShaderMaterialProperties.Read(properties, version);
            Require(properties.Count == PropertyNames.Length, "Unqualified screen-space complete material cohort");
            for (int i = 0; i < properties.Count; i++) Require(Text(properties[i], "m_Name") == PropertyNames[i]
                && Number(properties[i], "m_Type") == PropertyTypes[i] && Number(properties[i], "m_Flags") == 0
                && Items(properties[i], "m_Attributes").Select(a => a.AsString).SequenceEqual(PropertyAttributes[i])
                && Number(Field(properties[i], "m_DefTexture"), "m_TexDim") == (PropertyTypes[i] == 4 ? 2 : 1),
                "Unqualified screen-space original property: " + PropertyNames[i]);
            RequirePass(Items(subs[0], "m_Passes").Single());
        }

        private static void RequireTags(AssetTypeValueField tags, string[] expected)
            => Require(Items(tags, "tags").SelectMany(t => new[] { Text(t, "first"), Text(t, "second") }).SequenceEqual(expected),
                "Unqualified screen-space ordered tags");

        private static void Value(AssetTypeValueField field, float value, string name = "<noninit>")
            => Require(Field(field, "val").AsFloat == value && Text(field, "name") == name, "Unqualified screen-space state: " + field.FieldName);

        private static void RequirePass(AssetTypeValueField pass)
        {
            Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 && Text(pass, "m_Name") == ""
                && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified screen-space pass/capability flags");
            RequireTags(Field(pass, "m_Tags"), new string[0]); var state = Field(pass, "m_State");
            Require(Text(state, "m_Name") == "Unlit" && !Field(state, "lighting").AsBool && !Field(state, "rtSeparateBlend").AsBool
                && Number(state, "m_LOD") == 100 && Number(state, "fogMode") == -1, "Unqualified screen-space original state selection");
            RequireTags(Field(state, "m_Tags"), new[] { "LIGHTMODE", "FORWARDBASE", "QUEUE", "Geometry", "RenderType", "Opaque" });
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
            var fog = Field(state, "fogColor"); Require(Text(fog, "name") == "unity_FogColor", "Unqualified screen-space fog binding");
            foreach (string component in new[] { "x", "y", "z", "w" }) Value(Field(fog, component), 0);
        }

        private static MonoToSpiScreenSpacePlan Plan(AssetTypeValueField record, bool vertex, Func<long, string> name)
        {
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Unqualified screen-space loose/structured inputs");
            var expected = Groups(vertex); var actual = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(actual.Count == expected.Length && bindings.Count == expected.Length, "Unqualified screen-space complete native groups");
            for (int i = 0; i < expected.Length; i++)
            {
                var group = actual[i]; var spec = expected[i];
                Require(name(Number(group, "m_NameIndex")) == spec.Name && Number(group, "m_Size") == spec.Bytes
                    && Number(bindings[i], "m_NameIndex") == Number(group, "m_NameIndex") && Number(bindings[i], "m_Index") == i
                    && Items(group, "m_StructParams").Count == 0, "Unqualified screen-space ordered native binding: " + spec.Name);
                Fields(group, spec.Vectors, false, name); Fields(group, spec.Matrices, true, name);
            }
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == (vertex ? 27 : 0) && pairs.Count == (vertex ? 3 : 0)
                && pairs.Select((p, i) => Number(p, "source") == new[] { 0,4,1 }[i] && Number(p, "target") == new[] { 0,5,1 }[i]).All(b => b),
                "Unqualified screen-space preserved mesh channels");
            var textures = Items(record, "m_TextureParams"); Require(textures.Count == (vertex ? 0 : 4), "Unqualified screen-space original resource count");
            for (int i = 0; i < textures.Count; i++) Require(name(Number(textures[i], "m_NameIndex")) == new[] { "_FresnelTexture", "_TopTexture", "_DistortionTexture", "_BackgroundTexture" }[i]
                && Number(textures[i], "m_Index") == i && Number(textures[i], "m_SamplerIndex") == new[] { 0,1,3,2 }[i] && Number(textures[i], "m_Dim") == 2
                && !Field(textures[i], "m_MultiSampled").AsBool, "Unqualified screen-space authored Texture2D/sampler correspondence");
            int[][] masks = vertex ? new[] { new[] { 0,0,0,0,0,1,0,0,0 }, new[] { 15,15,15,15,7,7,7,0,0,0,0 },
                new[] { 0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,15,15,15,15,0,0 } }
                : new[] { new[] { 0,0,3,11,15,1,3,3,3,3,3,3,15,0 }, new[] { 2,0,0,0,7,0,0,0,0 } };
            return new MonoToSpiScreenSpacePlan(vertex ? 1 : 0, masks.Select((mask, slot) => new ConstantBufferSlot(slot, mask.Length, mask)));
        }

        private static void Fields(AssetTypeValueField group, FieldSpec[] expected, bool matrices, Func<long, string> name)
        {
            var fields = Items(group, matrices ? "m_MatrixParams" : "m_VectorParams"); Require(fields.Count == expected.Length, "Unqualified screen-space field count");
            for (int i = 0; i < fields.Count; i++) Require(name(Number(fields[i], "m_NameIndex")) == expected[i].Name
                && Number(fields[i], "m_Index") == expected[i].Offset && Number(fields[i], "m_Type") == 0
                && Number(fields[i], "m_ArraySize") == expected[i].Array && Number(fields[i], matrices ? "m_RowCount" : "m_Dim") == expected[i].Dimension,
                "Unqualified screen-space Float32 field: " + expected[i].Name);
        }

        private static void RewriteVertexMetadata(AssetTypeValueField record, MonoToSpiScreenSpacePlan plan, Func<string, long> index)
        {
            var frame = Items(record, "m_ConstantBuffers")[2]; var binding = Items(record, "m_ConstantBufferBindings")[2];
            SetNumber(Field(frame, "m_NameIndex"), index("UnityStereoViewBuffer")); SetNumber(Field(frame, "m_Size"), 1056);
            SetNumber(Field(binding, "m_NameIndex"), Number(frame, "m_NameIndex")); var matrix = Items(frame, "m_MatrixParams").Single();
            SetNumber(Field(matrix, "m_NameIndex"), index("unity_StereoMatrixVP")); SetNumber(Field(matrix, "m_Index"), 512); SetNumber(Field(matrix, "m_ArraySize"), 2);
        }

        private static void AddCameraMetadata(AssetTypeValueField record, Func<string, long> index)
        {
            var group = Items(record, "m_ConstantBuffers")[1].Clone(); var camera = Items(group, "m_VectorParams")[1];
            SetNumber(Field(camera, "m_NameIndex"), index("unity_StereoWorldSpaceCameraPos")); SetNumber(Field(camera, "m_Index"), 1024); SetNumber(Field(camera, "m_ArraySize"), 2);
            ReplaceArray(Array(Field(group, "m_VectorParams")), new List<AssetTypeValueField> { camera });
            SetNumber(Field(group, "m_NameIndex"), index("UnityStereoViewBuffer")); SetNumber(Field(group, "m_Size"), 1056);
            var binding = Items(record, "m_ConstantBufferBindings")[1].Clone(); SetNumber(Field(binding, "m_NameIndex"), Number(group, "m_NameIndex")); SetNumber(Field(binding, "m_Index"), 2);
            ReplaceArray(Array(Field(record, "m_ConstantBuffers")), Items(record, "m_ConstantBuffers").Concat(new[] { group }).ToList());
            ReplaceArray(Array(Field(record, "m_ConstantBufferBindings")), Items(record, "m_ConstantBufferBindings").Concat(new[] { binding }).ToList());
        }

        private static byte[] AddCameraBinding(byte[] original, MonoToSpiScreenSpacePlan plan)
        {
            Require(plan.Stage == 0, "Screen-space camera binding requires original fragment plan");
            int cursor = 0; var groups = Groups(false);
            int Integer() { RequireValid(cursor <= original.Length - 4, "Truncated screen-space binding"); int n = BitConverter.ToInt32(original, cursor); cursor += 4; return n; }
            string Name()
            {
                int count = Integer(); RequireValid(count >= 0 && count <= original.Length - cursor, "Invalid screen-space binding string"); string name;
                try { name = new UTF8Encoding(false, true).GetString(original, cursor, count); }
                catch (DecoderFallbackException) { throw new ShaderValidationException("Invalid screen-space binding UTF-8"); }
                long end = ((long)cursor + count + 3) & ~3L; RequireValid(end <= original.Length, "Truncated screen-space binding padding"); cursor = (int)end; return name;
            }
            RequireValid(Integer() == 0 && Integer() == 0, "Unexpected screen-space fragment channels"); int groupAt = cursor;
            RequireValid(Integer() == 3, "Unexpected screen-space envelope group count");
            RequireValid(Name() == "" && Integer() == 0 && Integer() == 0 && Integer() == 0, "Unexpected screen-space empty envelope group");
            foreach (var group in groups)
            {
                RequireValid(Name() == group.Name && Integer() == group.Bytes && Integer() == group.Vectors.Length, "Unexpected screen-space envelope group");
                foreach (var field in group.Vectors) RequireValid(Name() == field.Name && Enumerable.Range(0, 6).Select(_ => Integer()).SequenceEqual(
                    new[] { 0, 1, field.Dimension, 0, field.Array, field.Offset }), "Unexpected screen-space envelope vector");
                RequireValid(Integer() == 0, "Unexpected screen-space envelope structures");
            }
            int bindingAt = cursor; RequireValid(Integer() == 6, "Unexpected screen-space envelope binding count");
            for (int i = 0; i < 4; i++) RequireValid(Name() == new[] { "_FresnelTexture", "_TopTexture", "_DistortionTexture", "_BackgroundTexture" }[i]
                && Integer() == 0 && Integer() == i && Integer() == new[] { 0,1,3,2 }[i] && Integer() == 4,
                "Unexpected screen-space envelope Texture2D/sampler binding");
            for (int i = 0; i < 2; i++) RequireValid(Name() == groups[i].Name && Integer() == 1 && Integer() == i && Integer() == 0,
                "Unexpected screen-space envelope constant-buffer binding");
            RequireValid(cursor == original.Length, "Unexpected screen-space trailing bindings");
            using (var stream = new MemoryStream()) using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                void Text(string value) { byte[] bytes = Encoding.UTF8.GetBytes(value); writer.Write(bytes.Length); writer.Write(bytes); while ((stream.Position & 3) != 0) writer.Write((byte)0); }
                writer.Write(original, 0, groupAt); writer.Write(4); writer.Write(original, groupAt + 4, bindingAt - groupAt - 4);
                Text("UnityStereoViewBuffer"); writer.Write(1056); writer.Write(1); Text("unity_StereoWorldSpaceCameraPos");
                foreach (int word in new[] { 0, 1, 3, 0, 2, 1024 }) writer.Write(word);
                writer.Write(0); writer.Write(7); writer.Write(original, bindingAt + 4, original.Length - bindingAt - 4);
                Text("UnityStereoViewBuffer"); writer.Write(1); writer.Write(2); writer.Write(0); return stream.ToArray();
            }
        }

        private sealed class Source
        {
            internal AssetTypeValueField Form, Subshader, Pass;
            internal Dictionary<long, string> Names;
            internal ShaderProgramLayout Layout;
            internal UnityProgram[] Programs;
            internal MonoToSpiScreenSpacePlan[] Plans;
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
            var layout = ShaderProgramLayout.Read(tree, 12, version); Require(!layout.IsMixed, "Screen-space requires complete original D3D11 source");
            var programs = layout.TargetPrograms.Select(UnityProgram.Parse).ToArray(); Require(programs.Length == 4, "Unqualified screen-space original program count");
            foreach (string stage in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                Require(!layout.TargetRecords(pass, stage).Any(), "Unsupported screen-space executable stage: " + stage);
            var names = new Dictionary<long, string>(); var entries = Items(pass, "m_NameIndices");
            foreach (var pair in entries)
            {
                long index = Number(pair, "second"); string name = Text(pair, "first");
                RequireValid(index >= 0 && index <= ushort.MaxValue && !names.ContainsKey(index) && !names.ContainsValue(name), "Invalid screen-space original name map");
                names.Add(index, name);
            }
            Require(entries.Select(e => Text(e, "first")).SequenceEqual(names.Values.OrderBy(n => n, StringComparer.Ordinal))
                && !names.Values.Intersect(new[] { Spi, Compatibility, "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "INSTANCING_ON",
                    "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON" }).Any(), "Screen-space requires canonical original static MONO names");
            string Name(long index) { RequireValid(names.TryGetValue(index, out var name), "Missing screen-space name index"); return name; }
            var plans = new MonoToSpiScreenSpacePlan[4];
            foreach (bool vertex in new[] { true, false })
            {
                var records = Items(Field(pass, vertex ? "progVertex" : "progFragment"), "m_SubPrograms");
                Require(records.Count == 2, "Screen-space requires both original local selector records");
                for (int i = 0; i < 2; i++)
                {
                    int index = (vertex ? 0 : 2) + i; var record = records[i]; var local = i == 0 ? new string[0] : new[] { "_CUSTOMCOLORS_ON" };
                    Require(Number(record, "m_BlobIndex") == index && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17)
                        && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == 227
                        && Items(record, "m_GlobalKeywordIndices").Count == 0
                        && Items(record, "m_LocalKeywordIndices").Select(k => Name(Number(k))).SequenceEqual(local),
                        "Unqualified screen-space original selector/model/tier/alias graph");
                    var envelope = programs[index]; RequireValid(envelope.Version == 201806140 && envelope.ProgramType == (vertex ? 15 : 17)
                        && envelope.Keywords.Length == 0 && envelope.LocalKeywords.SequenceEqual(local), "Screen-space metadata/envelope selector mismatch");
                    RequirePreserved(envelope.Encode().SequenceEqual(layout.TargetPrograms[index]), "Original screen-space envelope cannot round-trip");
                    RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings),
                        "Original screen-space metadata/envelope bindings disagree");
                    plans[index] = Plan(record, vertex, Name);
                }
            }
            for (int i = 0; i < 2; i++)
            {
                var proof = D3D11MonoToSpiRetargeter.ValidateScreenSpaceSource(programs[i].Dxbc, programs[i + 2].Dxbc, plans[i], plans[i + 2]);
                RequireProgram(proof.RejectionKind, "Screen-space original pair/source: " + string.Join("; ", proof.Diagnostics));
            }
            return new Source { Form = form, Subshader = sub, Pass = pass, Names = names, Layout = layout, Programs = programs, Plans = plans };
        }

        private static ShaderRewrite Prepare(Source source, bool addTags)
        {
            var original = source.Layout.TargetPrograms; var output = new List<byte[]>(original); var results = new StageConversionResult[4];
            for (int i = 0; i < 4; i++)
            {
                int partner = (i + 2) % 4; results[i] = D3D11MonoToSpiRetargeter.ConvertScreenSpace(source.Programs[i].Dxbc,
                    source.Programs[partner].Dxbc, source.Plans[i], source.Plans[partner]);
                RequireProgram(results[i].RejectionKind, "Screen-space DXBC: " + string.Join("; ", results[i].Diagnostics));
                Require(!results[i].Report.UsesFragmentDiscard && !results[i].Report.WritesFragmentDepth
                    && results[i].Report.StereoInstancing && results[i].Report.EyeInputRegister >= 0, "Unqualified screen-space added stage behavior");
            }
            for (int i = 0; i < 2; i++) RequirePreserved(results[i].Report.EyeOutputRegister == results[i + 2].Report.EyeInputRegister,
                "Screen-space paired eye carriers differ");
            var names = source.Names; var nameArray = Array(Field(source.Pass, "m_NameIndices"));
            string Name(long index) { RequireValid(names.TryGetValue(index, out var name), "Missing screen-space name index"); return name; }
            long Index(string name)
            {
                foreach (var pair in names) if (pair.Value == name) return pair.Key;
                long index = names.Keys.DefaultIfEmpty(-1).Max() + 1; RequireLimit(index <= ushort.MaxValue, "Screen-space name-index overflow");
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
                        edit.ParameterNames.Add("unity_MatrixVP", "unity_StereoMatrixVP"); edit.ParameterOffsets.Add("unity_MatrixVP", 512); edit.ParameterArraySizes.Add("unity_MatrixVP", 2);
                        envelope.Bindings = UnityBindings.Rewrite(envelope, old, Name, new[] { edit }, new HashSet<string>());
                        RewriteVertexMetadata(record, plan, Index);
                    }
                    else
                    {
                        envelope.Bindings = AddCameraBinding(envelope.Bindings, plan); AddCameraMetadata(record, Index);
                        RequirePreserved(!results[index].Program.SequenceEqual(envelope.Dxbc), "Screen-space fragment camera was not changed");
                    }
                    envelope.Dxbc = results[index].Program; envelope.Keywords = envelope.Keywords.Concat(new[] { Spi, Compatibility }).ToArray();
                    AppendKeywords(record, new[] { spi, marker }); SetNumber(Field(record, "m_ShaderRequirements"), 227 | 1L << 11 | (vertex ? 1L << 21 : 0));
                    RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings),
                        "Added screen-space metadata/envelope bindings disagree");
                    SetNumber(Field(record, "m_BlobIndex"), output.Count); output.Add(envelope.Encode()); records.Add(record);
                }
                ReplaceArray(array, records);
            }
            ReplaceArray(nameArray, nameArray.Children.OrderBy(n => Text(n, "first"), StringComparer.Ordinal).ToList());
            RequirePreserved(output.Count == 8 && output.Take(4).Select((bytes, i) => bytes.SequenceEqual(original[i])).All(equal => equal),
                "Screen-space original program prefix changed");
            if (addTags) AppendPair(Array(Field(Field(source.Subshader, "m_Tags"), "tags")), "RenderPipeline", "UniversalPipeline");
            source.Layout.Write(output);
            return new ShaderRewrite { OriginalPrograms = original, OutputPrograms = output,
                Report = new ShaderConversionReport(Text(source.Form, "m_Name"), 4, 8, new List<ConversionReport>().AsReadOnly(),
                    results.Select(r => r.Report).ToList().AsReadOnly(), new List<RuntimeBufferPlan>().AsReadOnly(), Requirements().ToList().AsReadOnly(), monoToSpi: null) };
        }

        private static void AppendKeywords(AssetTypeValueField record, long[] indices)
        {
            var array = Array(Field(record, "m_GlobalKeywordIndices")); Require(array.TemplateField.Children.Count == 2
                && array.TemplateField.Children[1].Type == "UInt16" && !array.TemplateField.Children[1].IsArray, "Unsupported screen-space keyword schema");
            var records = array.Children.ToList();
            foreach (long index in indices) records.Add(new AssetTypeValueField { TemplateField = array.TemplateField.Children[1],
                Value = new AssetTypeValue((ushort)index), Children = new List<AssetTypeValueField>() });
            ReplaceArray(array, records);
        }

        private static IEnumerable<ShaderRuntimeRequirement> Requirements()
        {
            yield return new ShaderRuntimeRequirement("ScreenSpaceOriginalSelection", "FORWARDBASE",
                "UNFULFILLED exact original2019.3.15f1 static single-pass selection, authored true instancing capability/false procedural capability, local empty/_CUSTOMCOLORS_ON pairs, material and opaque render state. Preserve all four original envelopes/records and append only SPI+compatibility stages. Actual original programs have no object-instance inputs or executable instancing selectors. Preserve every property, dependency/fallback and ordinary texture. No instancing expansion, scheduler, producer or runtime admission is supplied.", 0, 0);
            yield return new ShaderRuntimeRequirement("ScreenSpacePairedEyeProjection", "UnityStereoViewBuffer",
                "UNFULFILLED original full Draw176 ObjectToWorld0/WorldToObject64, Frame368 VP272 and Camera144 ProjectionParams80, with exact POSITION.w, world position, normalized normal, UV and screen-coordinate math. Added VS nativeStereo1056 VP[2]512 at slot2 has64-byte eye stride. Source ProjectionParams.x remains unchanged and requires correct original projection orientation for both eyes, clip/viewport/rasterizer agreement and same-eye VP/screen varying. No reconstructed projection scalar, viewport, matrices, defaults or delivery is supplied.", 0, 0);
            yield return new ShaderRuntimeRequirement("ScreenSpaceSameEyeCameraTime", "UnityStereoViewBuffer",
                "UNFULFILLED added PS nativeStereo1056 CameraPos[2]1024 at slot2 with16-byte eye stride, same-eye VP/camera/varying/layer/instance parity and D3D11 OPTIONS3. Only original camera.xyz operands move; added fragment DXBC is changed and is not material-only. Preserve full source Camera144 Time0/CameraPos64 and native Time.y clock/frame/pause/scale/lifetime, plus all screen.xy/screen.w division, centering, ordinary sample, distortion, animation, Fresnel and glow math. No camera/time reconstruction, provider, defaults, runtime delivery or admission is supplied.", 0, 0);
            foreach (bool vertex in new[] { true, false }) foreach (var group in Groups(vertex))
            {
                bool material = group.Name == "$Globals";
                var fields = group.Vectors.Select(f => new RuntimeNativeBufferMember(new RuntimeBufferParameter(f.Name, f.Offset, f.Dimension, arrayCount: f.Array),
                    material, material ? null : "UNFULFILLED exact original native producer and complete group"))
                    .Concat(group.Matrices.Select(f => new RuntimeNativeBufferMember(new RuntimeBufferParameter(f.Name, f.Offset, f.Dimension,
                        matrixRows: f.Dimension, arrayCount: f.Array), false, "UNFULFILLED exact original native draw matrix producer")));
                yield return new ShaderRuntimeRequirement("ScreenSpaceOriginalBuffer", group.Name,
                    "UNFULFILLED original complete group, including unread words/lanes/padding, exact authored/native ownership, material/renderer overrides and native precedence. Preserve all original vector dimensions, texture ST values, source properties and ordinary Texture2D resources, including Distortion t2/s3 and Background t3/s2. No replacement values, replicated material components, host producer or runtime admission is supplied.", 0, 0,
                    nativeBuffer: new RuntimeNativeBufferPlan(group.Name, group.Bytes, fields.ToArray()));
            }
        }

        private static GroupSpec[] Groups(bool vertex)
            => vertex ? new[]
            {
                new GroupSpec("UnityPerCamera", 144, new FieldSpec[] { new FieldSpec("_ProjectionParams", 80, 4, 0) }, new FieldSpec[] {  }),
                new GroupSpec("UnityPerDraw", 176, new FieldSpec[] {  }, new FieldSpec[] { new FieldSpec("unity_ObjectToWorld", 0, 4, 0), new FieldSpec("unity_WorldToObject", 64, 4, 0) }),
                new GroupSpec("UnityPerFrame", 368, new FieldSpec[] {  }, new FieldSpec[] { new FieldSpec("unity_MatrixVP", 272, 4, 0) }),
            } : new[]
            {
                new GroupSpec("$Globals", 224, new FieldSpec[] { new FieldSpec("_FresnelTexture_ST", 32, 4, 0), new FieldSpec("_FresnelSpeed", 48, 3, 0), new FieldSpec("_Float4", 60, 1, 0), new FieldSpec("_Scale2", 64, 1, 0), new FieldSpec("_Power2", 68, 1, 0), new FieldSpec("_Bias", 72, 1, 0), new FieldSpec("_Scale", 76, 1, 0), new FieldSpec("_Sparkle", 80, 1, 0), new FieldSpec("_TopTexture_ST", 96, 4, 0), new FieldSpec("_BackgroundTexture_ST", 112, 4, 0), new FieldSpec("_BackgroundSpeed", 128, 3, 0), new FieldSpec("_DisplaceSpeed", 144, 3, 0), new FieldSpec("_DistortionTexture_ST", 160, 4, 0), new FieldSpec("_DisplacementIntensity", 176, 1, 0), new FieldSpec("_Glow", 180, 1, 0), new FieldSpec("_Color", 192, 4, 0) }, new FieldSpec[] {  }),
                new GroupSpec("UnityPerCamera", 144, new FieldSpec[] { new FieldSpec("_Time", 0, 4, 0), new FieldSpec("_WorldSpaceCameraPos", 64, 3, 0) }, new FieldSpec[] {  }),
            };
    }
}
