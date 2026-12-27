using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using ShaderConversion.Experimental.OriginalDependencies;
using UnityEngine;

namespace ShaderConversion.Unity
{
    /// <summary>Selects authored non-instanced inputs for exact graph-owned standalone TrailRenderers.</summary>
    /// <remarks>This does not provide SpriteRenderer fields, instance banks or property-block values. Keep the graph content,
    /// original Material, owning getter and any checked tint witness alive through registration release. Native geometry remains unchanged.</remarks>
    public sealed class PreviewGraphTrailAuthoredMaterialFeatureFamily
    {
        private readonly PreviewMaterialArtifactSnapshot artifact;
        private readonly PreviewMaterialPassFamily family;
        private readonly PreviewGraphTrailOwners owners;
        private readonly Dictionary<string, PreviewGraphTrailAuthoredBankProof> cohorts;

        internal PreviewGraphTrailAuthoredMaterialFeatureFamily(PreviewMaterialArtifactSnapshot artifact,
            PreviewMaterialPassFamily family, PreviewGraphTrailOwners owners, Dictionary<string, PreviewGraphTrailAuthoredBankProof> cohorts)
        { this.artifact = artifact; this.family = family; this.owners = owners; this.cohorts = cohorts; }

        /// <summary>Exact converted Shader report; names do not select this route.</summary>
        public ShaderConversionReport Report => family.Report;
        /// <summary>Complete effective selector domain retained until unregistration.</summary>
        public IReadOnlyList<string> FeatureKeywords => family.FeatureKeywords;

        /// <summary>Resolves one exact stored Material and its current authored non-instanced feature cohort.</summary>
        /// <param name="source">Borrowed original Material or the supplied checked _Color-only copy.</param>
        /// <param name="storedMember">Exact output member established by source-prefab traversal.</param>
        /// <param name="storedOwnerPathId">Exact original Material PathID in that member.</param>
        /// <param name="getGraphObject">Getter bound to the retained graph member keys; names or aliases cannot replace it.</param>
        /// <param name="colorCopy">Optional existing _Color-only witness for source.</param>
        /// <returns>A selected pass set retaining exact ownership, authored bank proof and original vertex-input ABI.</returns>
        /// <exception cref="ArgumentNullException">A source or getter is absent.</exception>
        /// <exception cref="InvalidDataException">The exact graph, Material, Shader, copy or selected contract differs.</exception>
        /// <exception cref="NotSupportedException">Selected inputs require instancing, per-renderer fields or another unavailable producer.</exception>
        /// <remarks>Resolve on Unity's creating main thread outside rendering. Whole-renderer/slot property-block and Material
        /// constant-buffer overrides remain rejected. No original Shader, Material, array, property block or renderer setting is changed.</remarks>
        public PreviewMaterialPassSet Resolve(Material source, string storedMember, long storedOwnerPathId,
            Func<string, long, UnityEngine.Object> getGraphObject, PreviewMaterialColorCopy colorCopy = null)
        {
            if (!source || getGraphObject == null) throw new ArgumentNullException();
            colorCopy?.Validate();
            if (colorCopy != null && colorCopy.Material != source)
                throw new InvalidDataException("Graph TrailRenderer tint witness belongs to another Material.");
            var original = colorCopy?.Original ?? source;
            var owner = owners.Get(storedMember, storedOwnerPathId);
            Func<long, UnityEngine.Object> getter = id => getGraphObject(owner.MemberId, id);
            Func<UnityEngine.Object> shaderGetter = () => getGraphObject(owners.ShaderMemberId, Report.ShaderPathId);
            if (!original || original.shader != source.shader || getter(storedOwnerPathId) != original || shaderGetter() != source.shader)
                throw new InvalidDataException("Graph TrailRenderer requires its exact original Material and cross-member Shader getters.");
            var selected = family.Resolve(source);
            var contract = QualifySelectedContract(selected.Contracts.Single());
            contract = contract.WithNativeVertexInputProof(PreviewMonoShaderContract.ReadNativeVertexInputProof(artifact.Bytes, contract, default));
            if (!PreviewNativeTrailInputs.HasLayout(contract))
                throw new NotSupportedException("Selected graph TrailRenderer inputs require another layout or native producer.");
            contract = PreviewMonoShaderContract.WithGraphTrailAuthoredOwner(artifact.Bytes, contract, original,
                source.shader, storedOwnerPathId, getter, shaderGetter, owner.NullTextures);
            if (colorCopy != null) contract = contract.WithNativeMaterialColorCopy(colorCopy);
            return new PreviewMaterialPassSet(source, new[] { contract });
        }

