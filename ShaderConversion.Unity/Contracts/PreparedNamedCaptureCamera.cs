using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using static ShaderConversion.Unity.PreviewMonoShaderContract;
using Buffer = ShaderConversion.Unity.PreviewMonoShaderContract.Buffer;
using Field = ShaderConversion.Unity.PreviewMonoShaderContract.Field;

namespace ShaderConversion.Unity
{
    internal sealed class PreparedNamedCaptureCameraClosure
    {
        internal readonly CurrentNamedCaptureCameraProof Proof;
        private PreparedNamedCaptureCameraClosure(CurrentNamedCaptureCameraProof proof) { Proof = proof; }
        internal static PreparedNamedCaptureCameraClosure BindProjection(CurrentNamedCaptureCameraProof proof,
            ShaderConversionReport report, OriginalPrivateShaderProjection projection)
        {
            if (proof == null) return null;
            if (!ReferenceEquals(proof.Report, report) || proof.SourceShaderSha256 != projection.SourceSha256
                || proof.PrivateShaderSha256 != projection.PrivateSha256)
                throw new NotSupportedException("Current capture camera proof belongs to another exact original/private Shader projection.");
            return new PreparedNamedCaptureCameraClosure(proof);
        }
        internal bool Supplies(Buffer bank)
        {
            var plan = Proof.Banks.SingleOrDefault(value => value.BindingName == bank.Name);
            if (plan == null) return false;
            RequireBank(bank, plan, false); return true;
        }
        internal PreparedNamedCaptureCameraBinding Bind(PreviewMonoShaderContract contract) => new PreparedNamedCaptureCameraBinding(this, contract);
        internal void Validate(PreviewMonoShaderContract contract)
        {
            if (contract?.PreparedNamedCaptureSlot?.Validation.RequiresStructuralValidation == false) return;
            var owner = contract?.PreparedNamedCaptureMaterial;
            if (owner == null || !ReferenceEquals(contract.Report, Proof.Report)
                || !ReferenceEquals(owner.Prepared.Shader.CurrentCameraClosure, this)
                || owner.Prepared.Shader.SourceShaderSha256 != Proof.SourceShaderSha256
                || owner.Prepared.Shader.PrivateShaderSha256 != Proof.PrivateShaderSha256
                || contract.PreparedNamedCaptureSlot == null || contract.PassIndex != 0 || contract.PrimaryPassCount != contract.Capture?.DerivativePassCount
                || !HasNullableStaticCaptureGroups(contract) || !OwnsCapture(contract, owner)
                || contract.Capture.TextureDimension != Proof.CaptureTextureDimension)
                throw new NotSupportedException("Current capture camera lost its exact source/private/slot/sole named Texture2D role.");
            owner.Validate();
            ValidateOverrides(contract, owner);
        }
        // Requires the exact prepared slot's fresh ValidateSource in this callback-free read prefix.
        internal void ValidateAfterSource(PreviewMonoShaderContract contract)
        {
            if (contract?.PreparedNamedCaptureSlot?.Validation.RequiresStructuralValidation == false) return;
            var owner = contract?.PreparedNamedCaptureMaterial;
            if (owner == null || !ReferenceEquals(contract.Report, Proof.Report)
                || !ReferenceEquals(owner.Prepared.Shader.CurrentCameraClosure, this)
                || owner.Prepared.Shader.SourceShaderSha256 != Proof.SourceShaderSha256
                || owner.Prepared.Shader.PrivateShaderSha256 != Proof.PrivateShaderSha256
                || contract.PreparedNamedCaptureSlot == null || contract.PassIndex != 0 || contract.PrimaryPassCount != contract.Capture?.DerivativePassCount
                || !OwnsCapture(contract, owner) || contract.Capture.TextureDimension != Proof.CaptureTextureDimension)
                throw new NotSupportedException("Current capture camera lost its exact source/private/slot/sole named Texture2D role.");
            ValidateOverrides(contract, owner);
        }
        private bool OwnsCapture(PreviewMonoShaderContract contract, LoadedNamedCaptureMaterial owner)
            => contract.Capture?.Named == true || Proof.UrpOpaqueUnnamedCapture && contract.UsesNativeUrpSceneColor
                && owner.Prepared.Shader.OwnsInitialCapture(contract);
        private void ValidateOverrides(PreviewMonoShaderContract contract, LoadedNamedCaptureMaterial owner)
        {
            foreach (var bank in contract.Buffers) Supplies(bank);
            foreach (string name in Proof.Banks.Select(bank => bank.BindingName).Concat(new[] { "UnityStereoGlobals" }))
                if (owner.HasSourceBufferOverride(contract, name))
                    throw new NotSupportedException("Current capture camera cannot replace an original Material buffer override: " + name + ".");
            foreach (var field in Proof.Banks.SelectMany(bank => bank.Parameters))
                if (owner.Source.HasProperty(field.Semantic))
                    throw new NotSupportedException("Current capture camera cannot replace an authored Material field: " + field.Semantic + ".");
        }
        internal static void RequireBank(Buffer bank, RuntimeBufferPlan plan, bool complete)
        {
            if (bank.Bytes != plan.ByteSize || bank.Fields.Length == 0 || bank.Fields.Select(field => field.Name).Distinct(StringComparer.Ordinal).Count() != bank.Fields.Length
                || complete && bank.Fields.Length != plan.Parameters.Count || bank.Fields.Any(field => plan.Parameters.Count(parameter => Same(field, parameter)) != 1))
                throw new NotSupportedException("Current capture camera declaration differs from its exact compatible occurrence layout.");
        }
        private static bool Same(Field field, RuntimeBufferParameter parameter) => field.Name == parameter.Semantic
            && field.Offset == parameter.ByteOffset && field.Type == (int)parameter.NumericType && field.Components == parameter.ComponentCount
            && field.Rows == parameter.MatrixRows && field.Count == parameter.ArrayCount && field.ArraySize == parameter.ArrayCount;
    }

