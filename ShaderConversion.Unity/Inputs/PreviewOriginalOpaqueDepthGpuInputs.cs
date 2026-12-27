using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    // One acquired owner, one private Material and one persistent bank per complete
    // original layout. No source Shader/Material/global bank is mutated.
    internal sealed class PreviewOriginalOpaqueDepthGpuInputs
    {
        private sealed class Bank
        {
            internal OriginalSpsSourceBuffer Source;
            internal int Id;
            internal string BindingName;
            internal Vector4[] Words;
            internal GraphicsBuffer Gpu;
            internal GraphicsBufferHandle Handle;
        }
        private readonly PreviewOriginalOpaqueDepthOwner owner;
        private readonly PreviewOriginalOpaqueDepthFrameInputs inputs;
        private readonly PreviewOriginalOpaqueDepthNativeStereoInputs nativeStereo;
        private readonly List<Bank> banks = new List<Bank>();
        private Material material;
        private bool retired, released;
        private int lastQueuedFrame = -1, lastSubmittedFrame = -1, uploads, submissions;
        private int sourceCrc, privateCrc;
        private PreviewOriginalOpaqueDepthFrameInputs.Snapshot uploaded;
        private PreviewOriginalOpaqueDepthSemanticSelection.Frame selected;
        internal int LastSubmittedFrame => lastSubmittedFrame;

        internal PreviewOriginalOpaqueDepthGpuInputs(PreviewOriginalOpaqueDepthOwner owner)
        {
            this.owner = owner ?? throw new ArgumentNullException(nameof(owner));
            // Complete unsupported native inputs reject before the first GPU allocation.
            inputs = new PreviewOriginalOpaqueDepthFrameInputs(owner);
            if (owner.Programs.NativeStereo != null) nativeStereo = new PreviewOriginalOpaqueDepthNativeStereoInputs(owner);
            foreach (var source in owner.Programs.VertexBuffers)
            {
                if (owner.Programs.NativeStereo?.Register == source.Register) continue;
                var aliases = owner.Programs.BufferAliases.Where(alias => alias.SourceLayout.LayoutId == source.Layout.LayoutId).ToArray();
                if (aliases.Length > 1 || source.Layout.ByteSize <= 0 || source.Layout.ByteSize % 16 != 0 || source.Layout.ByteSize > 65536)
                    throw new NotSupportedException("Original depth has no unique bounded native bank binding.");
                string binding = aliases.Length == 1 ? aliases[0].BindingName : source.Layout.SourceBufferName;
                banks.Add(new Bank { Source = source, BindingName = binding, Id = Shader.PropertyToID(binding), Words = new Vector4[source.Layout.ByteSize / 16] });
            }
            if (banks.Select(bank => bank.BindingName).Distinct(StringComparer.Ordinal).Count() != banks.Count)
                throw new NotSupportedException("Original depth native bindings alias different complete source banks.");
        }
        internal void Initialize()
        {
            if (material || retired) throw new InvalidOperationException("Initialize one acquired original depth owner once.");
            if (!SystemInfo.supportsInstancing || !SystemInfo.supportsRenderTargetArrayIndexFromVertexShader || SystemInfo.supportsMultiview)
                throw new NotSupportedException("Original depth requires native vertex-layer SPI instancing; multiview is another original selector.");
            owner.Validate();
            material = new Material(owner.DepthShader);
            material.name = "Controlled original-VS opaque depth"; material.hideFlags = HideFlags.HideAndDontSave;
            PrepareMaterial();
            foreach (var bank in banks)
            {
                bank.Gpu = new GraphicsBuffer(GraphicsBuffer.Target.Constant, bank.Words.Length, 16);
                Bind(bank);
            }
            ValidateBindings();
        }

        private void PrepareMaterial()
        {
            material.CopyPropertiesFromMaterial(owner.Material);
            if (material.shader != owner.DepthShader || material == owner.Material || material.rawRenderQueue != owner.Material.rawRenderQueue
                || material.renderQueue != owner.EffectiveQueue)
                throw new NotSupportedException("Private depth Material lost the exact private Shader or original opaque queue.");
            material.enableInstancing = false;
            PreviewOriginalOpaqueDepthSemanticSelection.ConfigurePrivateKeywords(owner, material);
            material.SetShaderPassEnabled(PreviewMonoShaderContract.OriginalOpaqueDepthTag, true);
            nativeStereo?.ValidateMaterial(material);
        }
        private void Bind(Bank bank)
        {
            material.SetConstantBuffer(bank.Id, bank.Gpu, 0, bank.Source.Layout.ByteSize);
            bank.Handle = material.GetConstantBuffer(bank.BindingName);
            if (bank.Handle.Equals(default(GraphicsBufferHandle)))
                throw new NotSupportedException("Original depth private bank binding was not retained: " + bank.BindingName);
        }
        internal void ImportBuffers(RenderGraph graph, List<BufferHandle> destination)
        {
            ValidateBindings();
            foreach (var bank in banks) destination.Add(graph.ImportBuffer(bank.Gpu));
        }
        internal Material PrivateMaterial => material;
        internal bool UsesNativeStereoViewBuffer => nativeStereo != null;
        internal void ValidateNativeStereoInputs(UniversalCameraData camera)
        {
            if (nativeStereo == null) throw new NotSupportedException("This depth plan retains its private CPU stereo bank.");
            nativeStereo.ValidateFrame(camera, material);
        }
        private void ValidateBindings()
        {
            nativeStereo?.ValidateMaterial(material);
            if (retired || !material || material.shader != owner.DepthShader || material.enableInstancing
                || material.rawRenderQueue != owner.Material.rawRenderQueue || material.renderQueue != owner.EffectiveQueue)
                throw new NotSupportedException("Original depth private Material, source queue or source owner changed.");
            foreach (var bank in banks)
                if (bank.Gpu == null || !bank.Gpu.IsValid() || !material.GetConstantBuffer(bank.BindingName).Equals(bank.Handle)
                    || bank.Handle.Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Original depth lost its exact owned native constant-bank binding: " + bank.BindingName);
        }
        internal void Upload(UnsafeCommandBuffer command, UniversalCameraData camera, bool flipped,
            PreviewOriginalOpaqueDepthSemanticSelection.Frame frame)
        {
            ValidateBindings(); frame.Validate(owner, material, camera);
            PrepareMaterial();
            var snapshot = inputs.Pack(camera, flipped, frame);
            var packed = snapshot.ConsumeForImmediateUpload(camera, flipped);
            if (packed.Count != banks.Count) throw new NotSupportedException("Original depth packed bank count changed.");
            for (int index = 0; index < banks.Count; index++)
            {
                var bank = banks[index]; var value = packed[index];
                if (value.Register != bank.Source.Register || value.BindingName != bank.BindingName || value.Layout.LayoutId != bank.Source.Layout.LayoutId)
                    throw new NotSupportedException("Original depth upload lost its exact source register/layout/binding association.");
                value.CopyTo(bank.Words);
                // Store the queued boundary before issuing a command; later failure
                // still retains every acquired resource until deferred retirement.
                lastQueuedFrame = Time.frameCount;
                command.SetBufferData(bank.Gpu, bank.Words); Bind(bank);
            }
            sourceCrc = owner.Material.ComputeCRC(); privateCrc = material.ComputeCRC();
            selected = frame; uploaded = snapshot; uploads++;
        }
        internal void Submit(RasterCommandBuffer command, UniversalCameraData camera, bool flipped,
            PreviewOriginalOpaqueDepthSemanticSelection.Frame frame)
        {
            ValidateBindings(); frame.Validate(owner, material, camera);
            if (!ReferenceEquals(selected, frame) || uploaded == null || lastQueuedFrame != Time.frameCount
                || owner.Material.ComputeCRC() != sourceCrc || material.ComputeCRC() != privateCrc
                || !owner.DrawRenderer.enabled || !owner.DrawRenderer.gameObject.activeInHierarchy || !owner.AllowsManualRenderer
                || (camera.camera.cullingMask & (1 << owner.DrawRenderer.gameObject.layer)) == 0
                || !material.GetShaderPassEnabled(PreviewMonoShaderContract.OriginalOpaqueDepthTag))
                throw new NotSupportedException("Original depth source/private inputs or visibility changed before queued submission.");
            uploaded.ValidateQueuedUpload(camera, flipped);
            nativeStereo?.PrepareRaster(command, camera, flipped, material);
            // URP has already begun this real paired XR camera. Reassert only its
            // actual eye multiplier, preserving the original P=E source dispatch.
            command.SetInstanceMultiplier((uint)camera.xr.viewCount);
            lastQueuedFrame = Time.frameCount;
            command.DrawMesh(owner.Mesh, owner.DrawRenderer.localToWorldMatrix, material, owner.Slot, owner.NativeDepthPass);
            lastSubmittedFrame = Time.frameCount; submissions++;
        }
        internal void Retire()
        {
            if (retired) return; retired = true;
            if (material) Object.Destroy(material);
        }
        internal bool TryRelease()
        {
            if (released) return true;
            if (!retired || Time.frameCount <= lastQueuedFrame || material) return false;
            foreach (var bank in banks)
                if (bank.Gpu != null) { bank.Gpu.Dispose(); bank.Gpu = null; }
            uploaded = null; selected = null; released = true; return true;
        }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object> {
            ["SourceVertexProgram"] = owner.Programs.SourceVertex, ["SourcePixelProgram"] = owner.Programs.SourcePixel,
            ["SourceHardwareTier"] = owner.Programs.HardwareTier, ["SourceVertexSha256"] = owner.Programs.SourceVertexSha256,
            ["DerivedVertexSha256"] = owner.Programs.DerivedVertexSha256, ["NativeStereo"] = nativeStereo?.Diagnostics(),
            ["DepthInputPreparation"] = inputs.Diagnostics(),
            ["DepthPixelSha256"] = owner.Programs.DepthPixelSha256, ["AuthoredReceiveShadows"] = owner.AuthoredReceiveShadows,
            ["PrivateMaterialId"] = material ? material.GetInstanceID() : 0,
            ["Banks"] = banks.Select(bank => new { bank.Source.Register, bank.Source.Layout.SourceBufferName, bank.Source.Layout.ByteSize,
                bank.Source.Layout.LayoutId, bank.BindingName, BindingObserved = !bank.Handle.Equals(default(GraphicsBufferHandle)) }).ToArray(),
            ["Uploads"] = uploads, ["DrawsQueued"] = submissions, ["LastQueuedFrame"] = lastQueuedFrame,
            ["LastSubmittedFrame"] = lastSubmittedFrame, ["FrameAssociation"] = selected?.Diagnostics(),
            ["Released"] = released, ["GpuWordReadbackVerified"] = false, ["NativeExecutableVerified"] = false,
            ["ObservedDepthPixelsVerified"] = false, ["RuntimeAdmissionAllowed"] = false
        };
    }
}
