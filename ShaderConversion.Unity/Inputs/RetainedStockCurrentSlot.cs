using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    internal sealed class RetainedStockCurrentSlot
    {
        internal readonly RetainedStockCurrentPublication Publication;
        internal readonly PreviewCurrentUrpForwardInputs Inputs;
        internal readonly RuntimeBufferPlan[] CameraPlans;
        private readonly LegacyNativePerDrawServices.PreparedOwnedReflection reflectionInputs;
        private readonly PreparedRegistrationValidation validation = new PreparedRegistrationValidation();
        private Color? ownedColor;
        private PinnedStockCaptureReflectionProducer.Observation reflection;
        internal bool IsReleased { get; private set; }
        internal bool RequiresReflectionInputs => Publication.Contract.CurrentUrpForward.RequiresReflectionInputs;
        internal bool Active => !Publication.Helper.IsRetired && Publication.Original.Source && Publication.Original.Source.enabled
            && Publication.Original.Source.gameObject.activeInHierarchy && !Publication.Original.AuthoredForceOff;
        internal RetainedStockCurrentSlot(RetainedStockCurrentPublication publication, PreparedShaderValidationPolicy policy)
        {
            Publication = publication; publication.Seal();
            reflectionInputs = publication.Helper.PrepareCurrentReflection(publication);
            var contract = publication.Contract;
            if (publication.Use.Projection.Head.UsesStructuralCameraTime)
            {
                // Typed proof owns the only consumed source time word. The existing
                // camera-phase producer supplies actual Unity time at that address.
                var bank = contract.Buffers.Single(value => value.Name == SupportContract.Camera128);
                if (bank.Bytes != 128 || bank.Fields.Length != 1 || bank.Fields[0].Name != "_Time" || bank.Fields[0].Offset != 0
                    || bank.Fields[0].Components != 4 || bank.Fields[0].Rows != 0 || bank.Fields[0].Type != 0 || bank.Fields[0].ArraySize != 0)
                    throw new NotSupportedException("Retained current time has another source-proved field schema.");

            }
            CameraPlans = publication.Mono ? publication.Use.Projection.MonoCameraPlans : publication.Use.Projection.HeadCameraPlans;
            Inputs = new PreviewCurrentUrpForwardInputs(publication.Helper.Renderer, publication.Slot,
                publication.Use.Source, publication.Copy, contract, publication);
            Inputs.SetPreparedValidationState(validation); validation.Approve(policy);
        }
        internal IEnumerable<GraphicsBuffer> Buffers => Inputs.Buffers;
        internal void BeforeCull(Camera camera, SceneLightSnapshot lights)
        {
            if (!Active) return;
            reflectionInputs.BeginCamera();
            Publication.RequireLive(); Publication.Use.ValidateLiveSelection();
            if (validation.RequiresStructuralValidation) Publication.Validate();
            Inputs.ValidateStructuralBeforeCull(camera, lights);
        }
        internal void Record(UniversalCameraData camera, UniversalLightData lights, UniversalShadowData shadows)
        {
            if (!Active) return;
            Publication.RequireCamera(camera);
            Inputs.Record(camera, lights, shadows);
        }
        internal void Upload(CommandBuffer command, UniversalCameraData camera, bool flipped)
        {
            if (!Active) return;
            Publication.RequireCamera(camera);
            if (!ownedColor.HasValue && Publication.Use.Source.HasProperty("_Color"))
                Publication.SetColor(Publication.Use.Source.GetColor("_Color"));
            Inputs.Upload(command, camera, flipped); Inputs.Queued();
        }
        internal void ObserveReflection(PinnedStockCaptureReflectionProducer.Observation observation)
        { reflection = observation.IsValid ? observation : throw new ArgumentNullException(nameof(observation)); }
        internal void ValidateRaster(UniversalCameraData camera, bool flipped)
        {
            if (!Active) return;
            Publication.RequireCamera(camera); Publication.Use.ValidateLiveSelection();
            reflectionInputs.ValidateRaster(camera);
            if (!reflection.IsValid) throw new NotSupportedException("Retained current has no actual native stock reflection query receipt.");
            reflection.RequireCamera(camera); Inputs.ValidateRaster(camera, flipped);
        }
        internal void ApplyOwnedColor(Color color)
        {
            Publication.Use.CanUseOwnedColor(); Publication.SetColor(color);
            ownedColor = Publication.Copy.GetColor("_Color");
        }
        // Called only AFTER this view's executed retained native fence frontier.
        internal void Retire() { Inputs.Retire(); }
        internal void PumpRelease() { if (!IsReleased) IsReleased = Inputs.TryRelease(); }
    }
}