    internal sealed class PreparedNamedCaptureCameraBinding
    {
        private readonly PreparedNamedCaptureCameraClosure closure;
        private readonly PreviewMonoShaderContract contract;
        internal readonly IReadOnlyList<Buffer> AllBanks;
        private readonly bool canonicalUrpPackedGrab;
        internal bool CorrectPackedGrabProjectionFlip => canonicalUrpPackedGrab && contract.PreparedNamedCaptureSlot.RetainedPublication != null;
        private readonly MaterialPropertyBlock rendererBlock = new MaterialPropertyBlock(), slotBlock = new MaterialPropertyBlock();
        private readonly int[] propertyIds, bufferIds;
        internal PreparedNamedCaptureCameraBinding(PreparedNamedCaptureCameraClosure closure, PreviewMonoShaderContract contract)
        {
            this.closure = closure; this.contract = contract; closure.Validate(contract);
            // For the retained static route the publication attaches after this
            // binding is created. Do not cache the absence of that live owner here.
            canonicalUrpPackedGrab = closure.Proof.CanonicalPackedGrabOrientation && contract.UsesNativeUrpSceneColor
                && contract.Capture.Named && contract.Capture.TextureDimension == 2;
            AllBanks = Array.AsReadOnly(closure.Proof.Banks.Select(plan =>
            {
                var actual = contract.Buffers.SingleOrDefault(bank => bank.Name == plan.BindingName);
                if (actual != null) PreparedNamedCaptureCameraClosure.RequireBank(actual, plan, false);
                var fields = plan.Parameters.Select(parameter => actual?.Fields.SingleOrDefault(field => field.Name == parameter.Semantic)
                    ?? new Field { Name = parameter.Semantic, Offset = parameter.ByteOffset, Type = (int)parameter.NumericType,
                        Components = parameter.ComponentCount, Rows = parameter.MatrixRows, Count = parameter.ArrayCount, ArraySize = parameter.ArrayCount }).ToArray();
                return new Buffer { Name = plan.BindingName, Bytes = plan.ByteSize, CommonBytes = plan.ByteSize,
                    Fields = fields, RequiredKeywords = new HashSet<string>(StringComparer.Ordinal) };
            }).ToArray());
            propertyIds = closure.Proof.Banks.SelectMany(bank => bank.Parameters).Select(field => field.Semantic)
                .Distinct(StringComparer.Ordinal).Select(Shader.PropertyToID).ToArray();
            bufferIds = closure.Proof.Banks.Select(bank => bank.BindingName).Concat(new[] { "UnityStereoGlobals" })
                .Distinct(StringComparer.Ordinal).Select(Shader.PropertyToID).ToArray();
        }
        internal bool Supplies(Buffer bank) => closure.Supplies(bank);
        internal void Validate(PreviewMonoShaderContract current, Material copy = null)
        {
            if (!contract.PreparedNamedCaptureSlot.Validation.RequiresStructuralValidation) return;
            if (!ReferenceEquals(current, contract)) throw new NotSupportedException("Current capture camera binding belongs to another contract.");
            closure.Validate(contract); contract.PreparedNamedCaptureSlot.ValidateSource();
            ValidateRendererAndCopy(copy);
        }
        // Requires this binding's exact slot source to have been validated in this callback-free read prefix.
        internal void ValidateAfterSource(PreviewMonoShaderContract current, Material copy = null)
        {
            if (!contract.PreparedNamedCaptureSlot.Validation.RequiresStructuralValidation) return;
            if (!ReferenceEquals(current, contract)) throw new NotSupportedException("Current capture camera binding belongs to another contract.");
            closure.ValidateAfterSource(contract);
            ValidateRendererAndCopy(copy);
        }
        private void ValidateRendererAndCopy(Material copy)
        {
            var slot = contract.PreparedNamedCaptureSlot;
            slot.Renderer.GetPropertyBlock(rendererBlock); slot.Renderer.GetPropertyBlock(slotBlock, slot.Slot);
            var effective = slotBlock.isEmpty ? rendererBlock : slotBlock;
            if (propertyIds.Any(effective.HasProperty) || bufferIds.Any(effective.HasConstantBuffer))
                throw new NotSupportedException("Current capture camera has a consumed or ambiguous renderer/slot camera override; original blocks remain untouched.");
            foreach (var bank in AllBanks) PreparedNamedCaptureCameraClosure.RequireBank(bank,
                closure.Proof.Banks.Single(plan => plan.BindingName == bank.Name), true);
            if (copy && (copy.shader != contract.PreparedNamedCaptureSlot.Owner.PrivateShader || copy.enableInstancing
                || !copy.IsKeywordEnabled(SupportContract.Keyword) || !copy.IsKeywordEnabled("STEREO_INSTANCING_ON")
                || new[] { "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON" }
                    .Any(keyword => copy.IsKeywordEnabled(keyword) || Shader.IsKeywordEnabled(keyword))))
                throw new NotSupportedException("Current capture camera requires its exact owned non-object-instanced compatibility SPI copy.");
        }
    }
}
