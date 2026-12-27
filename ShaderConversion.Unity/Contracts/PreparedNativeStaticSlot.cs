using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // A proved untagged camera companion in the same complete array as native URP capture.
    // Only the private Material is published; its original converted Shader and queue stay native.
    internal sealed class PreparedNativeStaticSlot : INativeMeshInputReceipt
    {
        private readonly OwnedRootShaderScope scope;
        private readonly Material[] sources;
        private readonly Shader[] shaders;
        private readonly PreviewMonoShaderContract sourceContract;
        private readonly PreparedNamedCaptureSlot capture;
        internal readonly MeshRenderer Renderer;
        internal readonly int Slot;
        internal readonly Material Source;
        internal readonly Shader SourceShader;
        internal readonly PreviewMonoShaderContract Contract;
        internal readonly string[] Tags = { "" }, SourceLightModes = { "" };
        internal NativeAuthoredCameraProfile SourceProfile => sourceContract.NativeAuthoredCamera;

        private PreparedNativeStaticSlot(OwnedRootShaderScope scope, MeshRenderer renderer, Material[] sources,
            int slot, PreviewMonoShaderContract sourceContract, PreviewMonoShaderContract contract, PreparedNamedCaptureSlot capture)
        {
            this.scope = scope; Renderer = renderer; this.sources = (Material[])sources.Clone();
            shaders = sources.Select(material => material ? material.shader : null).ToArray();
            Slot = slot; Source = sources[slot]; SourceShader = Source.shader;
            this.sourceContract = sourceContract; Contract = contract; this.capture = capture;
        }

        internal static PreviewMaterialPassSet Bind(OwnedRootShaderScope scope, MeshRenderer renderer, Material[] sources,
            int slot, PreviewMaterialPassSet family, PreparationArchive originalBytes, PreparedNamedCaptureSlot capture,
            PreviewNativeVertexInputInheritance inputs)
        {
            if (scope == null || !renderer || renderer.GetType() != typeof(MeshRenderer) || sources == null
                || slot < 0 || slot >= sources.Length || !sources[slot] || family?.Source != sources[slot]
                || family.Contracts.Length != 1 || capture == null || capture.Renderer != renderer
                || capture.Owner.Prepared.Shader.SceneColorSource != PreviewSceneColorSource.UrpOpaqueTexture)
                throw new NotSupportedException("A native stock companion needs its exact complete static array and proved URP capture sibling.");
            var source = family.Contracts[0];
            RequireRole(source, sources[slot]);
            source.NativeAuthoredCamera.Validate(source, sources[slot]);
            var contract = inputs.Apply(originalBytes, source);
            // Retain the original source/getter/tint profile; native stock owns submission.
            contract.NativeAuthoredCamera = null;
            var owner = new PreparedNativeStaticSlot(scope, renderer, sources, slot, source, contract, capture);
            contract.PreparedNativeStaticSlot = owner;
            contract.NullableSourceOwnerValidation = owner.ValidateSource;
            owner.ValidateSource();
            return new PreviewMaterialPassSet(family.Source, new[] { contract });
        }

        private static void RequireRole(PreviewMonoShaderContract contract, Material source)
        {
            if (contract?.NativeAuthoredCamera == null || !source || !source.shader || source.enableInstancing
                || contract.CurrentMonoLineDepth != null || contract.Capture != null || contract.PreparedNamedCaptureMaterial != null
                || contract.CurrentUrpForward != null || contract.ParticleRole != null || contract.SubshaderIdentity != null
                || contract.ConsumerSubshaderOwnership != null || contract.PassIndex != 0 || contract.PrimaryPassCount != 1
                || !string.IsNullOrEmpty(contract.LightMode)
                || !(string.IsNullOrEmpty(contract.AuthoredFallback) || string.Equals(contract.AuthoredFallback, "False", StringComparison.OrdinalIgnoreCase))
                || contract.NativeAuthoredCamera.ManualPrimarySelection != null
                || contract.NativeAuthoredCamera.SubmissionShader != source.shader
                || contract.NativeAuthoredCamera.SubmissionLightModeTagName != "LightMode"
                || contract.AuthoredSubshaderPassCounts == null || contract.AuthoredSubshaderPassCounts.Length != 1
                || contract.AuthoredSubshaderPassCounts[0] != 1 || contract.SerializedPassTypes == null
                || contract.SerializedPassTypes.Length != 1 || contract.SerializedPassTypes[0] != 0
                || contract.NativeAuthoredMaterialOwnerFamily?.OwnsNativeAuthoredMaterialContract(contract) != true
                || !PreviewMonoShaderContract.IsNativeAuthoredMaterialGroups(contract)
                || !PreviewMonoBindings.CanUseNativeStaticRendererLayout(contract))
                throw new NotSupportedException("A mixed URP array companion needs its separately proved sole untagged native-authored camera role, without fallback or another producer.");
        }

        internal bool Owns(PreviewMonoShaderContract contract)
            => ReferenceEquals(contract, Contract) && ReferenceEquals(contract.PreparedNativeStaticSlot, this);

        internal void ValidateSource()
        {
            capture.ValidateSource(); RequireRole(sourceContract, Source);
            SourceProfile.Validate(sourceContract, Source);
            if (!scope.Root || !Renderer || !scope.Renderers.Contains(Renderer) || capture.Renderer != Renderer
                || capture.Owner.Prepared.Shader.SceneColorSource != PreviewSceneColorSource.UrpOpaqueTexture
                || Renderer.transform != scope.Root.transform && !Renderer.transform.IsChildOf(scope.Root.transform)
                || Renderer.HasPropertyBlock() || sources[Slot] != Source || Source.shader != SourceShader
                || !scope.Mapping.TryGetValue(SourceShader, out var report) || !ReferenceEquals(report, Contract.Report)
                || !Owns(Contract) || Contract.NativeAuthoredCamera != null || Contract.Capture != null
                || Contract.NativeVertexInputInheritance?.Matches(Contract) != true
                || !SourceShader.isSupported || SourceShader.subshaderCount != 1 || SourceShader.GetPassCountInSubshader(0) != 1
                || SourceShader.passCount != 1 || !string.IsNullOrEmpty(SourceShader.FindPassTagValue(0, new ShaderTagId("LightMode")).name))
                throw new NotSupportedException("The native stock companion lost its complete source array, sole active pass, input ABI or exact prepared owner.");
            for (int slot = 0; slot < sources.Length; slot++)
            {
                var material = sources[slot];
                if (!ReferenceEquals(material, null) && (!material || !shaders[slot]
                    || material.shader != shaders[slot] || !scope.Mapping.ContainsKey(shaders[slot])))
                    throw new NotSupportedException("The mixed native array lost an original Material/Shader/report owner.");
            }
            var filter = Renderer.GetComponent<MeshFilter>();
            var mesh = filter ? filter.sharedMesh : null;
            // Only the certified static slot uses Unity's native missing-Color
            // binding. Never synthesize a color or replace a separate stream.
            var nativeColor = mesh && !mesh.HasVertexAttribute(VertexAttribute.Color)
                && !Renderer.additionalVertexStreams && !Renderer.enlightenVertexStream && !Renderer.isPartOfStaticBatch;
            NativeAuthoredCameraRole.RequireMesh(mesh, sourceContract, nativeColor ? this : null);
        }

        bool INativeMeshInputReceipt.RetainsMissing(VertexAttribute attribute) => attribute == VertexAttribute.Color;

        void INativeMeshInputReceipt.Validate(Mesh mesh, PreviewMonoShaderContract contract)
        {
            if (!ReferenceEquals(contract, sourceContract) || !Owns(Contract)
                || !Renderer.TryGetComponent<MeshFilter>(out var filter) || filter.sharedMesh != mesh)
                throw new NotSupportedException("The native capture companion lost the original mesh or source pass.");
        }

        internal void ValidateCarrier(Material material)
        {
            ValidateSource();
            if (!material || material == Source || material.shader != SourceShader || material.renderQueue != Source.renderQueue
                || material.enableInstancing || !material.IsKeywordEnabled(SupportContract.Keyword)
                || !material.IsKeywordEnabled("STEREO_INSTANCING_ON")
                || material.GetShaderPassEnabled("") != Source.GetShaderPassEnabled("")
                || new[] { "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON" }
                    .Any(keyword => material.IsKeywordEnabled(keyword) || Shader.IsKeywordEnabled(keyword)))
                throw new NotSupportedException("The native stock companion lost its exact private Material, original queue or non-object-instanced SPI selection.");
        }
    }
}
