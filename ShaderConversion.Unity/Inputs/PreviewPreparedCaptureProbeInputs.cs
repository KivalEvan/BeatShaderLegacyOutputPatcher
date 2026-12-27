using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    internal sealed partial class PreviewMonoBindings
    {
        private bool preparedProbeBuffersComplete;
        private int preparedIndirectSpecularBufferCount;

        private bool IsPreparedCaptureShBank(PreviewMonoShaderContract.Buffer buffer)
            => contract.PreparedCurrentProbe?.AllShBanks.Contains(buffer) == true
                || contract.PreparedCurrentProbe?.SuppliesSourceShBank(buffer) == true;

        private void InitializePreparedCaptureProbeInputs()
        {
            var proof = contract.PreparedCurrentProbe;
            if (proof == null) return;
            if (currentSceneShInputs != null || contract.PreparedNamedCaptureSlot == null)
                throw new NotSupportedException("Prepared capture SH requires its separate exact slot/certificate owner.");
            proof.ValidateCopy(Copy);
            currentSceneShInputs = new PreviewCurrentSceneShInputs(contract.PreparedNamedCaptureSlot, Copy, proof);
            foreach (var layout in proof.AllShBanks)
            {
                if (buffers.Any(buffer => buffer.Contract.Name == layout.Name))
                    throw new NotSupportedException("A certified current capture SH alias already has another buffer owner.");
                foreach (var field in layout.Fields)
                {
                    currentSceneShInputs.AddPreparedField(layout.Name, layout.Bytes, field);
                    materialInputSources[layout.Name + "/" + field.Name] =
                        "Exact all-cohort compatibility alias; current renderer ambient/classic SH, installed SRP packing";
                }
                var buffer = new Buffer { Contract = layout, Words = new Vector4[layout.Bytes / 16], PreparedCurrentSh = true };
                buffer.Gpu = new GraphicsBuffer(GraphicsBuffer.Target.Constant, buffer.Words.Length, 16);
                buffers.Add(buffer);
                Copy.SetConstantBuffer(Shader.PropertyToID(layout.Name), buffer.Gpu, 0, layout.Bytes);
                buffer.PreparedShHandle = Copy.GetConstantBuffer(layout.Name);
                if (buffer.PreparedShHandle.Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("The private capture Material did not retain its owned SH alias binding.");
            }
            if (proof.IndirectSpecularBanks.Count != 0)
            {
                currentIndirectSpecularInputs = new PreviewCurrentUrpIndirectSpecularInputs(contract.PreparedNamedCaptureSlot, Copy, proof);
                foreach (var layout in proof.IndirectSpecularBanks)
                {
                    if (buffers.Any(buffer => buffer.Contract.Name == layout.Name))
                        throw new NotSupportedException("A certified current indirect-specular alias already has another buffer owner.");
                    var buffer = new Buffer { Contract = layout, Words = new Vector4[layout.Bytes / 16], PreparedCurrentIndirectSpecular = true };
                    buffer.Gpu = new GraphicsBuffer(GraphicsBuffer.Target.Constant, buffer.Words.Length, 16);
                    buffers.Add(buffer);
                    Copy.SetConstantBuffer(Shader.PropertyToID(layout.Name), buffer.Gpu, 0, layout.Bytes);
                    buffer.PreparedIndirectSpecularHandle = Copy.GetConstantBuffer(layout.Name);
                    materialInputSources[layout.Name + "/" + layout.Fields[0].Name] = "Certified current URP environment fallback at owned camera upload; original raw frame unfulfilled";
                }
                preparedIndirectSpecularBufferCount = proof.IndirectSpecularBanks.Count;
                ValidatePreparedIndirectSpecularBufferHandles();
            }
            preparedProbeBuffersComplete = true;
            ValidatePreparedCaptureProbeBufferHandles();
        }

        private void ValidatePreparedCaptureProbeBufferHandles()
        {
            if (!RequiresStructuralValidation) return;
            var proof = contract.PreparedCurrentProbe;
            if (proof == null) return;
            int count = 0;
            foreach (var buffer in buffers)
            {
                if (!buffer.PreparedCurrentSh) continue;
                count++;
                if (!Copy || buffer.Gpu == null || !proof.AllShBanks.Contains(buffer.Contract)
                    || buffer.PreparedShHandle.Equals(default(GraphicsBufferHandle))
                    || !Copy.GetConstantBuffer(buffer.Contract.Name).Equals(buffer.PreparedShHandle))
                    throw new NotSupportedException("A private capture SH alias lost its exact owned buffer identity before native recording/submission.");
            }
            if (preparedProbeBuffersComplete && count != proof.AllShBanks.Count)
                throw new NotSupportedException("The complete certified capture SH alias set is no longer retained.");
        }

        private void RebindPreparedCaptureProbeBuffers()
        {
            if (contract.PreparedCurrentProbe == null) return;
            foreach (var buffer in buffers)
                if (buffer.PreparedCurrentSh || buffer.PreparedCurrentIndirectSpecular)
                {
                    Copy.SetConstantBuffer(Shader.PropertyToID(buffer.Contract.Name), buffer.Gpu, 0, buffer.Contract.Bytes);
                    var handle = buffer.PreparedCurrentIndirectSpecular ? buffer.PreparedIndirectSpecularHandle : buffer.PreparedShHandle;
                    if ((RequiresStructuralValidation || buffer.PreparedCurrentIndirectSpecular) && !Copy.GetConstantBuffer(buffer.Contract.Name).Equals(handle))
                        throw new NotSupportedException(buffer.PreparedCurrentIndirectSpecular
                            ? "Current indirect specular changed buffer identity after the owned Material property copy."
                            : "Current capture SH changed buffer identity after the owned Material property copy.");
                }
        }

        private void ValidatePreparedIndirectSpecularBufferHandles()
        {
            if (currentIndirectSpecularInputs == null) return;
            int count = 0;
            foreach (var buffer in buffers)
            {
                if (!buffer.PreparedCurrentIndirectSpecular) continue;
                count++;
                if (!Copy || buffer.Gpu == null || !buffer.Gpu.IsValid() || buffer.PreparedIndirectSpecularHandle.Equals(default(GraphicsBufferHandle))
                    || !Copy.GetConstantBuffer(buffer.Contract.Name).Equals(buffer.PreparedIndirectSpecularHandle))
                    throw new NotSupportedException("Current indirect specular lost its exact private alias buffer before submission.");
            }
            if (count != preparedIndirectSpecularBufferCount)
                throw new NotSupportedException("Current indirect specular lost its complete certified private alias set.");
        }

        private System.Collections.Generic.IReadOnlyDictionary<string, object> PreparedCaptureProbeDiagnostics()
        {
            var closure = contract.PreparedNamedCaptureMaterial?.Prepared.Shader.CurrentProbeClosure;
            if (closure == null) return null;
            return new System.Collections.Generic.Dictionary<string, object>
            {
                ["SourceShaderSha256"] = closure.OriginalShaderSha256,
                ["PrivateShaderSha256"] = closure.PrivateShaderSha256,
                ["AddedCameraCandidates"] = closure.Programs.Candidates.Count,
                ["MigratedVolumeFragments"] = closure.Programs.Occurrences.Count,
                ["AllShAliasesAllocated"] = preparedProbeBuffersComplete,
                ["OriginalProgramsAdmitted"] = false, ["LiveProxyVolumeAdmitted"] = false,
                ["HistoricalLightingFulfilled"] = false
            };
        }

        private void ValidatePreparedCaptureProbeInputs()
        {
            if (!RequiresStructuralValidation) return;
            if (contract.PreparedCurrentProbe == null) return;
            contract.PreparedCurrentProbe.ValidateCopy(Copy);
            contract.PreparedNamedCaptureSlot.ValidateCurrentProbeState();
            ValidatePreparedCaptureProbeBufferHandles();
        }
    }
}
