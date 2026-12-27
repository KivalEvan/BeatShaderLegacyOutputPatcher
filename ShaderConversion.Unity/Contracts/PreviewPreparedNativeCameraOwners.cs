using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMaterialPassFamily
    {
        private PreparedBundleSource preparedNativeCameraSource;

        internal PreviewMaterialPassFamily WithPreparedNativeCameraOwners(PreparedBundleSource source, ShaderConversionReport report)
        {
            if (source?.Graph == null || !ReferenceEquals(Report, report))
                throw new ArgumentException("Prepared camera ownership requires its exact complete graph source and report.");
            source.Shader(report);
            var copy = (PreviewMaterialPassFamily)MemberwiseClone();
            copy.preparedNativeCameraSource = source;
            return copy;
        }

        internal PreviewMaterialPassSet ResolvePreparedNativeCamera(Material source, PreparedMaterialSourceOwner owner,
            Func<string, long, UnityEngine.Object> getter, PreviewMaterialColorCopy colorCopy)
        {
            if (preparedNativeCameraSource == null || owner == null || getter == null
                || !preparedNativeCameraSource.NativeMaterialOwners(Report).Any(candidate => ReferenceEquals(candidate, owner)))
                throw new ArgumentException("Resolve the camera through its exact retained graph Material identity.");
            colorCopy?.Validate();
            var original = colorCopy?.Original ?? source;
            var shader = getter(owner.Shader.MemberId, owner.Shader.PathId) as Shader;
            if (!original || !shader || original.shader != shader)
                throw new System.IO.InvalidDataException("Prepared graph camera lost its independent original Shader identity.");
            UnityEngine.Object Get(long id)
            {
                if (getter(owner.Shader.MemberId, owner.Shader.PathId) != shader)
                    throw new System.IO.InvalidDataException("Prepared graph camera Shader ownership changed.");
                return getter(owner.Material.MemberId, id);
            }
            if (Get(owner.Material.PathId) != original)
                throw new System.IO.InvalidDataException("Prepared graph camera Material ownership changed.");
            return Resolve(source, Get, colorCopy, owner.Material.PathId, owner.Material.MemberId,
                getStoredShader: id => getter(owner.Shader.MemberId, id));
        }

        private void BindPreparedNativeCameraOwners(PreviewMonoShaderContract[] contracts, string member, long? pathId)
        {
            if (preparedNativeCameraSource == null) return;
            var owners = preparedNativeCameraSource.NativeMaterialOwners(Report).Where(owner => owner.Material.MemberId == member).ToArray();
            var selected = pathId.HasValue ? owners.SingleOrDefault(owner => owner.Material.PathId == pathId.Value) : null;
            if (selected == null)
                throw new System.IO.InvalidDataException("Prepared camera selection has no exact retained graph Material owner.");
            if (selected.Material.MemberId != selected.Shader.MemberId
                && contracts.Any(contract => contract.StaticCameraInputOwners != null || contract.NativeCameraUnexposedInputs != null || contract.RequiresOptionalNativeGlobalTextureOwners))
                throw new NotSupportedException("Unexposed camera inputs require the Material member covered by their serialized absence proof.");
            var ids = owners.Select(owner => owner.Material.PathId).ToArray();
            foreach (var contract in contracts) contract.StoredMaterialOwners = ids;
        }
    }
}
