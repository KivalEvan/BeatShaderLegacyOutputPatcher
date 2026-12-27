using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    internal sealed partial class PreviewMonoBindings
    {
        private PreparedCaptureTexelSize preparedCaptureTexelSize;
        private int preparedCaptureTexelSizeId;

        private void InitializePreparedCaptureTexelSize()
        {
            var prepared = contract.PreparedNamedCaptureSlot?.Owner.Prepared.Shader.CaptureTexelSize;
            if (prepared == null || !prepared.Supplies(contract)) return;
            if (!contract.UsesNativeUrpSceneColor || !nativeStaticRendererDraw || !nativeRendererCaptureDraw
                || Copy.shader != contract.NativeStaticRoleShader || !Copy.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle)))
                throw new NotSupportedException("Current capture vector needs its exact owned URP native Material without a replacement globals bank.");
            prepared.ValidateDeclaration(Copy.shader);
            int id = Shader.PropertyToID(prepared.Name);
            var previous = Copy.GetVector(id);
            // The copy is unpublished here. Prove the setter independently of an initial zero default.
            try
            {
                var witness = new Vector4(0.5f, 0.25f, 2, 4);
                Copy.SetVector(id, witness);
                if (!SameWords(Copy.GetVector(id), witness))
                    throw new NotSupportedException("The private capture Vector setter/readback did not retain all four words.");
            }
            finally { Copy.SetVector(id, previous); }
            if (!SameWords(Copy.GetVector(id), previous))
                throw new NotSupportedException("The private capture Vector setter did not restore its unpublished value.");
            preparedCaptureTexelSize = prepared; preparedCaptureTexelSizeId = id;
        }

        private void PublishPreparedCaptureTexelSize(Texture texture)
        {
            if (preparedCaptureTexelSize == null) return;
            // BindCameraCapture already checked this exact resource against the producer's layout.
            var value = new Vector4(1f / texture.width, 1f / texture.height, texture.width, texture.height);
            Copy.SetVector(preparedCaptureTexelSizeId, value);
            if (RequiresStructuralValidation && !SameWords(Copy.GetVector(preparedCaptureTexelSizeId), value))
                throw new NotSupportedException("The owned current capture Vector changed before native submission.");
        }
    }
}
