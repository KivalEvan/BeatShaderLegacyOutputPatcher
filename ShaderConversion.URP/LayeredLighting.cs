using System;
using System.Collections.Generic;
using ShaderConversion;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.URP;

internal sealed partial class StereoSceneLighting
{
    private readonly bool _stableLayers;
    private LayeredLighting? _layered;

    // Unity does not copy a prefab's property blocks to its clones. The host owns
    // these clones from preloading through rewind and can retire them together.
    public void PrepareLayeredLighting(GameObject instance)
    {
        if (!_stableLayers || _automaticLighting != true || _lighting is not { LayeredDirectionalMask: not 0, ByteSize: 768,
                PerObjectLightShaders: 0, PointShaders: 0, SpotShaders: 0 } || !SupportsLocalIndices) return;
        try
        {
            _layered ??= new LayeredLighting(_lighting);
            _layered.Attach(instance);
        }
        catch
        {
            ReleaseLayeredLighting();
            throw;
        }
    }

    public void ReleaseLayeredLighting()
    {
        _layered?.Dispose();
        _layered = null;
    }

    private struct DirectionalSample
    {
        internal Vector4 Direction, Color;
        internal SHCoefficients Ambient;

        internal void Write(Vector4[] rows)
        {
            rows[0] = Direction;
            rows[39] = Ambient.SHAr;
            rows[40] = Ambient.SHAg;
            rows[41] = Ambient.SHAb;
            rows[42] = Ambient.SHBr;
            rows[43] = Ambient.SHBg;
            rows[44] = Ambient.SHBb;
            rows[45] = Ambient.SHC;
            rows[46] = Color;
        }
    }

    private sealed class LayeredLighting : IDisposable
    {
        private readonly StereoDirectionalLightingRequirement _plan;
        private readonly int _id;
        private readonly MaterialPropertyBlock _block = new();
        private readonly List<Light> _lights = new();
        private readonly List<MeshRenderer> _renderers = new();
        private readonly List<Material> _materials = new();
        private readonly List<(MeshRenderer Renderer, int Slot)> _bound = new();
        // Prefabs are preloaded inactive. Share the GPU bank by physical layer, but
        // qualify the two visible lights against one specific mounted sibling pair.
        private readonly List<(int Mask, GraphicsBuffer Buffer)> _banks = new();
        private readonly Dictionary<Light, (int Mask, Light Partner)> _partners = new();
        private readonly Vector4[] _zero, _rows;
        private int _claimed;
        internal bool HasBindings => _claimed != 0;

        internal LayeredLighting(StereoDirectionalLightingRequirement plan)
        {
            _plan = plan;
            _id = Shader.PropertyToID(plan.BindingName);
            _zero = new Vector4[plan.ByteSize / 16];
            _rows = new Vector4[_zero.Length];
        }

        internal void Attach(GameObject instance)
        {
            int available = unchecked((int)_plan.LayeredDirectionalMask);
            instance.GetComponentsInChildren(true, _lights);
            if (_lights.Count >= 2)
            {
                instance.GetComponentsInChildren(true, _renderers);
                int registered = 0;
                int rejected = 0;
                foreach (MeshRenderer renderer in _renderers)
                {
                    int mask = 1 << renderer.gameObject.layer;
                    if ((mask & available & ~rejected) == 0 || renderer.HasPropertyBlock()) continue;
                    renderer.GetSharedMaterials(_materials);
                    for (int slot = 0; slot < _materials.Count; ++slot)
                    {
                        Material material = _materials[slot];
                        if (material == null || material.GetTag(StereoDirectionalLightingRequirement.LayeredDirectionalTag,
                                false, string.Empty) != _plan.BindingName) continue;
                        GraphicsBuffer? buffer = FindPair(mask, ref registered);
                        if (buffer == null)
                        {
                            rejected |= mask;
                            break;
                        }
                        _block.SetConstantBuffer(_id, buffer, 0, _plan.ByteSize);
                        renderer.SetPropertyBlock(_block, slot);
                        _bound.Add((renderer, slot));
                    }
                }
                _materials.Clear();
                _renderers.Clear();
                _block.Clear();
            }
            _lights.Clear();
        }

        private GraphicsBuffer? FindPair(int mask, ref int registered)
        {
            if ((registered & mask) != 0) return Bank(mask);
            Light? first = null, second = null;
            foreach (Light light in _lights)
            {
                if (light.type != LightType.Directional || (light.cullingMask & mask) == 0) continue;
                if (light.cullingMask != mask || !light.enabled || !Eligible(light) || second != null) return null;
                if (first == null) first = light;
                else second = light;
            }
            if (first == null || second == null || first.transform == second.transform ||
                first.transform.parent == null || first.transform.parent != second.transform.parent) return null;
            _partners[first] = (mask, second);
            _partners[second] = (mask, first);
            registered |= mask;
            return Bank(mask);
        }

        private GraphicsBuffer Bank(int mask)
        {
            foreach (var bank in _banks)
                if (bank.Mask == mask) return bank.Buffer;
            var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Constant, _zero.Length, 16);
            _banks.Add((mask, buffer));
            _claimed |= mask;
            buffer.SetData(_zero);
            return buffer;
        }

        private static bool Eligible(Light light) => light.shadows == LightShadows.None &&
            light.renderMode == LightRenderMode.Auto && !light.useColorTemperature &&
            light.cookie == null && light.bakingOutput.lightmapBakeType == LightmapBakeType.Realtime;

