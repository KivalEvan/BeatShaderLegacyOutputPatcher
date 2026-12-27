using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderRegistration
    {
        private OwnedRootShaderScope sharedCurrentSourceScope;
        private readonly List<MeshlessStaticSource> meshlessStaticSources = new List<MeshlessStaticSource>();
        private bool meshlessRetirementRequested;

        internal void CaptureSharedCurrentSourceScope(OwnedRootShaderScope sourceScope)
        {
            if (sourceScope == null || sharedCurrentSourceScope != null || registeredRoot)
                throw new InvalidOperationException("Capture the exact prepared source scope once, before registration preparation.");
            sharedCurrentSourceScope = sourceScope;
        }

        private bool CaptureSharedMeshlessSource(GameObject root, MeshRenderer renderer, Material[] materials,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses)
        {
            if (!IsSharedCurrentForward || !renderer) return false;
            var filters = renderer.GetComponents<MeshFilter>();
            if (filters.Length > 1 || filters.Length == 1 && (!filters[0] || filters[0].sharedMesh)) return false;
            if (sharedCurrentSourceScope == null || sharedCurrentSourceScope.Root != root
                || !sharedCurrentSourceScope.Renderers.Contains(renderer) || materialPasses == null || materials.Length == 0)
                throw new NotSupportedException("A meshless static source needs its exact prepared root and Material owners.");
            var reports = new ShaderConversionReport[materials.Length];
            for (int slot = 0; slot < materials.Length; slot++)
            {
                var material = materials[slot];
                if (!material || !material.shader || !materialPasses.TryGetValue(material, out var family)
                    || family.Source != material || family.Contracts.Length != 1
                    || !sharedCurrentSourceScope.Mapping.TryGetValue(material.shader, out var report)
                    || !ReferenceEquals(report, family.Contracts[0].Report))
                    throw new NotSupportedException("A meshless static source lost its exact prepared Material/Shader/report association.");
                reports[slot] = report;
            }
            meshlessStaticSources.Add(new MeshlessStaticSource(root, renderer, materials, reports, filters.Length == 0 ? null : filters[0]));
            return true;
        }

        private void ValidateMeshlessStaticSources(bool beforeNativeCull)
        {
            if (meshlessStaticSources.Count == 0) return;
            sharedCurrentSourceScope.Validate();
            foreach (var source in meshlessStaticSources) source.Validate(beforeNativeCull);
        }

        private void RequireSafeMeshlessRetirement()
        {
            if (meshlessStaticSources.Count == 0) return;
            meshlessRetirementRequested = true;
            try
            {
                sharedCurrentSourceScope.ValidateForRetirement();
                foreach (var source in meshlessStaticSources) source.RequireSafeRetirement();
            }
            catch (NotSupportedException failure)
            {
                QuarantineSharedCurrentForward(failure);
                throw;
            }
        }

        private sealed class MeshlessStaticSource
        {
            internal readonly MeshRenderer Renderer;
            private readonly GameObject root, owner;
            private readonly Component[] components;
            private readonly MeshFilter meshFilter;
            private readonly Material[] materials;
            private readonly Shader[] shaders;
            private readonly ShaderConversionReport[] reports;
            private readonly List<Component> currentComponents = new List<Component>();
            private readonly List<Material> currentMaterials = new List<Material>();
            private readonly bool originalForceOff;
            private bool applied, ownsSuppression;
            internal bool Retired { get; private set; }
            private int beforeCullValidations, lastBeforeCullFrame = -1, lastServiceFrame = -1;
            private string failure;

            internal MeshlessStaticSource(GameObject root, MeshRenderer renderer, Material[] materials, ShaderConversionReport[] reports, MeshFilter meshFilter)
            {
                this.root = root; owner = renderer.gameObject; Renderer = renderer;
                this.meshFilter = meshFilter;
                this.materials = (Material[])materials.Clone(); this.reports = reports;
                shaders = materials.Select(material => material.shader).ToArray();
                components = renderer.GetComponents<Component>(); originalForceOff = renderer.forceRenderingOff;
                ValidateSource();
            }

            private void ValidateSource()
            {
                if (!root || !owner || !Renderer || Renderer.GetType() != typeof(MeshRenderer)
                    || Renderer.gameObject != owner
                    || Renderer.transform != root.transform && !Renderer.transform.IsChildOf(root.transform)
                    || components.Any(component => !component)
                    || components.Count(component => component is Renderer) != 1
                    || components.Any(component => component is TextMesh || component is CanvasRenderer)
                    || components.Count(component => component is MeshFilter) != (meshFilter ? 1 : 0)
                    || Renderer.GetComponents<MeshFilter>().Length != (meshFilter ? 1 : 0)
                    || meshFilter && (!ReferenceEquals(Renderer.GetComponent<MeshFilter>(), meshFilter) || meshFilter.sharedMesh)
                    || Renderer.additionalVertexStreams
                    || Renderer.enlightenVertexStream || Renderer.isPartOfStaticBatch)
                    throw new NotSupportedException("A meshless static owner acquired geometry, detached, or changed its exact source components; restore the source topology or destroy the affected owner before retirement.");
                Renderer.GetComponents(currentComponents);
                if (!currentComponents.SequenceEqual(components))
                    throw new NotSupportedException("A meshless static owner changed its exact component membership; restore it or destroy the owner before retirement.");
                Renderer.GetSharedMaterials(currentMaterials);
                if (currentMaterials.Count != materials.Length)
                    throw new NotSupportedException("A meshless static owner changed its complete prepared Material slots.");
                for (int slot = 0; slot < materials.Length; slot++)
                    if (!materials[slot] || !shaders[slot] || !ReferenceEquals(currentMaterials[slot], materials[slot])
                        || materials[slot].shader != shaders[slot])
                        throw new NotSupportedException("A meshless static owner changed its exact prepared Material or Shader identity.");
            }

            internal void Apply()
            {
                ValidateSource();
                if (applied || Renderer.forceRenderingOff != originalForceOff)
                    throw new NotSupportedException("Meshless static suppression changed before the prepared owner acquired it.");
                applied = true; ownsSuppression = true; Renderer.forceRenderingOff = true;
            }

            internal void MaintainSuppression() { if (Renderer) Renderer.forceRenderingOff = true; }

            internal void Validate(bool beforeNativeCull)
            {
                if (applied && (!Renderer || !Renderer.forceRenderingOff)) ownsSuppression = false;
                try
                {
                    if (failure != null) throw new NotSupportedException(failure);
                    ValidateSource();
                    if (!applied || Retired || !Renderer.forceRenderingOff)
                        throw new NotSupportedException("A meshless static source lost its owned stock-draw suppression.");
                    if (beforeNativeCull) { beforeCullValidations++; lastBeforeCullFrame = Time.frameCount; }
                    else lastServiceFrame = Time.frameCount;
                }
                catch (NotSupportedException rejection)
                {
                    failure = failure ?? rejection.Message; MaintainSuppression(); throw;
                }
            }

            internal void RequireSafeRetirement()
            {
                if (Retired || !Renderer) return;
                ValidateSource();
            }

            internal void Retire()
            {
                if (Retired) return;
                if (applied && ownsSuppression && Renderer && Renderer.forceRenderingOff)
                    Renderer.forceRenderingOff = originalForceOff;
                ownsSuppression = false; Retired = true;
            }

            internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
            {
                ["RendererId"] = Renderer ? Renderer.GetInstanceID() : 0,
                ["RegistrationRootId"] = root ? root.GetInstanceID() : 0,
                ["NullMeshFilterId"] = meshFilter ? meshFilter.GetInstanceID() : 0,
                ["ComponentIds"] = components.Select(component => component ? component.GetInstanceID() : 0).ToArray(),
                ["MaterialIds"] = materials.Select(material => material ? material.GetInstanceID() : 0).ToArray(),
                ["ShaderIds"] = shaders.Select(shader => shader ? shader.GetInstanceID() : 0).ToArray(),
                ["SourceReports"] = reports.Select(report => new { report.SerializedFile, report.ShaderPathId }).ToArray(),
                ["OriginalForceRenderingOff"] = originalForceOff,
                ["Suppressed"] = Renderer && Renderer.forceRenderingOff, ["OwnsSuppressionRestoration"] = ownsSuppression,
                ["BeforeNativeCullValidationCount"] = beforeCullValidations, ["LastBeforeNativeCullFrame"] = lastBeforeCullFrame,
                ["LastServiceValidationFrame"] = lastServiceFrame, ["Retired"] = Retired, ["Error"] = failure,
                ["GeometrySupplied"] = false, ["DrawSupplied"] = false, ["ShaderInputsFulfilled"] = false,
                ["Policy"] = "Exact prepared MeshRenderer with no MeshFilter component, or with its exact original MeshFilter whose sharedMesh is null. No mesh, shader draw or input is supplied. A later non-null sharedMesh or changed MeshFilter rejects and requires re-registration."
            };
        }
    }
}
