using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.Unity.UrpMaterialFallbackMetadata;

namespace ShaderConversion.Unity
{
    // A conservative declared-name superset, authenticated against every retained
    // envelope and compiled resource declaration. This is prepared once, never at draw time.
    internal sealed class FallbackShaderBindingInventory
    {
        private enum ResourceKind { Texture, ConstantBuffer, InlineSampler }
        private sealed class Binding
        {
            internal ResourceKind Kind;
            internal string Name;
            internal int Slot, Sampler = -1;
        }
        private sealed class Inventory
        {
            internal Binding[] Bindings;
            internal string[] Loose, Groups, Members;
        }
        private static readonly string[] Stages = { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" };
        internal readonly string SourcePayloadSha256, DerivedPayloadSha256, Failure;
        internal readonly IReadOnlyList<string> Names, PassTags, PropertyBlockNames;
        internal bool Complete => Failure == null;
        private FallbackShaderBindingInventory(string sourceHash, string derivedHash, string[] names, string[] tags,
            string[] propertyBlockNames, string failure)
        {
            SourcePayloadSha256 = sourceHash; DerivedPayloadSha256 = derivedHash; Failure = failure;
            Names = Array.AsReadOnly(names); PassTags = Array.AsReadOnly(tags);
            PropertyBlockNames = Array.AsReadOnly(propertyBlockNames);
        }
        internal FallbackShaderBindingInventory ForDerivative(string payloadHash)
            => new FallbackShaderBindingInventory(SourcePayloadSha256, payloadHash, Names.ToArray(), PassTags.ToArray(), PropertyBlockNames.ToArray(), Failure);

        internal static FallbackShaderBindingInventory Read(AssetTypeValueField tree, string version, bool bigEndian)
        {
            string hash = PreparedUrpMaterialFallbackBundle.Hash(tree.WriteToByteArray(bigEndian));
            try
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                var properties = new HashSet<string>(Properties(tree).Keys, StringComparer.Ordinal);
                var tags = new HashSet<string>(StringComparer.Ordinal);
                Need(ShaderSerializationSchema.TryRead(tree, out var schema), "Unsupported fallback Shader schema.");
                Need(Items(Field(tree, "platforms")).Select(Number).SequenceEqual(new long[] { 4 }), "Complete fallback inventory requires D3D11-only storage.");
                var layout = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, version);
                var entries = layout.TargetPrograms;
                Need(entries.Count > 0 && entries.Count <= 16384, "Fallback program inventory is empty or exceeds its bounded reader.");
                var passes = Items(Field(Field(tree, "m_ParsedForm"), "m_SubShaders")).SelectMany(sub => Items(Field(sub, "m_Passes"))).ToArray();
                Need(passes.Length != 0 && passes.All(pass => Integer(pass, "m_Type") == 0), "Fallback has a non-program or empty pass inventory.");
                foreach (var pass in passes) tags.Add(LightMode(pass));
                int variants = 0;
                if (schema.IsPlayer)
                {
                    var inspection = Unity2021ShaderSchema.Inspect(tree, false);
                    Need(entries.Count == inspection.Entries.Count && entries.Zip(inspection.Entries, (left, right) => left.SequenceEqual(right)).All(equal => equal), "Player/layout program tables disagree.");
                    Need(inspection.Variants.Count > 0 && inspection.Variants.Count == inspection.PlayerRecordCount
                        && inspection.Variants.Count == inspection.ParameterReferenceCount, "Player variant/parameter association is incomplete.");
                    foreach (var variant in inspection.Variants)
                    {
                        Need(variant.StageName == "progVertex" || variant.StageName == "progFragment", "Fallback retains another program stage.");
                        var pass = passes.Single(value => ReferenceEquals(Field(Field(value, variant.StageName), "m_CommonParameters"), variant.CommonParameters));
                        var inventory = PlayerBindings(inspection.Parameters[variant.ParameterIndex], variant.CommonParameters, NameIndices(pass));
                        Add(ShaderMetadataAccess.ParseProgram(entries[variant.ProgramIndex]), variant.StageName, inventory); variants++;
                    }
                }
                else
                {
                    var referenced = new HashSet<int>();
                    foreach (var pass in passes)
                    {
                        var indices = NameIndices(pass);
                        foreach (string stage in Stages)
                        {
                            var stageTree = pass[stage];
                            if (stageTree.IsDummy) continue;
                            var records = Items(Field(stageTree, "m_SubPrograms"));
                            Need(records.Count == 0 || stage == "progVertex" || stage == "progFragment", "Fallback retains another program stage.");
                            foreach (var record in records)
                            {
                                int index = checked((int)Integer(record, "m_BlobIndex"));
                                Need(index >= 0 && index < entries.Count, "Variant program index is outside its table.");
                                var program = ShaderMetadataAccess.ParseProgram(entries[index]); referenced.Add(index);
                                Need(program.ProgramType == Integer(record, "m_GpuProgramType"), "Variant GPU type/envelope mismatch.");
                                string[] Keywords(string field) => Items(Field(record, field)).Select(value => indices[Number(value)]).ToArray();
                                Need(program.Keywords.SequenceEqual(Keywords(schema.HasLocalKeywordArrays ? "m_GlobalKeywordIndices" : "m_KeywordIndices"))
                                    && program.LocalKeywords.SequenceEqual(schema.HasLocalKeywordArrays ? Keywords("m_LocalKeywordIndices") : Array.Empty<string>()), "Variant keyword/envelope association differs.");
                                Need(program.Bindings.SequenceEqual(UnityBindings.Rewrite(program, record, id => indices[id],
                                    Array.Empty<BufferBindingEdit>(), new HashSet<string>(StringComparer.Ordinal), null)), "Read-only binding authentication changed an envelope.");
                                Add(program, stage, EditorBindings(record, indices)); variants++;
                            }
                        }
                    }
                    Need(referenced.Count == entries.Count, "An envelope has no authenticated variant record.");
                }
                Need(variants > 0 && variants <= 32768 && names.Count != 0, "Fallback declared binding inventory is incomplete.");
                properties.UnionWith(names);
                return new FallbackShaderBindingInventory(hash, hash, names.OrderBy(name => name, StringComparer.Ordinal).ToArray(),
                    tags.OrderBy(tag => tag, StringComparer.Ordinal).ToArray(), properties.OrderBy(name => name, StringComparer.Ordinal).ToArray(), null);

                void Add(UnityProgram program, string stage, Inventory inventory)
                {
                    AuthenticateDeclarations(program, stage, inventory);
                    foreach (string name in inventory.Bindings.Select(binding => binding.Name).Concat(inventory.Loose).Concat(inventory.Groups))
                        if (name.Length != 0) names.Add(name);
                    properties.UnionWith(inventory.Members);
                }
            }
            catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException))
            {
                // An optional mixed admission must not weaken or disable the established whole-mapped route.
                return new FallbackShaderBindingInventory(hash, hash, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), error.Message);
            }
        }

        private static Inventory EditorBindings(AssetTypeValueField record, Dictionary<long, string> names)
        {
            Need(Items(Field(record, "m_VectorParams")).Count == 0 && Items(Field(record, "m_MatrixParams")).Count == 0,
                "Editor loose uniforms need an authenticated reader.");
            Need(Items(Field(record, "m_BufferParams")).Count == 0 && Items(Field(record, "m_UAVParams")).Count == 0,
                "Editor structured/UAV bindings need an authenticated reader.");
            string Name(AssetTypeValueField value) => names[Integer(value, "m_NameIndex")];
            var bindings = Items(Field(record, "m_ConstantBufferBindings")).Select(value => new Binding { Kind = ResourceKind.ConstantBuffer, Name = Name(value), Slot = Integer(value, "m_Index") })
                .Concat(Items(Field(record, "m_TextureParams")).Select(value => new Binding { Kind = ResourceKind.Texture, Name = Name(value), Slot = Integer(value, "m_Index"), Sampler = Integer(value, "m_SamplerIndex") }))
                .Concat(Items(Field(record, "m_Samplers")).Select(value => new Binding { Kind = ResourceKind.InlineSampler, Name = "", Slot = Integer(value, "bindPoint") })).ToArray();
            var buffers = Items(Field(record, "m_ConstantBuffers"));
            return Finish(bindings, Array.Empty<string>(), buffers.Select(Name).ToArray(), buffers.SelectMany(buffer => BufferMembers(buffer, Name)));
        }
        private static Inventory PlayerBindings(Unity2021Parameters parameters, AssetTypeValueField common, Dictionary<long, string> names)
        {
            Need(Items(Field(common, "m_BufferParams")).Count == 0 && Items(Field(common, "m_UAVParams")).Count == 0,
                "Player structured/UAV bindings need an authenticated reader.");
            string Name(AssetTypeValueField value) => names[Integer(value, "m_NameIndex")];
            var bindings = new List<Binding>();
            foreach (var binding in parameters.Bindings)
            {
                Need(binding.Kind == 0 || binding.Kind == 1 || binding.Kind == 4, "Unsupported player resource kind.");
                Need(binding.Kind == 4 ? binding.Name.Length == 0 : binding.Name.Length > 0, "Incomplete player resource name.");
                bindings.Add(new Binding { Kind = binding.Kind == 0 ? ResourceKind.Texture : binding.Kind == 1 ? ResourceKind.ConstantBuffer : ResourceKind.InlineSampler,
                    Name = binding.Name, Slot = binding.Slot, Sampler = binding.Kind == 0 ? binding.Extra : -1 });
            }
            bindings.AddRange(Items(Field(common, "m_ConstantBufferBindings")).Select(value => new Binding { Kind = ResourceKind.ConstantBuffer, Name = Name(value), Slot = Integer(value, "m_Index") }));
            bindings.AddRange(Items(Field(common, "m_TextureParams")).Select(value => new Binding { Kind = ResourceKind.Texture, Name = Name(value), Slot = Integer(value, "m_Index"), Sampler = Integer(value, "m_SamplerIndex") }));
            bindings.AddRange(Items(Field(common, "m_Samplers")).Select(value => new Binding { Kind = ResourceKind.InlineSampler, Name = "", Slot = Integer(value, "bindPoint") }));
            var groups = parameters.Groups.Where(group => group.Name.Length != 0).Select(group => group.Name).ToArray();
            Need(new HashSet<string>(groups, StringComparer.Ordinal).SetEquals(bindings.Where(binding => binding.Kind == ResourceKind.ConstantBuffer).Select(binding => binding.Name)), "Player parameter-group/binding closure differs.");
            Need(parameters.Groups.Where(group => group.Name == "").All(group => group.Structures.Count == 0), "Loose structures need an authenticated reader.");
            var loose = parameters.Groups.Where(group => group.Name == "").SelectMany(group => group.Parameters.Select(parameter => parameter.Name))
                .Concat(new[] { "m_VectorParams", "m_MatrixParams" }.SelectMany(field => Items(Field(common, field))).Select(Name)).Distinct(StringComparer.Ordinal).ToArray();
            var members = parameters.Groups.SelectMany(group => group.Parameters.Select(parameter => parameter.Name)
                .Concat(group.Structures.SelectMany(structure => new[] { structure.Name }.Concat(structure.Parameters.Select(parameter => parameter.Name)))))
                .Concat(Items(Field(common, "m_ConstantBuffers")).SelectMany(buffer => BufferMembers(buffer, Name)));
            return Finish(bindings.ToArray(), loose, groups, members);
        }
        private static IEnumerable<string> BufferMembers(AssetTypeValueField buffer, Func<AssetTypeValueField, string> name)
        {
            foreach (var value in Items(Field(buffer, "m_VectorParams")).Concat(Items(Field(buffer, "m_MatrixParams"))))
                yield return name(value);
            foreach (var structure in ShaderSerializationSchema.ConstantBufferStructures(buffer))
            {
                yield return name(structure);
                foreach (var value in Items(Field(structure, "m_VectorMembers")).Concat(Items(Field(structure, "m_MatrixMembers"))))
                    yield return name(value);
            }
        }
        private static Inventory Finish(Binding[] bindings, string[] loose, string[] groups, IEnumerable<string> members)
        {
            Need(bindings.GroupBy(binding => (binding.Kind, binding.Slot)).All(group => group.Count() == 1), "Resource slots are ambiguous.");
            return new Inventory { Bindings = bindings, Loose = loose, Groups = groups, Members = members.Distinct(StringComparer.Ordinal).ToArray() };
        }
        private static void AuthenticateDeclarations(UnityProgram program, string stage, Inventory inventory)
        {
            program.RequireMetadataModel();
            var compiled = CompiledShaderDeclaredResources.Read(program.Dxbc);
            Need(compiled.Stage == (stage == "progVertex" ? CompiledShaderStage.Vertex : CompiledShaderStage.Fragment),
                "Compiled stage differs from the retained stage.");
            foreach (var declaration in compiled.Resources)
                Need(inventory.Bindings.Any(binding => declaration.Kind == CompiledShaderResourceKind.Sampler
                    ? binding.Kind == ResourceKind.InlineSampler && binding.Slot == declaration.Register
                        || binding.Kind == ResourceKind.Texture && binding.Sampler == declaration.Register
                    : binding.Kind == (declaration.Kind == CompiledShaderResourceKind.ConstantBuffer ? ResourceKind.ConstantBuffer : ResourceKind.Texture)
                        && binding.Slot == declaration.Register), "Compiled declaration has no authenticated named or inline binding.");
        }
        internal static Dictionary<long, string> NameIndices(AssetTypeValueField pass)
            => Items(Field(pass, "m_NameIndices")).ToDictionary(pair => Number(Field(pair, "second")), pair => Text(pair, "first"));
        private static long Number(AssetTypeValueField value)
        {
            var number = value.AsObject;
            Need(number is sbyte || number is byte || number is short || number is ushort || number is int || number is uint || number is long || number is ulong, "Expected an exact shader integer.");
            return Convert.ToInt64(number);
        }
        private static void Need(bool condition, string reason) { if (!condition) throw new NotSupportedException(reason); }
    }
}
