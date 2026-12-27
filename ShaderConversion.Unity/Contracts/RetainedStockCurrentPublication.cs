using System;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine.Rendering;
using UnityEngine;

namespace ShaderConversion.Unity
{
    // A concrete full-array publication. It cannot allocate a renderer or replace
    // source geometry, and supplies no execution or retirement authority by itself.
    internal sealed class RetainedStockCurrentPublication
    {
        internal readonly RetainedStockSourceRenderer Original;
        internal readonly RetainedStockCameraHelper Helper;
        internal readonly RetainedCurrentMaterialUse Use;
        internal readonly Camera Camera;
        internal readonly int Slot;
        internal readonly Material[] Copies;
        internal readonly PreviewMonoShaderContract Contract;
        internal readonly Material Copy;
        internal readonly bool Mono;
        private readonly MeshFilter filter;
        private bool sealedPublication;
        private Color? appliedColor;
        internal RetainedStockCurrentPublication(RetainedStockSourceRenderer original, RetainedStockCameraHelper helper,
            RetainedCurrentMaterialUse use, int slot, Material[] copies, Camera camera, bool mono)
        {
            Original = original; Helper = helper; Use = use; Slot = slot; Copies = copies; Camera = camera; Mono = mono;
            if (!camera || original.Materials.Length != copies.Length || slot < 0 || slot >= copies.Length
                || original.Materials[slot] != use.Source || !helper.Renderer)
                throw new NotSupportedException("Retained current publication needs its exact complete original array and view.");
            filter = helper.Renderer.GetComponent<MeshFilter>();
            Contract = use.ForCamera(camera, mono);
            NativeAuthoredCameraRole.RequireRetainedCurrentMesh(original.Mesh, Contract, use, original.MeshProducer, copies.Length);
            Copy = new Material(use.Source) { hideFlags = HideFlags.HideAndDontSave, shader = Contract.CurrentUrpForward.PrivateShader };
            // The helper owns this allocation before any later native validation
            // can fail, including deferred destruction on partial construction.
            Copies[Slot] = Copy;
            Contract.CurrentUrpForward.InitializePrivateCopy(Contract, Copy);
            Copy.SetShaderPassEnabled(Copy.GetPassName(0), use.Source.GetShaderPassEnabled(use.Source.GetPassName(0)));
            if (Copy.HasProperty("_Color")) appliedColor = Copy.GetColor("_Color");
        }
        internal void Seal()
        {
            if (sealedPublication || Copies[Slot] != Copy || !Helper.Renderer.sharedMaterials.SequenceEqual(Copies))
                throw new NotSupportedException("Retained current publication must seal the actual complete helper array exactly once.");
            sealedPublication = true; Validate();
        }
        internal void Validate()
        {
            RequireLive(); Original.Validate();
            if (!Helper.Renderer.sharedMaterials.SequenceEqual(Copies))
                throw new NotSupportedException("The current helper changed its complete original-slot publication.");
            Use.Validate(); Contract.CurrentUrpForward.Validate(Contract, Copy);
            if (Copy.renderQueue != Use.Source.renderQueue || Copy.doubleSidedGI != Use.Source.doubleSidedGI
                || Copy.globalIlluminationFlags != Use.Source.globalIlluminationFlags
                || !Copy.IsKeywordEnabled(SupportContract.Keyword) || !Copy.IsKeywordEnabled("STEREO_INSTANCING_ON")
                || Copy.GetShaderPassEnabled(PreparedRetainedStockCameraShader.ColorPassTag) != Use.Source.GetShaderPassEnabled("ForwardBase"))
                throw new NotSupportedException("Retained current copy changed its admitted queue, selectors or pass policy.");
            var shader = Use.OriginalShader;
            if (Copy.shader.GetPropertyCount() != shader.GetPropertyCount()) throw new NotSupportedException("Retained current changed native property declarations.");
            for (int index = 0; index < shader.GetPropertyCount(); index++)
            {
                int id = shader.GetPropertyNameId(index); string name = shader.GetPropertyName(index); var type = shader.GetPropertyType(index);
                if (Copy.shader.GetPropertyNameId(index) != id || Copy.shader.GetPropertyType(index) != type)
                    throw new NotSupportedException("Retained current changed an original property declaration.");
                bool equal;
                if (name == "_Color" && appliedColor.HasValue) equal = Same(Copy.GetColor(id), appliedColor.Value);
                else switch (type)
                {
                    case ShaderPropertyType.Float: case ShaderPropertyType.Range: equal = Same(Use.Source.GetFloat(id), Copy.GetFloat(id)); break;
                    case ShaderPropertyType.Int: equal = Use.Source.GetInteger(id) == Copy.GetInteger(id); break;
                    case ShaderPropertyType.Color: equal = Same(Use.Source.GetColor(id), Copy.GetColor(id)); break;
                    case ShaderPropertyType.Vector: equal = Same(Use.Source.GetVector(id), Copy.GetVector(id)); break;
                    case ShaderPropertyType.Texture:
                        equal = Use.Source.GetTexture(id) == Copy.GetTexture(id) && Same(Use.Source.GetTextureScale(id), Copy.GetTextureScale(id))
                            && Same(Use.Source.GetTextureOffset(id), Copy.GetTextureOffset(id)); break;
                    default: throw new NotSupportedException("Retained current has an unsupported source property type.");
                }
                if (!equal) throw new NotSupportedException("Retained current copy changed an exact authored property: " + name);
            }
        }
        internal void RequireLive()
        {
            if (!sealedPublication || Helper.IsRetired || !Original.Source || !Helper.Renderer || !filter || filter.sharedMesh != Original.Mesh
                || Copies[Slot] != Copy || !Copy || Copy.shader != Contract.CurrentUrpForward.PrivateShader || !Camera)
                throw new NotSupportedException("Retained current lost its exact full-array slot, source mesh, private copy or view lifetime.");
        }
        internal void SetColor(Color color)
        { Copy.SetColor("_Color", color); appliedColor = Copy.GetColor("_Color"); }
        [StructLayout(LayoutKind.Explicit)] private struct Word { [FieldOffset(0)] internal float Value; [FieldOffset(0)] internal int Bits; }
        private static bool Same(float a, float b) => new Word { Value = a }.Bits == new Word { Value = b }.Bits;
        private static bool Same(Vector4 a, Vector4 b) => Same(a.x,b.x) && Same(a.y,b.y) && Same(a.z,b.z) && Same(a.w,b.w);
        private static bool Same(Vector2 a, Vector2 b) => Same(a.x,b.x) && Same(a.y,b.y);
        internal void RequireCamera(UnityEngine.Rendering.Universal.UniversalCameraData actual)
        {
            RequireLive();
            if (actual == null || actual.camera != Camera || actual.xr.enabled == Mono
                || !Mono && (!actual.xr.singlePassEnabled || actual.xr.viewCount != 2))
                throw new NotSupportedException("Retained current execution changed its admitted actual SPI/MONO camera role.");
        }
    }
}