        internal PreviewMonoShaderContract QualifySelectedContract(PreviewMonoShaderContract contract)
        {
            if (contract == null || !ReferenceEquals(contract.Report, Report) || contract.MaterialPassSelection == null
                || !new HashSet<string>(FeatureKeywords, StringComparer.Ordinal).SetEquals(contract.MaterialPassSelection.States.Keys))
                throw new InvalidDataException("Graph TrailRenderer selection lacks the exact report and complete effective feature domain.");
            if (!cohorts.TryGetValue(PreviewGraphTrailAuthoredBankProof.StateKey(contract.MaterialPassSelection.States), out var proof)
                || !proof.Matches(contract))
                throw new NotSupportedException("Selected graph TrailRenderer fields require an unavailable per-renderer or instance producer.");
            return contract.WithGraphTrailAuthoredBank(proof);
        }
    }

    internal sealed class PreviewGraphTrailOwners
    {
        internal sealed class Owner
        {
            internal string MemberId;
            internal HashSet<string> NullTextures;
        }
        internal readonly string ShaderMemberId;
        private readonly Dictionary<Tuple<string, long>, Owner> owners;
        internal PreviewGraphTrailOwners(string shaderMemberId, Dictionary<Tuple<string, long>, Owner> owners)
        { ShaderMemberId = shaderMemberId; this.owners = owners; }
        internal Owner Get(string member, long id)
        {
            if (member == null || !owners.TryGetValue(Tuple.Create(member, id), out var owner))
                throw new InvalidDataException("Material is absent from the exact graph one-slot TrailRenderer owner proof.");
            return owner;
        }
        internal int Count => owners.Count;
    }

    internal sealed class PreviewGraphTrailAuthoredBankProof
    {
        private readonly ShaderConversionReport report;
        private readonly int pass;
        private readonly string states, layout;
        internal readonly IReadOnlyDictionary<string, int> PropertyTypes;
        internal PreviewGraphTrailAuthoredBankProof(PreviewMonoShaderContract contract, IReadOnlyDictionary<string, bool> states, IReadOnlyDictionary<string, int> propertyTypes)
        { report = contract.Report; pass = contract.PassIndex; this.states = StateKey(states); layout = Layout(contract); PropertyTypes = propertyTypes; }
        internal static string StateKey(IReadOnlyDictionary<string, bool> states)
            => string.Join(";", states.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value));
        private static string Layout(PreviewMonoShaderContract contract)
            => string.Join(";", contract.Buffers.Select(buffer => buffer.Name + ":" + buffer.Bytes + ":" + buffer.DeferredOriginalInstancing + ":"
                + string.Join(",", buffer.Fields.Select(field => string.Join(":", field.Name, field.Offset, field.Type, field.Components, field.Rows, field.Count, field.ArraySize)))))
                + "|" + string.Join(";", contract.Textures.Select(input => input.Name + ":" + input.Dimension));
        internal bool Matches(PreviewMonoShaderContract contract)
            => contract != null && ReferenceEquals(contract.Report, report) && contract.PassIndex == pass && contract.MaterialPassSelection != null
                && states == StateKey(contract.MaterialPassSelection.States) && layout == Layout(contract)
                && contract.HasNonInstancedViewer && !contract.NativeSpriteFeatures;
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewGraphTrailAuthoredBankProof GraphTrailAuthoredBank;
        private Func<UnityEngine.Object> graphTrailShaderGetter;
        private Shader graphTrailShader;

