using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.BundleIdentity;
using UnityEngine;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    internal sealed class PreparedParticleTrailMaterial
    {
        internal readonly string Member;
        internal readonly long MaterialId;
        internal readonly ShaderConversionReport Report;
        internal PreparedParticleTrailMaterial(string member, long material, ShaderConversionReport report)
        { Member = member; MaterialId = material; Report = report; }
    }

    public sealed partial class PreparedCurrentUrpForwardBundle
    {
        internal IReadOnlyList<PreparedParticleTrailMaterial> ParticleTrailMaterials { get; private set; }
            = Array.Empty<PreparedParticleTrailMaterial>();

        /// <summary>Prepares exact ordinary-camera particle Material getters and private stock-color projections.</summary>
        /// <remarks>Reads actual local serialized body0/trail1 references. This supplies no body exclusion, geometry,
        /// native input provider or drawing authority. The current owned renderer independently establishes its effective role.</remarks>
        public PreparedCurrentUrpForwardBundle WithParticleTrailCameraSources(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var trails = new Dictionary<(string, long), NativeCameraArtifact>();
            foreach (var owner in NativeAuthoredCameraMaterials)
                if (StaticMonoParticleTrailStockProof.IsCandidate(owner.CameraArtifact as StaticMonoCameraArtifact)
                    || owner.CameraArtifact is Original2021PlayerCameraArtifact player && PlayerParticleTrailStockProof.IsCandidate(player))
                    trails.Add((owner.MaterialMemberId, owner.MaterialPathId), owner.CameraArtifact);
            var particleBodyCandidates = OriginalConversion.Shaders.Where(CurrentMonoParticleBodyStockProof.IsCandidate)
                .ToDictionary(report => (report.SerializedFile, report.ShaderPathId));
            var native = Source.NativeUrpCameraProofs;
            if (ordinaryCameraShaders.Count == 0 && trails.Count == 0 && particleBodyCandidates.Count == 0 && native.Count == 0) return this;
            var source = archive; var manager = new AssetsManager();
            var owners = ParticleTrailMaterials.ToList();
            try
            {
                var bundle = source.OpenBundle(manager, "particle-trail-materials");
                for (int index = 0; index < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!SerializedMemberValidation.IsSerializedFile(bundle.file, index)) continue;
                    string member = bundle.file.BlockAndDirInfo.DirectoryInfos[index].Name;
                    var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                    foreach (var rendererInfo in assets.file.GetAssetsOfType(AssetClassID.ParticleSystemRenderer))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var renderer = manager.GetBaseField(assets, rendererInfo);
                        var slots = Items(renderer, "m_Materials");
                        if (slots.Count < 1 || slots.Count > 2) continue;
                        bool billboard = slots.Count == 2 && Number(renderer, "m_RenderMode") == (int)ParticleSystemRenderMode.Billboard;
                        for (int slot = 0; slot < slots.Count; slot++)
                        {
                            if (Number(slots[slot], "m_FileID") != 0) continue;
                            long id = Get(slots[slot], "m_PathID").AsLong;
                            if (id == 0 || owners.Any(owner => owner.Member == member && owner.MaterialId == id)) continue;
                            var info = assets.file.GetAssetInfo(id);
                            if (info == null || info.GetTypeId(assets.file) != 21)
                                throw new InvalidDataException("A serialized particle body0/trail1 reference has no exact local Material.");
                            var material = manager.GetBaseField(assets, info); var shader = Get(material, "m_Shader");
                            if (Number(shader, "m_FileID") != 0) continue;
                            long shaderId = Get(shader, "m_PathID").AsLong;
                            var report = OriginalConversion.Shaders.SingleOrDefault(candidate => candidate.SerializedFile == member && candidate.ShaderPathId == shaderId);
                            if (report == null || (report.NativeUrpCamera != null || !ordinaryCameraShaders.ContainsKey(report))
                                && !(slot == 1 && Number(renderer, "m_RenderMode") == (int)ParticleSystemRenderMode.None
                                    && native.ContainsKey(report))
                                && !(slot == 1 && trails.TryGetValue((member, id), out var trail) && ReferenceEquals(trail.Report, report)
                                    && (Number(renderer, "m_RenderMode") == (int)ParticleSystemRenderMode.None
                                        || billboard && trail is StaticMonoCameraArtifact))
                                && !(slot == 0 && billboard && particleBodyCandidates.ContainsKey((member, shaderId)))) continue;
                            owners.Add(new PreparedParticleTrailMaterial(member, id, report));
                        }
                    }
                }
            }
            finally { manager.UnloadAll(true); }
            if (owners.Count == ParticleTrailMaterials.Count) return this;
            var inputResults = new List<PreparedInputResolution>();
            var current = source; var addresses = NativeObjectAddresses.ToList();
            var projections = retainedStockCameraShaders.ToDictionary(pair => pair.Key, pair => pair.Value);
            var failures = retainedStockCameraProjectionFailures.ToDictionary(pair => pair.Key, pair => pair.Value);
            var accepted = new List<PreparedParticleTrailMaterial>();
            var materialAddresses = new List<ConvertedObjectAddressIdentity>();
            foreach (var owner in owners)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!projections.TryGetValue(owner.Report, out var projection))
                {
                    if (failures.TryGetValue(owner.Report, out var reason))
                    {
                        inputResults.Add(new PreparedInputResolution(owner.Report, owner.MaterialId,
                            PreparedInputRole.ParticleTrailCamera, holdReason: reason));
                        continue;
                    }
                    try
                    {
                        trails.TryGetValue((owner.Member, owner.MaterialId), out var trail);
                        var particle = CurrentMonoParticleBodyStockProof.IsCandidate(owner.Report)
                            ? CurrentMonoParticleBodyStockProof.Read(source, owner.Report) : null;
                        native.TryGetValue(owner.Report, out var proof);
                        projection = PreparedRetainedStockCameraShader.Create(current, owner.Report, null, null, out var projected,
                            staticMonoTrail: trail as StaticMonoCameraArtifact, particleBody: particle,
                            playerTrail: trail as Original2021PlayerCameraArtifact, nativeProof: proof);
                        var projectionAddresses = new List<ConvertedObjectAddressIdentity>
                        {
                            new ConvertedObjectAddressIdentity(owner.Member, projection.PrivateShaderPathId, ConvertedAddressObjectClass.Shader)
                        };
                        // InitializeParticleTrailMaterials verifies both ends of the
                        // Material -> Shader reference, including service-free shaders
                        // first projected here before the general stock pass.
                        if (!addresses.Any(entry => entry.Identity.SerializedFile == owner.Member
                            && entry.Identity.PathId == owner.Report.ShaderPathId))
                            projectionAddresses.Add(new ConvertedObjectAddressIdentity(owner.Member, owner.Report.ShaderPathId, ConvertedAddressObjectClass.Shader));
                        // A generated saber trail can use this same depth projection via its descriptor,
                        // so publish every qualified material even when it has no particle renderer slot.
                        if (projection.DepthInput is { } depth)
                            foreach (long id in depth.MaterialPathIds)
                                if (!addresses.Any(entry => entry.Identity.SerializedFile == owner.Member && entry.Identity.PathId == id))
                                    projectionAddresses.Add(new ConvertedObjectAddressIdentity(owner.Member, id, ConvertedAddressObjectClass.Material));
                        current = projected.AddAddresses(projectionAddresses, cancellationToken, out var entries);
                        addresses.AddRange(entries); projections.Add(owner.Report, projection);
                        AddRetainedStockInputResolutions(inputResults, projection);
                    }
                    catch (Exception failure) when (failure is NotSupportedException || failure is InvalidDataException)
                    {
                        cancellationToken.ThrowIfCancellationRequested(); failures[owner.Report] = failure.Message;
                        AddInputResolutions(inputResults, owner.Report, PreparedInputRole.RetainedStockCamera, holdReason: failure.Message);
                        inputResults.Add(new PreparedInputResolution(owner.Report, owner.MaterialId,
                            PreparedInputRole.ParticleTrailCamera, holdReason: failure.Message));
                        continue;
                    }
                }
                if (projection.TextureOnlyReflection != null || (projection.Role != RetainedStockCameraShaderRole.OrdinaryCamera
                    && projection.Role != RetainedStockCameraShaderRole.StaticMonoParticleTrail
                    && projection.CurrentMonoParticleBody == null && !projection.IsNativeCameraCompanion))
                {
                    inputResults.Add(new PreparedInputResolution(owner.Report, owner.MaterialId, PreparedInputRole.ParticleTrailCamera,
                        holdReason: projection.TextureOnlyReflection != null
                            ? "Texture-only stock reflection requires a static MeshRenderer."
                            : "The retained stock projection has role " + projection.Role + "; particle camera sources require OrdinaryCamera."));
                    continue;
                }
                if (!addresses.Any(entry => entry.Identity.SerializedFile == owner.Member && entry.Identity.PathId == owner.MaterialId))
                    materialAddresses.Add(new ConvertedObjectAddressIdentity(owner.Member, owner.MaterialId, ConvertedAddressObjectClass.Material));
                accepted.Add(owner);
                inputResults.Add(new PreparedInputResolution(owner.Report, owner.MaterialId, PreparedInputRole.ParticleTrailCamera,
                    privateShader: projection.PrivateShaderPathId, privateShaderSha256: projection.PrivateShaderSha256));
            }
            if (materialAddresses.Count != 0)
            {
                current = current.AddAddresses(materialAddresses, cancellationToken, out var entries);
                addresses.AddRange(entries);
            }
            var result = WithNativeArchive(current, addresses);
            result.ParticleTrailMaterials = Array.AsReadOnly(accepted.ToArray());
            result.retainedStockCameraShaders = new ReadOnlyDictionary<ShaderConversionReport, PreparedRetainedStockCameraShader>(projections);
            result.retainedStockCameraProjectionFailures = new ReadOnlyDictionary<ShaderConversionReport, string>(failures);
            result.CompleteInputResolutions(inputResults);
            return result;
        }
    }

    public sealed partial class LoadedCurrentUrpForwardBundle
    {
        private readonly Dictionary<Material, PreparedParticleTrailMaterial> particleTrailMaterials = new Dictionary<Material, PreparedParticleTrailMaterial>();
        private readonly Dictionary<Material, ParticleTrailMaterialAssociation> particleTrailCopies = new Dictionary<Material, ParticleTrailMaterialAssociation>();
        private void InitializeParticleTrailMaterials()
        {
            foreach (var owner in Prepared.ParticleTrailMaterials)
            {
                var source = Get(owner.Member, owner.MaterialId) as Material;
                if (!source || source.shader != Get(owner.Member, owner.Report.ShaderPathId))
                    throw new ArgumentException("An exact particle Material/Shader getter differs from its prepared source.");
                particleTrailMaterials.Add(source, owner);
            }
        }
        private IDisposable RetainParticleTrailMaterialCopy(Material original, Material copy)
        {
            if (particleTrailCopies.ContainsKey(original))
                throw new ArgumentException("A particle copy must name its exact original loaded Material, not another clone.");
            if (!particleTrailMaterials.TryGetValue(original, out var owner)) return null;
            if (ContainsPreparedMaterial(copy)) throw new InvalidOperationException("This Material already has a prepared source/copy association.");
            var receipt = new ParticleTrailMaterialAssociation(owner, original, copy, () => particleTrailCopies.Remove(copy));
            particleTrailCopies.Add(copy, receipt); return receipt;
        }
    }
}
