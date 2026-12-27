using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ShaderConversion.Experimental.OriginalDependencies;
using UnityEngine;

namespace ShaderConversion.Unity
{
    internal sealed class PreviewNativeMaterialGraphOwners
    {
        private readonly PreparedSourceObjectIdentity shader;
        private readonly IReadOnlyDictionary<Tuple<string, long>, PreparedMaterialSourceOwner> owners;
        private PreviewNativeMaterialGraphOwners(PreparedSourceObjectIdentity shader,
            IReadOnlyDictionary<Tuple<string, long>, PreparedMaterialSourceOwner> owners)
        { this.shader = shader; this.owners = owners; }

        internal void RequireAbsent(IEnumerable<string> names)
        {
            var reconstructed = new HashSet<string>(names, StringComparer.Ordinal);
            if (owners.Values.Any(owner => owner.HasAnySavedProperty(reconstructed)))
                throw new InvalidDataException("An unexposed graph native material input has a stored authored override.");
        }

        internal Func<long, UnityEngine.Object> Bind(string member, long id, Shader nativeShader,
            Material original, Func<string, long, UnityEngine.Object> getGraphObject)
        {
            if (member == null || !owners.TryGetValue(Tuple.Create(member, id), out var owner))
                throw new InvalidDataException("The selected Material is absent from the exact graph native-material owner receipt.");
            if (!nativeShader || !original || getGraphObject == null)
                throw new ArgumentNullException("Graph native-material owners require live native getters and identities.");
            UnityEngine.Object Get(long pathId)
            {
                if (getGraphObject(shader.MemberId, shader.PathId) != nativeShader)
                    throw new InvalidDataException("The exact graph native-material Shader getter changed.");
                return getGraphObject(owner.Material.MemberId, pathId);
            }
            if (Get(id) != original || original.shader != nativeShader)
                throw new InvalidDataException("The exact graph Material getter does not resolve to the original native Shader owner.");
            return Get;
        }

        internal static PreviewNativeMaterialGraphOwners Read(OriginalUnadmittedShaderGraphResult graph,
            ShaderConversionReport report, out byte[] shaderArchive)
        {
            if (graph == null || report == null)
                throw new InvalidDataException("Native Material graph artifacts differ from their verified hashes.");
            return Read(PreparedGraphMaterialInventory.Read(graph), report, out shaderArchive);
        }

        internal static PreviewNativeMaterialGraphOwners Read(PreparedGraphMaterialInventory inventory,
            ShaderConversionReport report, out byte[] shaderArchive)
        {
            if (inventory == null) throw new ArgumentNullException(nameof(inventory));
            var shader = inventory.Shader(report);
            var incoming = inventory.MaterialOwners(report);
            if (incoming.Count == 0)
                throw new InvalidDataException("Native Material graph requires unique typed Material-to-Shader occurrences.");
            // This existing public adapter accepts output member names. The shared source inventory retains binding IDs independently.
            var owners = incoming.ToDictionary(owner => Tuple.Create(owner.Material.MemberName, owner.Material.PathId));
            shaderArchive = inventory.CopyShaderArchive(report);
            return new PreviewNativeMaterialGraphOwners(shader, owners);
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewStoredNativeMaterialOwner GraphNativeMaterialOwner;

        /// <summary>Reads a typed native material-group family using every exact incoming Material owner in a complete converted graph.</summary>
        /// <param name="graph">Verified graph retaining both unchanged artifact identities, typed pointer ordinals and this report object.</param>
        /// <param name="report">The exact graph Shader report instance.</param>
        /// <returns>A separate family requiring explicit graph/native owner resolution; no source values or providers are supplied.</returns>
        /// <exception cref="InvalidDataException">Artifact/report/edge identities, complete owners, stored absence or immutable texture policy disagree.</exception>
        /// <exception cref="NotSupportedException">The existing typed group, pass or provider contract is unsupported.</exception>
        public static PreviewMaterialPassFamily ReadGraphNativeMaterialGlobalsFamily(OriginalUnadmittedShaderGraphResult graph, ShaderConversionReport report)
        {
            var owners = PreviewNativeMaterialGraphOwners.Read(graph, report, out var bytes);
            return ReadNativeMaterialGlobalsFamily(bytes, report, null, owners);
        }

        internal PreviewMonoShaderContract WithGraphNativeMaterialOwner(Shader shader, Material original, long id,
            Func<long, UnityEngine.Object> getter)
        {
            if (!IsNativeTypedGlobals(this) || RequiresNativeGlobalArrayProvider)
                throw new NotSupportedException("Graph native Material owners require the existing typed scalar/vector group; external arrays retain their separate owner/provider contract.");
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            copy.GraphNativeMaterialOwner = new PreviewStoredNativeMaterialOwner(original, shader, getter,
                new PreviewStoredNativeMaterialFields(id, Array.Empty<string>()));
            copy.nativeMaterialOwners = new Dictionary<Material, long> { [original] = id };
            return copy;
        }
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        private PreviewNativeMaterialGraphOwners graphNativeMaterialOwners;

        /// <summary>True when exact graph Material and Shader getters must be retained through registration release.</summary>
        public bool RequiresGraphNativeMaterialOwner => graphNativeMaterialOwners != null;

        internal PreviewMaterialPassFamily WithGraphNativeMaterialOwners(PreviewNativeMaterialGraphOwners owners)
        {
            var copy = (PreviewMaterialPassFamily)MemberwiseClone();
            copy.graphNativeMaterialOwners = owners;
            return copy;
        }

        /// <summary>Resolves the exact native Material in its proved graph member while retaining both native owning getters.</summary>
        /// <param name="source">Borrowed original Material or the supplied checked color copy, independently associated with Report.</param>
        /// <param name="storedMember">Exact Material output member from complete prefab pointer traversal.</param>
        /// <param name="storedOwnerPathId">Exact signed Material PathID in that member.</param>
        /// <param name="getGraphObject">Getter using verified graph member binding keys and PathIDs; keep owning content alive until release.</param>
        /// <param name="colorCopy">Optional existing _Color-only witness whose Material equals source.</param>
        /// <returns>Selector-guarded contracts retaining the unchanged native group and exact original owner.</returns>
        /// <exception cref="InvalidDataException">Stored/member/native identity or the color witness disagrees.</exception>
        /// <exception cref="ArgumentNullException">The graph getter or native Shader is unavailable.</exception>
        /// <exception cref="NotSupportedException">This family lacks the qualified graph-owner receipt.</exception>
        public PreviewMaterialPassSet ResolveGraphNativeMaterialGlobals(Material source, string storedMember, long storedOwnerPathId,
            Func<string, long, UnityEngine.Object> getGraphObject, PreviewMaterialColorCopy colorCopy = null)
        {
            if (graphNativeMaterialOwners == null) throw new NotSupportedException("This family has no graph native-material owner receipt.");
            colorCopy?.Validate();
            if (!source || colorCopy != null && colorCopy.Material != source)
                throw new InvalidDataException("Graph native-material resolution requires the exact source or checked color copy.");
            var getter = graphNativeMaterialOwners.Bind(storedMember, storedOwnerPathId, source.shader,
                colorCopy?.Original ?? source, getGraphObject);
            return Resolve(source, getter, colorCopy, storedOwnerPathId, storedMember);
        }
    }
}
