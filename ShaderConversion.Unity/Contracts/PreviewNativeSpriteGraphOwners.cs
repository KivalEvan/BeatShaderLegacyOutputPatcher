using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.OriginalDependencies;
using UnityEngine;

namespace ShaderConversion.Unity
{
    internal sealed class PreviewSpriteGraphOwners
    {
        private readonly IReadOnlyDictionary<Tuple<string, long>, HashSet<string>> owners;
        private PreviewSpriteGraphOwners(IReadOnlyDictionary<Tuple<string, long>, string[]> owners)
        {
            this.owners = owners.ToDictionary(pair => pair.Key, pair => new HashSet<string>(pair.Value, StringComparer.Ordinal));
        }
        internal bool Contains(string member, long id) => member != null && owners.ContainsKey(Tuple.Create(member, id));

        internal void AssociateNullTextureOwners(PreviewMonoShaderContract contract, string member, long id)
        {
            var names = owners[Tuple.Create(member, id)];
            foreach (var input in contract.Textures)
            {
                // This contract belongs to one exact member/Material; a local-ID collision
                // cannot import another owner's stored-null proof from the Shader member.
                input.StoredNullMaterialOwnerCandidates = names.Contains(input.Name) ? new[] { id } : Array.Empty<long>();
                input.StoredNullMaterialOwners = null;
            }
        }

        internal static PreviewSpriteGraphOwners Read(OriginalUnadmittedShaderGraphResult graph, ShaderConversionReport report, byte[] shaderArchive)
        {
            if (graph == null || !graph.HasArtifacts || PreviewCameraCaptureArtifact.Hash(graph.ConsumerArtifactBytes) != graph.ConsumerArtifactSha256
                || PreviewCameraCaptureArtifact.Hash(graph.SharedArtifactBytes) != graph.SharedArtifactSha256)
                throw new InvalidDataException("Sprite owner graph artifacts differ from their verified hashes.");
            var selected = graph.Shaders.Where(record => ReferenceEquals(record.Report, report)).ToArray();
            if (selected.Length != 1) throw new InvalidDataException("Sprite owner proof requires this exact graph report identity.");
            var shader = selected[0];
            var members = graph.Members.ToDictionary(member => member.MemberId, StringComparer.Ordinal);
            if (!members.TryGetValue(shader.MemberId, out var target))
                throw new InvalidDataException("Sprite owner proof has no exact Shader member.");
            if (target.OutputName != report.SerializedFile || shader.PathId != report.ShaderPathId
                || PreviewCameraCaptureArtifact.Hash(shaderArchive) != (target.Archive == OriginalArchiveRole.Consumer
                    ? graph.ConsumerArtifactSha256 : graph.SharedArtifactSha256))
                throw new InvalidDataException("Sprite owner proof differs from its immutable Shader/report artifact.");
            var pointers = graph.Pointers.Where(pointer => pointer.OwnerClassId == 21 && pointer.Field == "/m_Shader"
                && pointer.TargetClassId == 48 && pointer.TargetMemberId == shader.MemberId && pointer.PathId == report.ShaderPathId).ToArray();
            if (pointers.Length == 0 || pointers.GroupBy(pointer => Tuple.Create(pointer.SourceMemberId, pointer.OwnerPathId)).Any(group => group.Count() != 1))
                throw new InvalidDataException("Sprite owner proof requires unique stored Material-to-Shader occurrences.");
            foreach (var pointer in pointers.Where(pointer => pointer.FileId != 0))
                if (graph.Externals.Count(binding => binding.SourceMemberId == pointer.SourceMemberId && binding.ExternalIndex == pointer.FileId
                    && binding.TargetMemberId == shader.MemberId && binding.Targets.Any(objectTarget => objectTarget.PathId == report.ShaderPathId && objectTarget.ClassId == 48)) != 1)
                    throw new InvalidDataException("Sprite Material Shader pointer has no unique typed external binding.");
            return new PreviewSpriteGraphOwners(PreviewMonoShaderContract.ReadGraphSpriteNullTextureOwners(graph, report, shaderArchive, pointers));
        }
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        private PreviewSpriteGraphOwners spriteGraphOwners;
        /// <summary>True for the report-bound native Sprite Color/Flip/external-alpha bank, separate from authored values.</summary>
        public bool UsesNativeSpriteRendererFields => nativeSpriteFeatures && PreviewMonoShaderContract.HasNativeSpriteRendererFieldReport(Report);
        /// <summary>Associates preserved graph Material pointers with this immutable native Sprite Shader family.</summary>
        /// <param name="graph">Exact converted graph owning this family's report and archive. Do not mutate its bytes during this call.</param>
        /// <returns>A separate family retaining immutable member/Material identities and verified stored-null texture assignments. No native owner or texture is inferred or loaded.</returns>
        /// <exception cref="InvalidDataException">Archive hashes, report membership or typed pointer bindings disagree.</exception>
        /// <exception cref="NotSupportedException">This is not a native Sprite renderer-field family.</exception>
        public PreviewMaterialPassFamily WithNativeSpriteGraphMaterialOwners(OriginalUnadmittedShaderGraphResult graph)
        {
            if (!UsesNativeSpriteRendererFields) throw new NotSupportedException("Graph Sprite owners require the native renderer-field family.");
            var copy = (PreviewMaterialPassFamily)MemberwiseClone();
            copy.spriteGraphOwners = PreviewSpriteGraphOwners.Read(graph, Report, artifact.Bytes);
            return copy;
        }