        /// <summary>Tries the explicitly owned graph TrailRenderer route for live ordinary Material fields in a retained Sprite-style bank.</summary>
        /// <param name="graph">Exact unchanged converted graph, retaining complete consumer/shared artifacts and typed pointer receipts.</param>
        /// <param name="report">Exact report object belonging to that graph.</param>
        /// <param name="family">A selected authored-input family, or null if no supported stored cohort/Trail owner exists.</param>
        /// <returns>True when an exact one-slot owner and at least one complete non-instanced authored cohort are proved.</returns>
        /// <exception cref="ArgumentNullException">The graph or report is absent.</exception>
        /// <exception cref="InvalidDataException">Hashes, reports, pointers, field metadata or program provenance disagree.</exception>
        /// <remarks>Default/local and native Sprite routes are unchanged. PerRendererData, instanced alternatives and
        /// consumed property-block overrides receive no provider. A successful read grants no native admission or rendering proof.</remarks>
        public static bool TryReadGraphTrailAuthoredMaterialFeatureFamily(OriginalUnadmittedShaderGraphResult graph,
            ShaderConversionReport report, out PreviewGraphTrailAuthoredMaterialFeatureFamily family)
        {
            if (graph == null || report == null) throw new ArgumentNullException();
            family = null;
            if (!graph.HasArtifacts || PreviewCameraCaptureArtifact.Hash(graph.ConsumerArtifactBytes) != graph.ConsumerArtifactSha256
                || PreviewCameraCaptureArtifact.Hash(graph.SharedArtifactBytes) != graph.SharedArtifactSha256)
                throw new InvalidDataException("Graph TrailRenderer artifacts differ from their verified hashes.");
            var selected = graph.Shaders.Where(record => ReferenceEquals(record.Report, report)).ToArray();
            Require(selected.Length == 1, "Graph TrailRenderer requires the exact graph report identity.");
            var shader = selected[0];
            var member = graph.Members.Single(value => value.MemberId == shader.MemberId);
            Require(member.OutputName == report.SerializedFile && shader.PathId == report.ShaderPathId,
                "Graph TrailRenderer Shader/report member differs.");
            if (!HasNativeSpriteRendererFieldReport(report)) return false;
            var bytes = member.Archive == OriginalArchiveRole.Consumer ? graph.ConsumerArtifactBytes : graph.SharedArtifactBytes;
            var snapshot = PreviewMaterialArtifactSnapshot.Create(bytes);
            family = WithMaterialTree(snapshot.Bytes, report, (tree, assets, manager) =>
            {
                Require(shader.OutputPayloadSha256 == PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness)),
                    "Graph TrailRenderer exact Shader payload differs from its graph receipt.");
                var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
                if (subs.Count == 0 || Items(subs[0], "m_Passes").Count != 1 || !HasNoNonModifiableTextures(tree)) return null;
                var pass = Items(subs[0], "m_Passes")[0];
                if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6
                    || Get(pass, "m_HasProceduralInstancingVariant").AsBool
                    || new[] { "progGeometry", "progHull", "progDomain" }.Any(stage => Items(Get(pass, stage), "m_SubPrograms").Count != 0)
                    || !TrailCameraMode(pass)) return null;
                bool legacy = UsesLegacyKeywordSchema(tree);
                var cohorts = ReadMaterialFeatureCohorts(pass, legacy);
                var proofs = new Dictionary<string, PreviewGraphTrailAuthoredBankProof>(StringComparer.Ordinal);
                foreach (var state in cohorts.States)
                {
                    var contract = ReadTree(tree, report, legacy, 0, state);
                    if (!PreviewNativeTrailInputs.HasLayoutWithoutInheritance(contract)
                        || !HasGraphTrailAuthoredBank(tree, assets, pass, contract, state, legacy)) continue;
                    var properties = Items(Get(Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props");
                    var types = contract.Buffers.Single(buffer => buffer.Name == "UnityPerDrawSprite").Fields
                        .ToDictionary(field => field.Name, field => Number(properties.Single(property => Get(property, "m_Name").AsString == field.Name), "m_Type"), StringComparer.Ordinal);
                    proofs.Add(PreviewGraphTrailAuthoredBankProof.StateKey(state), new PreviewGraphTrailAuthoredBankProof(contract, state, types));
                }
                if (proofs.Count == 0) return null;
                var owners = ReadGraphTrailOwners(graph, report, shader.MemberId, tree);
                if (owners.Count == 0) return null;
                var selectedFamily = new PreviewMaterialPassFamily(snapshot.Bytes, report, new[] { 0 }, cohorts.Features,
                    Array.Empty<string>(), snapshot: snapshot);
                return new PreviewGraphTrailAuthoredMaterialFeatureFamily(snapshot, selectedFamily, owners, proofs);
            });
            return family != null;
        }

        private static PreviewGraphTrailOwners ReadGraphTrailOwners(OriginalUnadmittedShaderGraphResult graph,
            ShaderConversionReport report, string shaderMember, AssetTypeValueField tree)
        {
            var pointers = graph.Pointers.Where(pointer => pointer.OwnerClassId == 21 && pointer.Field == "/m_Shader"
                && pointer.TargetClassId == 48 && pointer.TargetMemberId == shaderMember && pointer.PathId == report.ShaderPathId).ToArray();
            Require(!pointers.GroupBy(pointer => Tuple.Create(pointer.SourceMemberId, pointer.OwnerPathId)).Any(group => group.Count() != 1),
                "Graph TrailRenderer requires unique typed Material-to-Shader occurrences.");
            var textures = Items(Get(Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props")
                .Where(property => Number(property, "m_Type") == 4).Select(property => Get(property, "m_Name").AsString).ToArray();
            var owners = new Dictionary<Tuple<string, long>, PreviewGraphTrailOwners.Owner>();
            var manager = new AssetsManager();
            try
            {
                foreach (var group in pointers.GroupBy(pointer => pointer.SourceMemberId))
                {
                    var member = graph.Members.Single(value => value.MemberId == group.Key);
                    var bytes = member.Archive == OriginalArchiveRole.Consumer ? graph.ConsumerArtifactBytes : graph.SharedArtifactBytes;
                    var bundle = manager.LoadBundleFile(new MemoryStream(bytes, false), "graph-trail-owners-" + group.Key, true);
                    int index = Enumerable.Range(0, bundle.file.BlockAndDirInfo.DirectoryInfos.Count).Single(i => bundle.file.GetFileName(i) == member.OutputName);
                    var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                    Require(assets.file.Metadata.TypeTreeEnabled, "Graph TrailRenderer owners require exact embedded trees.");
                    foreach (var pointer in group)
                    {
                        if (pointer.FileId != 0)
                        {
                            var bindings = graph.Externals.Where(binding => binding.SourceMemberId == group.Key && binding.ExternalIndex == pointer.FileId
                                && binding.TargetMemberId == shaderMember && binding.Targets.Any(target => target.PathId == report.ShaderPathId && target.ClassId == 48)).ToArray();
                            Require(bindings.Length == 1 && bindings[0].After != null && pointer.FileId > 0 && pointer.FileId <= assets.file.Metadata.Externals.Count,
                                "Graph TrailRenderer Material has no unique typed external Shader binding.");
                            var external = assets.file.Metadata.Externals[pointer.FileId - 1];
                            Require(external.OriginalPathName == bindings[0].After.Path && (int)external.Type == bindings[0].After.Type,
                                "Graph TrailRenderer external ordinal differs from its retained wire identity.");
                        }
                        else Require(group.Key == shaderMember, "Graph TrailRenderer local Shader pointer crosses members.");
                        var material = manager.GetBaseField(assets, assets.file.GetAssetsOfType(AssetClassID.Material).Single(info => info.PathId == pointer.OwnerPathId));
                        var shader = Get(material, "m_Shader");
                        Require(Number(shader, "m_FileID") == pointer.FileId && Get(shader, "m_PathID").AsLong == pointer.PathId,
                            "Graph TrailRenderer Material differs from its exact stored Shader pointer.");
                        var trails = assets.file.GetAssetsOfType(AssetClassID.TrailRenderer).Where(info =>
                        {
                            var slots = Items(manager.GetBaseField(assets, info), "m_Materials");
                            return slots.Count == 1 && Number(slots[0], "m_FileID") == 0 && Get(slots[0], "m_PathID").AsLong == pointer.OwnerPathId;
                        }).ToArray();
                        foreach (var trail in trails)
                            Require(graph.Pointers.Count(edge => edge.SourceMemberId == group.Key && edge.OwnerPathId == trail.PathId
                                && edge.OwnerClassId == 96 && edge.Field == "/m_Materials/Array/0" && edge.FileId == 0
                                && edge.TargetMemberId == group.Key && edge.TargetClassId == 21 && edge.PathId == pointer.OwnerPathId) == 1,
                                "Graph TrailRenderer one-slot owner lacks its exact typed Material occurrence.");
                        if (trails.Length == 0) continue;
                        var saved = Get(material, "m_SavedProperties");
                        owners.Add(Tuple.Create(member.OutputName, pointer.OwnerPathId), new PreviewGraphTrailOwners.Owner
                        { MemberId = group.Key, NullTextures = new HashSet<string>(textures.Where(name => IsStoredSpriteNullTexture(saved, name)), StringComparer.Ordinal) });
                    }
                }
            }
            finally { manager.UnloadAll(); }
            return new PreviewGraphTrailOwners(shaderMember, owners);
        }

        private static bool HasGraphTrailAuthoredBank(AssetTypeValueField tree, AssetsFileInstance assets, AssetTypeValueField pass,
            PreviewMonoShaderContract contract, IReadOnlyDictionary<string, bool> states, bool legacy)
        {
            var group = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "UnityPerDrawSprite");
            if (group == null || group.Fields.Length != 2 || group.Fields.Any(field => field.Name != "_RendererColor" && field.Name != "_Flip")) return false;
            var properties = Items(Get(Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props");
            foreach (var field in group.Fields)
            {
                var declarations = properties.Where(property => Get(property, "m_Name").AsString == field.Name).ToArray();
                if (declarations.Length != 1 || (Number(declarations[0], "m_Flags") & (int)UnityEngine.Rendering.ShaderPropertyFlags.PerRendererData) != 0
                    || !(Number(declarations[0], "m_Type") == 0 || Number(declarations[0], "m_Type") == 1)) return false;
            }
            var shape = (PreviewMonoShaderContract)contract.MemberwiseClone();
            QualifyNativeSpriteRendererFields(shape); // Exact report/ABI only; no Sprite capability is attached to the returned contract.
            var schema = ReadSerializationSchema(tree);
            if (schema.IsPlayer) return false;
            var layout = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, assets.file.Metadata.UnityVersion, true, false, failureContext: null);
            var blobs = layout.TargetPrograms.ToArray();
            Require(blobs.Length == contract.Report.OutputProgramCount, "Graph TrailRenderer program count differs from its report.");
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            foreach (string stage in new[] { "progVertex", "progFragment" })
            {
                var all = Items(Get(pass, stage), "m_SubPrograms");
                var records = all.Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                    && Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON")).ToArray();
                var domain = new HashSet<string>(records.SelectMany(record => Keywords(record, names, legacy)), StringComparer.Ordinal);
                records = records.Where(record => states.All(state => !domain.Contains(state.Key) || Keywords(record, names, legacy).Contains(state.Key) == state.Value)).ToArray();
                Require(records.Length == 1, "Graph TrailRenderer requires one exact selected stage program.");
                var selected = records[0]; int blob = Number(selected, "m_BlobIndex"), append = blob - contract.Report.OriginalProgramCount;
                Require(append >= 0 && append < contract.Report.StageConversions.Count, "Graph TrailRenderer selected program has no report association.");
                var conversion = contract.Report.StageConversions[append];
                Require(conversion.Stage == (stage == "progVertex" ? "Vertex" : "Fragment") && conversion.StereoInstancing
                    && conversion.OriginalProgramIndex.HasValue, "Graph TrailRenderer stage provenance differs.");
                int sourceIndex = conversion.OriginalProgramIndex.Value;
                var originals = all.Where(record => Number(record, "m_BlobIndex") == sourceIndex && !Keywords(record, names, legacy).Contains(SupportContract.Keyword)).ToArray();
                Require(originals.Length == 1 && sourceIndex >= 0 && sourceIndex < contract.Report.OriginalProgramCount,
                    "Graph TrailRenderer original stage occurrence is absent or ambiguous.");
                foreach (var record in new[] { originals[0], selected })
                {
                    int index = Number(record, "m_BlobIndex");
                    var envelope = ShaderMetadataAccess.ParseProgram(blobs[index], failureContext: null);
                    Require(Convert.ToInt32(envelope.ProgramType) == Number(record, "m_GpuProgramType"),
                        "Graph TrailRenderer program envelope differs from its exact stage metadata.");
                    var dxbc = envelope.Dxbc;
                    Require(NativeVertexInputAbi.Hash(dxbc) == (record == selected ? conversion.OutputProgramSha256 : conversion.OriginalProgramSha256),
                        "Graph TrailRenderer source/selected program hash differs from its report.");
                    var bindings = Items(record, "m_ConstantBufferBindings");
                    var buffers = Items(record, "m_ConstantBuffers");
                    var known = bindings.ToDictionary(binding => Number(binding, "m_Index"), binding => Number(buffers.Single(buffer => Name(buffer, names) == Name(binding, names)), "m_Size") / 16);
                    var bank = buffers.Where(buffer => Name(buffer, names) == group.Name).ToArray();
                    if (stage == "progFragment") { if (bank.Length != 0) return false; continue; }
                    if (bank.Length != 1 || Number(bank[0], "m_Size") != group.Bytes) return false;
                    var selectedBank = Items(selected, "m_ConstantBuffers").Single(buffer => Name(buffer, names) == group.Name);
                    Require(bank[0].WriteToByteArray(false).SequenceEqual(selectedBank.WriteToByteArray(false)),
                        "Graph TrailRenderer source and selected authored-bank metadata differ.");
                    int register = Number(bindings.Single(binding => Name(binding, names) == group.Name), "m_Index");
                    int[] allowed = { 15, 3 }, observed = { 0, 0 };
                    if (!PreviewUnconsumedVaryingProof.NativeSkinnedProgramReads(dxbc, register, allowed, observed, known)
                        || !observed.SequenceEqual(allowed)) return false;
                }
            }
            return true;
        }

        internal static PreviewMonoShaderContract WithGraphTrailAuthoredOwner(byte[] bytes, PreviewMonoShaderContract contract,
            Material original, Shader shader, long pathId, Func<long, UnityEngine.Object> getter,
            Func<UnityEngine.Object> shaderGetter, HashSet<string> nullTextures)
        {
            var copy = (PreviewMonoShaderContract)contract.MemberwiseClone();
            WithMaterialTree(bytes, contract.Report, (tree, assets, manager) =>
            {
                var declarations = ReadMaterialTextureDefaults(tree, new[] { copy }, includeConsumedTextures: true);
                foreach (var input in copy.Textures)
                {
                    if (declarations.TryGetValue(input.Name, out var declaration))
                    { input.SerializedPropertyType = declaration.SerializedPropertyType; input.SerializedDefaultDimension = declaration.SerializedDefaultDimension; input.SerializedDefaultName = declaration.SerializedDefaultName; }
                    input.StoredNullMaterialOwnerCandidates = nullTextures.Contains(input.Name) ? new[] { pathId } : Array.Empty<long>();
                    input.StoredNullMaterialOwners = null;
                }
                return true;
            });
            copy.NativeTrailMaterialOwner = new PreviewStoredNativeMaterialOwner(original, shader, getter,
                new PreviewStoredNativeMaterialFields(pathId, copy.Textures.Select(input => input.Name)));
            copy.nativeMaterialOwners = new Dictionary<Material, long> { [original] = pathId };
            copy.graphTrailShaderGetter = shaderGetter; copy.graphTrailShader = shader;
            return copy;
        }

        internal PreviewMonoShaderContract WithGraphTrailAuthoredBank(PreviewGraphTrailAuthoredBankProof proof)
        {
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            copy.GraphTrailAuthoredBank = proof;
            return copy;
        }

        internal void ValidateGraphTrailAuthoredOwner(Material source, PreviewNativeShaderPropertyLookup properties)
        {
            if (GraphTrailAuthoredBank == null) return;
            if (!GraphTrailAuthoredBank.Matches(this) || NativeTrailMaterialOwner == null || !source || !graphTrailShader
                || source.shader != graphTrailShader || graphTrailShaderGetter == null || graphTrailShaderGetter() != graphTrailShader)
                throw new NotSupportedException("Graph TrailRenderer lost its exact selected authored-bank or Shader owner.");
            NativeTrailMaterialOwner.Validate(); NativeMaterialColorCopy?.Validate();
            var original = NativeTrailMaterialOwner.Original;
            foreach (var bank in Buffers.Where(buffer => buffer.Name != "UnityPerDraw"))
                if (!source.GetConstantBuffer(bank.Name).Equals(default(GraphicsBufferHandle))
                    || !original.GetConstantBuffer(bank.Name).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Graph TrailRenderer cannot replace an original Material constant-buffer override: " + bank.Name + ".");
            foreach (var field in Buffers.Single(buffer => buffer.Name == "UnityPerDrawSprite").Fields)
            {
                int index = properties.GetIndex(field.Name);
                if ((graphTrailShader.GetPropertyFlags(index) & UnityEngine.Rendering.ShaderPropertyFlags.PerRendererData) != 0
                    || (int)graphTrailShader.GetPropertyType(index) != GraphTrailAuthoredBank.PropertyTypes[field.Name])
                    throw new NotSupportedException("Graph TrailRenderer selected field lost its ordinary Material declaration: " + field.Name + ".");
            }
        }
    }
}
