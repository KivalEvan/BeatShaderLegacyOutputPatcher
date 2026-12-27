using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        /// <summary>True when this ordinary viewer requires exact stored/native Material owners for an optional AudioLink global texture.</summary>
        /// <remarks>The resource may remain natively absent. A live global still requires its original dimension, identity and submission lifetime;
        /// this supplies no audio producer, generated pixels, capture or depth resource.</remarks>
        public bool RequiresOptionalNativeGlobalTextureOwners
        {
            get
            {
                foreach (var input in Textures)
                    if (input.OptionalNativeGlobal) return true;
                return false;
            }
        }

        internal long[] OptionalNativeGlobalMaterialOwners;

        private static bool IsOptionalGlobalAudioInput(TextureInput input)
            => input.Name == "_AudioTexture" && input.Dimension == 2
                && !input.UsesCurrentCameraArrayDepth && input.CurrentCaptureArrayDepth == null;

        private static void ReadOptionalNativeGlobalTextures(PreviewMonoShaderContract contract, AssetTypeValueField tree,
            AssetsFileInstance assets, AssetsManager manager, Lazy<StoredMaterialOwner[]> storedOwners = null)
        {
            // AudioLink absence is an established optional input. Other missing resources
            // retain their existing producer contracts, including capture and camera depth.
            if (contract.Capture != null) return;
            var inputs = Array.FindAll(contract.Textures, IsOptionalGlobalAudioInput);
            if (inputs.Length == 0) return;
            try
            {
                var declared = new HashSet<string>(Items(Get(Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props")
                    .Select(property => Get(property, "m_Name").AsString), StringComparer.Ordinal);
                var candidates = inputs.Where(input => !declared.Contains(input.Name)
                    && !contract.Buffers.SelectMany(buffer => buffer.Fields).Any(field => !field.UnreadByProgram && !field.UnconsumedVarying
                        && (field.Name == input.Name + "_ST" || field.Name == input.Name + "_TexelSize"))).ToArray();
                if (candidates.Length == 0) return;
                var immutable = tree.Children.SingleOrDefault(field => field.FieldName == "m_NonModifiableTextures");
                if (immutable == null || immutable.IsDummy || Items(tree, "m_NonModifiableTextures").Count != 0) return;
                var owners = storedOwners?.Value ?? ReadStoredMaterialOwners(assets, manager, contract.Report.ShaderPathId);
                if (!HasStoredUnexposedInputAbsence(owners.Select(owner => owner.Tree).ToArray(),
                    new HashSet<string>(candidates.Select(input => input.Name), StringComparer.Ordinal), out _)) return;
                var qualified = owners.Select(owner => owner.PathId).ToArray();
                if (contract.StoredMaterialOwners != null) qualified = qualified.Intersect(contract.StoredMaterialOwners).ToArray();
                if (qualified.Length == 0) return;
                contract.OptionalNativeGlobalMaterialOwners = qualified;
                foreach (var input in candidates)
                {
                    input.OptionalNativeGlobal = true;
                    try { input.OptionalAudioFloatTexture = ReadOptionalAudioFloatTexture(tree, contract, input, assets.file.Metadata.UnityVersion); }
                    catch (Exception failure) when (failure is InvalidDataException || failure is NotSupportedException)
                    { input.OptionalAudioFloatTextureRejection = failure.Message; }
                }
            }
            // Read already qualified its existing Shader boundary. Missing optional
            // ownership/default evidence leaves that contract's prior policy intact.
            catch (InvalidDataException) { return; }
            catch (NotSupportedException) { return; }
        }

        private static void RequireStoredUnexposedInputAbsence(AssetTypeValueField[] owners, ISet<string> inputs)
            => Require(HasStoredUnexposedInputAbsence(owners, inputs, out string reason), reason);

        private static bool HasStoredUnexposedInputAbsence(AssetTypeValueField[] owners, ISet<string> inputs, out string reason)
        {
            reason = "Current-native-global diagnostics require exact stored Materials in the report member to prove absent authored values.";
            if (owners.Length == 0) return false;
            // A saved null entry is still an authored input. Only complete stored
            // absence permits the existing current-global/native-absence service.
            foreach (var owner in owners)
            {
                var saved = Get(owner, "m_SavedProperties");
                foreach (string bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }
                    .Where(name => saved.Children.Any(child => child.FieldName == name)))
                    foreach (var entry in Items(saved, bank))
                        if (inputs.Contains(Get(entry, "first").AsString))
                        {
                            reason = "A compiled unexposed input has an exact saved Material value; current global substitution is unavailable: " + Get(entry, "first").AsString;
                            return false;
                        }
            }
            reason = null;
            return true;
        }
    }
}
