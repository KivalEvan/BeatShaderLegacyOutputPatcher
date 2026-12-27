using System;
using ShaderConversion.Core;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using ShaderConversion;
using ShaderConversion.Experimental.OriginalDependencies;
using ShaderConversion.Unity;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using UnityEngine;
using UnityEngine.XR;

namespace AssetBundlePreview
{
    internal sealed class PreviewShaderRegistrationAttempt
    {
        private enum Stage
        {
            NotStarted,
            MappingIdentity,
            IdentityMapped,
            RendererMaterialHandoff,
            IdentityMappingFailed
        }

        private readonly PreviewLoadedBundle bundle;
        private readonly GameObject root;
        private Stage stage;

        internal PreviewShaderRegistrationAttempt(PreviewLoadedBundle bundle, GameObject root)
        {
            this.bundle = bundle ?? throw new ArgumentNullException(nameof(bundle));
            this.root = root ? root : throw new ArgumentNullException(nameof(root));
        }

        internal bool ProvesIdentityMappingFailureBeforeHandoff(PreviewLoadedBundle candidateBundle, GameObject candidateRoot)
            => stage == Stage.IdentityMappingFailed && ReferenceEquals(bundle, candidateBundle)
                && ReferenceEquals(root, candidateRoot);

        internal void BeginIdentityMapping(PreviewLoadedBundle candidateBundle, GameObject candidateRoot)
        {
            RequireOwnedCall(candidateBundle, candidateRoot);
            if (stage != Stage.NotStarted) throw new InvalidOperationException("Shader registration identity mapping was started more than once.");
            stage = Stage.MappingIdentity;
        }

        internal void CompleteIdentityMapping(PreviewLoadedBundle candidateBundle, GameObject candidateRoot)
        {
            RequireOwnedCall(candidateBundle, candidateRoot);
            if (stage != Stage.MappingIdentity) throw new InvalidOperationException("Shader registration identity mapping did not start.");
            stage = Stage.IdentityMapped;
        }

        internal void BeginRendererMaterialHandoff(PreviewLoadedBundle candidateBundle, GameObject candidateRoot)
        {
            RequireOwnedCall(candidateBundle, candidateRoot);
            if (stage != Stage.IdentityMapped) throw new InvalidOperationException("Renderer/material handoff began before identity mapping completed.");
            stage = Stage.RendererMaterialHandoff;
        }

        internal void RecordIdentityMappingFailure(PreviewLoadedBundle candidateBundle, GameObject candidateRoot)
        {
            RequireOwnedCall(candidateBundle, candidateRoot);
            if (stage != Stage.MappingIdentity) throw new InvalidOperationException("Only an active identity-mapping call can certify its failure stage.");
            stage = Stage.IdentityMappingFailed;
        }

        private void RequireOwnedCall(PreviewLoadedBundle candidateBundle, GameObject candidateRoot)
        {
            if (!ReferenceEquals(bundle, candidateBundle) || !ReferenceEquals(root, candidateRoot))
                throw new InvalidOperationException("Shader registration stage evidence belongs to another bundle or renderer root.");
        }
    }
}