        /// <summary>Resolves an exact local or graph-owned Sprite Material and retains its current selectors until release.</summary>
        /// <param name="source">Borrowed original native Material with this report's independently associated Shader.</param>
        /// <param name="storedMember">Exact output member name from the verified prefab pointer traversal. A nonlocal member requires the immutable graph receipt.</param>
        /// <param name="storedOwnerPathId">Exact signed stored Material identity in that member.</param>
        /// <param name="getStoredMaterial">Getter bound to that member; keep its content alive until release.</param>
        /// <returns>One selector-guarded native Sprite pass set; no instance, alpha, color or flip values are reconstructed.</returns>
        /// <remarks>Without a graph receipt, the member must exactly match the report member and the existing stored-local/native owner proof must succeed.</remarks>
        /// <exception cref="InvalidDataException">The member lacks a required graph receipt, or the exact stored/native identity differs.</exception>
        /// <exception cref="NotSupportedException">This family does not select native Sprite features.</exception>
        public PreviewMaterialPassSet ResolveNativeSpriteFeatures(Material source, string storedMember, long storedOwnerPathId, Func<long, UnityEngine.Object> getStoredMaterial)
        {
            if (!nativeSpriteFeatures) throw new NotSupportedException("This family does not select native Sprite features.");
            if (spriteGraphOwners == null && storedMember != Report.SerializedFile)
                throw new InvalidDataException("Nonlocal Sprite inputs require the exact report-bound graph owner receipt.");
            return Resolve(source, getStoredMaterial, null, storedOwnerPathId, storedMember);
        }

        /// <summary>Resolves a checked _Color-only copy while retaining its exact local or graph-owned original Sprite Material.</summary>
        /// <param name="colorCopy">Live original/copy witness, retained until registration release.</param>
        /// <param name="storedMember">Exact output member from the independent prefab traversal. A nonlocal member requires the immutable graph receipt.</param>
        /// <param name="storedOwnerPathId">Stored original Material identity in that member.</param>
        /// <param name="getStoredMaterial">Owning getter for that exact member, retained until release.</param>
        /// <returns>A selector-guarded native Sprite pass set retaining the witness.</returns>
        /// <remarks>Without a graph receipt, the member must exactly match the report member and the existing stored-local/native owner proof must succeed.</remarks>
        /// <exception cref="InvalidDataException">The member lacks a required graph receipt, or the original native identity disagrees.</exception>
        /// <exception cref="NotSupportedException">This family does not select native Sprite features.</exception>
        public PreviewMaterialPassSet ResolveNativeSpriteFeatures(PreviewMaterialColorCopy colorCopy, string storedMember, long storedOwnerPathId, Func<long, UnityEngine.Object> getStoredMaterial)
        {
            if (colorCopy == null) throw new ArgumentNullException(nameof(colorCopy));
            if (!nativeSpriteFeatures) throw new NotSupportedException("This family does not select native Sprite features.");
            if (spriteGraphOwners == null && storedMember != Report.SerializedFile)
                throw new InvalidDataException("Nonlocal Sprite inputs require the exact report-bound graph owner receipt.");
            colorCopy.Validate();
            return Resolve(colorCopy.Material, getStoredMaterial, colorCopy, storedOwnerPathId, storedMember);
        }