        // Cull indices belong to this camera only. Resolve them during the normal
        // visible-light walk and pass value snapshots to the render graph.
        internal sealed class View : ContextItem
        {
            internal struct Pair
            {
                internal int First, Second;
                internal bool Ambiguous, Ready;
                internal DirectionalSample Sample;
            }

            internal readonly Pair[] Pairs = new Pair[32];
            internal int Count;
            private LayeredLighting? _owner;
            private View? _next;

            // Keep the storage, never an asset, across camera renders.
            public override void Reset()
            {
                for (var v = this; v != null && v._owner != null; v = v._next)
                {
                    v.Count = 0;
                    v._owner = null;
                }
            }

            internal void Include(LayeredLighting owner)
            {
                var view = this;
                while (view._owner != null)
                {
                    if (view._owner == owner) return;
                    view = view._next ??= new View();
                }
                view._owner = owner;
            }

            internal bool Begin(UniversalLightData lights, Camera camera, int mask)
            {
                if (camera.cameraType != CameraType.Game ||
                    lights.supportsLightLayers || lights.mainLightIndex >= 0 || lights.additionalLightsCount != 0 ||
                    lights.supportsAdditionalLights || QualitySettings.pixelLightCount != 0) return false;
                for (var v = this; v != null && v._owner != null; v = v._next)
                    v._owner.ResetView(v, mask);
                return true;
            }

            internal void Observe(int mask, int index)
            {
                for (var v = this; v != null && v._owner != null; v = v._next)
                    v._owner.ObserveView(v, mask, index);
            }

            internal void Resolve(UniversalLightData lights)
            {
                for (var v = this; v != null && v._owner != null; v = v._next)
                    v._owner.ResolveView(v, lights);
            }

            internal void Upload(CommandBuffer cmd, Vector4[]? global)
            {
                for (var v = this; v != null && v._owner != null; v = v._next)
                    v._owner.UploadView(cmd, global, v);
            }
        }

        private void ResetView(View view, int mask)
        {
            view.Count = (_claimed & mask) == 0 ? 0 : _banks.Count;
            for (int i = 0; i < view.Count; ++i)
            {
                ref var seen = ref view.Pairs[i];
                seen.First = seen.Second = -1;
                seen.Ambiguous = seen.Ready = false;
            }
        }

        private void ObserveView(View view, int mask, int index)
        {
            if ((_claimed & mask) == 0) return;
            for (int i = 0; i < view.Count; ++i)
            {
                int layer = _banks[i].Mask;
                if ((layer & mask) == 0) continue;
                ref var seen = ref view.Pairs[i];
                if (layer != mask || seen.Second >= 0) seen.Ambiguous = true;
                else if (seen.First < 0) seen.First = index;
                else seen.Second = index;
            }
        }

        private void ResolveView(View view, UniversalLightData lights)
        {
            var visible = lights.visibleLights;
            for (int i = 0; i < view.Count; ++i)
            {
                ref var seen = ref view.Pairs[i];
                if (seen.First < 0 || seen.Second < 0 || seen.Ambiguous) continue;
                var primary = visible[seen.First];
                var fill = visible[seen.Second];
                Light a = primary.light, b = fill.light;
                if (!_partners.TryGetValue(a, out var pair) || pair.Mask != _banks[i].Mask || pair.Partner != b) continue;
                float x = a.intensity, y = b.intensity;
                if (!Eligible(a) || !Eligible(b) || !(x >= 0 && x <= float.MaxValue && y >= 0 && y <= float.MaxValue)) continue;
                // Match the existing single-bank choice on ties by retaining cull order.
                if (y > x)
                {
                    (primary, fill) = (fill, primary);
                    (a, b) = (b, a);
                }
                SphericalHarmonicsL2 sh = default;
                if (x > 0 && y > 0)
                    sh.AddDirectionalLight(-fill.localToWorldMatrix.GetColumn(2), LegacyLightColor(b, fill.finalColor), 0.5f);
                seen.Sample.Direction = -primary.localToWorldMatrix.GetColumn(2);
                seen.Sample.Direction.w = 0;
                seen.Sample.Color = LegacyLightColor(a, primary.finalColor);
                seen.Sample.Ambient = new SHCoefficients(sh);
                seen.Ready = true;
            }
        }

        private void UploadView(CommandBuffer cmd, Vector4[]? global, View view)
        {
            for (int i = 0; i < _banks.Count; ++i)
            {
                // A missing or ambiguous live pair follows the ordinary camera bank.
                // Clear private bindings at the end of each camera's publish interval.
                var rows = global ?? _zero;
                if (global != null && i < view.Count && view.Pairs[i].Ready)
                {
                    view.Pairs[i].Sample.Write(_rows);
                    rows = _rows;
                }
                cmd.SetBufferData(_banks[i].Buffer, rows);
            }
        }

        public void Dispose()
        {
            foreach (var slot in _bound)
            {
                if (slot.Renderer == null) continue;
                slot.Renderer.GetPropertyBlock(_block, slot.Slot);
                if (!_block.HasConstantBuffer(_id)) continue;
                // Another writer may have merged values into the block since preload.
                // Release only our buffer before the host destroys this clone.
                _block.SetConstantBuffer(_id, (GraphicsBuffer)null!, 0, 0);
                slot.Renderer.SetPropertyBlock(_block, slot.Slot);
            }
            _block.Clear();
            _bound.Clear();
            foreach (var pair in _banks) pair.Buffer.Dispose();
            _partners.Clear();
            _banks.Clear();
            _claimed = 0;
        }
    }
}