        private PreviewMonoShaderContract AssociateGraphSpriteOwner(PreviewMonoShaderContract contract, Shader shader, string member, long id, Func<long, UnityEngine.Object> getter)
        {
            if (!nativeSpriteFeatures || !contract.NativeSpriteRendererFields || !spriteGraphOwners.Contains(member, id))
                throw new InvalidDataException("The selected Sprite Material is absent from the immutable typed graph owner receipt.");
            var associated = contract.WithGraphSpriteMaterialOwner(shader, id, getter);
            spriteGraphOwners.AssociateNullTextureOwners(associated, member, id);
            return associated;
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal static IReadOnlyDictionary<Tuple<string, long>, string[]> ReadGraphSpriteNullTextureOwners(
            OriginalUnadmittedShaderGraphResult graph, ShaderConversionReport report, byte[] shaderArchive,
            IEnumerable<OriginalGraphPointerOccurrence> pointers)
        {
            var textureNames = WithMaterialTree(shaderArchive, report, (tree, assets, manager) =>
            {
                if (tree["m_NonModifiableTextures"].IsDummy || Items(tree, "m_NonModifiableTextures").Count != 0)
                    return Array.Empty<string>();
                return Items(Get(Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props")
                    .GroupBy(property => Get(property, "m_Name").AsString, StringComparer.Ordinal)
                    .Where(group => group.Count() == 1 && Number(group.Single(), "m_Type") == 4)
                    .Select(group => group.Key).ToArray();
            });
            var members = graph.Members.ToDictionary(member => member.MemberId, StringComparer.Ordinal);
            var result = new Dictionary<Tuple<string, long>, string[]>();
            var manager = new AssetsManager();
            try
            {
                var bundles = new Dictionary<OriginalArchiveRole, BundleFileInstance>();
                foreach (var group in pointers.GroupBy(pointer => pointer.SourceMemberId))
                {
                    var member = members[group.Key];
                    if (!bundles.TryGetValue(member.Archive, out var bundle))
                    {
                        var bytes = member.Archive == OriginalArchiveRole.Consumer ? graph.ConsumerArtifactBytes : graph.SharedArtifactBytes;
                        bundle = manager.LoadBundleFile(new MemoryStream(bytes, false), "sprite-null-owners-" + member.Archive, true);
                        bundles.Add(member.Archive, bundle);
                    }
                    int index = Enumerable.Range(0, bundle.file.BlockAndDirInfo.DirectoryInfos.Count)
                        .Single(value => bundle.file.GetFileName(value) == member.OutputName);
                    var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                    foreach (var pointer in group)
                    {
                        var key = Tuple.Create(member.OutputName, pointer.OwnerPathId);
                        result.Add(key, Array.Empty<string>());
                        if (textureNames.Length == 0 || !assets.file.Metadata.TypeTreeEnabled) continue;
                        var material = manager.GetBaseField(assets, assets.file.GetAssetsOfType(AssetClassID.Material)
                            .Single(info => info.PathId == pointer.OwnerPathId));
                        var shader = Get(material, "m_Shader");
                        Require(Number(shader, "m_FileID") == pointer.FileId && Get(shader, "m_PathID").AsLong == pointer.PathId,
                            "Stored Sprite Material differs from its typed graph Shader pointer.");
                        var saved = Get(material, "m_SavedProperties");
                        result[key] = textureNames.Where(name => IsStoredSpriteNullTexture(saved, name)).ToArray();
                    }
                }
            }
            finally { manager.UnloadAll(); }
            return result;
        }

        private static bool IsStoredSpriteNullTexture(AssetTypeValueField saved, string name)
        {
            if (Get(saved, "m_TexEnvs").IsDummy) return false;
            var values = Items(saved, "m_TexEnvs").Where(value => Get(value, "first").AsString == name).ToArray();
            if (values.Length == 0) return true;
            if (values.Length != 1) return false;
            var texture = Get(Get(values[0], "second"), "m_Texture");
            return Number(texture, "m_FileID") == 0 && Get(texture, "m_PathID").AsLong == 0;
        }

        internal PreviewMonoShaderContract WithGraphSpriteMaterialOwner(Shader shader, long id, Func<long, UnityEngine.Object> getter)
        {
            var material = getter(id) as Material;
            if (!NativeSpriteFeatures || !NativeSpriteRendererFields || !shader || !material || material.shader != shader)
                throw new InvalidDataException("The stored graph Sprite Material does not resolve to this exact native Shader.");
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            copy.nativeMaterialOwners = new Dictionary<Material, long> { [material] = id };
            return copy;
        }
    }
}
