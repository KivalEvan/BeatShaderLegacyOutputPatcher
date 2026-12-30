using System;
using System.Collections.Generic;
using CustomJSONData.CustomBeatmap;
using Heck;
using ShaderConversion;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using static Heck.HeckController;
using static Vivify.VivifyController;

namespace Vivify.PostProcessing;

// These aliases are private to one fullscreen draw. Ordinary materials keep their original binding path.
internal sealed class PackedFullscreen
{
    private readonly Dictionary<string, PackedDraw> _draws = new(StringComparer.Ordinal);

    internal sealed class PackedDraw(PackedStereoBlitArrays aliases)
    {
        internal int SourceAlias { get; } = Shader.PropertyToID(aliases.SourceAlias);
        internal string? History { get; } = aliases.HistoryBinding;
        internal int HistoryAlias { get; } = aliases.HistoryAlias == null ? 0 : Shader.PropertyToID(aliases.HistoryAlias);
        internal LocalKeyword Instancing { get; set; }
        internal bool Configured { get; set; }
    }

    internal void Add(string name, PackedStereoBlitArrays aliases) => _draws.Add(name, new PackedDraw(aliases));
    internal PackedDraw? Find(string name) => _draws.TryGetValue(name, out var draw) ? draw : null;

    internal void Configure(string name, Material material)
    {
        if (Find(name) is not { } draw || material == null || material.shader == null) return;
        // CommandBuffer.DrawMesh uses the SPI pair. There is no combined object-instancing variant.
        draw.Instancing = material.shader.keywordSpace.FindKeyword("INSTANCING_ON");
        material.enableInstancing = false;
        draw.Configured = true;
    }

    internal static bool Supported => TextureXR.slices == 2 && SystemInfo.supportsInstancing &&
        SystemInfo.supportsRenderTargetArrayIndexFromVertexShader;

    internal static bool FullEye(UniversalCameraData camera)
    {
        var target = camera.cameraTargetDescriptor;
        var viewport = new Rect(0, 0, target.width, target.height);
        return !camera.xr.supportsFoveatedRendering && camera.xr.GetTextureArraySlice(0) == 0 &&
            camera.xr.GetTextureArraySlice(1) == 1 && camera.xr.GetViewport(0) == viewport &&
            camera.xr.GetViewport(1) == viewport && camera.camera.rect == new Rect(0, 0, 1, 1);
    }

    internal static bool IsArray(Texture texture) => texture is RenderTexture rt &&
        rt.dimension == TextureDimension.Tex2DArray && rt.volumeDepth == 2 && rt.antiAliasing == 1;

    // A writer refreshes the texture after the reader in the same ordered effect list.
    // Keep time, lifetime, stage and priority exact, including duplicate simultaneous effects.
    internal readonly record struct Window
    {
        internal Window(float time, float duration, PostProcessingOrder stage)
            => (Time, Duration, Stage) = (time, duration, stage);

        internal float Time { get; }
        internal float Duration { get; }
        internal PostProcessingOrder Stage { get; }
    }

    internal sealed class Chart
    {
        internal readonly Dictionary<string, List<(Window Window, int Priority)>> Readers = new(StringComparer.Ordinal);
        internal readonly Dictionary<(string Binding, Window Window), int?> Writers = new();
        internal readonly Dictionary<string, (PostProcessingOrder Stage, int Priority)> FirstWriters = new(StringComparer.Ordinal);
        internal readonly HashSet<(string Material, string Property)> Overrides = new();
        internal readonly HashSet<string> Excluded = new(StringComparer.Ordinal);
    }

    internal static bool TryChart(CustomBeatmapData data, out Chart chart, out string[] histories,
        HashSet<(string Material, int Pass)>? cameraDraws = null)
    {
        chart = new Chart();
        histories = Array.Empty<string>();
        var declarations = new Dictionary<string, float>(StringComparer.Ordinal);
        var conflicts = new HashSet<string>(StringComparer.Ordinal);
        var written = new HashSet<string>(StringComparer.Ordinal);
        foreach (CustomEventData evt in data.customEventDatas)
        {
            var custom = evt.customData;
            switch (evt.eventType)
            {
                // Blit ownership also excludes material references resolved by the
                // host from the chart, outside the bundle's serialized object graph.
                case ASSIGN_OBJECT_PREFAB:
                    if (custom.Get<object>(SABER_PREFAB) is CustomData saber &&
                        saber.Get<object>(SABER_TRAIL_ASSET) is string trail) chart.Excluded.Add(trail);
                    continue;
                case SET_RENDERING_SETTINGS:
                    if (custom.Get<object>(RENDER_SETTINGS) is CustomData settings &&
                        settings.Get<object>(nameof(RenderSettings.skybox)) is string sky) chart.Excluded.Add(sky);
                    continue;
                case DECLARE_TEXTURE:
                    if (custom.Get<object>(ID_FIELD) is string id && id.Length != 0 && !declarations.TryAdd(id, evt.time))
                        conflicts.Add(id);
                    continue;
                case DECLARE_CULLING_TEXTURE:
                    if (custom.Get<object>(TEXTURE) is string color) conflicts.Add(color);
                    if (custom.Get<object>(DEPTH_TEXTURE) is string depth) conflicts.Add(depth);
                    continue;
                case DESTROY_PREFAB:
                    ExcludeIds(custom.Get<object>(ID_FIELD), conflicts);
                    continue;
                case SET_GLOBAL_PROPERTY:
                    if (custom.Get<List<object>>(PROPERTIES) is { } values)
                        foreach (object value in values)
                            if (value is CustomData item && item.Get<object>(ID_FIELD) is string name)
                                conflicts.Add(name);
                    continue;
                case SET_MATERIAL_PROPERTY:
                case APPLY_POST_PROCESSING:
                    if (custom.Get<object>(ASSET) is string asset && custom.Get<List<object>>(PROPERTIES) is { } properties)
                        foreach (object property in properties)
                            if (property is CustomData dataItem && dataItem.Get<object>(ID_FIELD) is string binding)
                                chart.Overrides.Add((asset, binding));
                    if (evt.eventType == SET_MATERIAL_PROPERTY) continue;
                    break;
                default:
                    continue;
            }

            var target = custom.Get<object>(DESTINATION);
            string? destination = target switch
            {
                null => CAMERA_TARGET,
                string single => single,
                List<object> { Count: 1 } list => list[0] as string,
                _ => null
            };
            string? material = custom.Get<string?>(ASSET);
            string source = custom.Get<string?>(SOURCE) ?? CAMERA_TARGET;
            bool readMain = source == CAMERA_TARGET;
            var window = new Window(evt.time, custom.Get<float?>(DURATION) ?? 0,
                custom.GetStringToEnum<PostProcessingOrder?>(ORDER) ?? PostProcessingOrder.AfterMainEffect);
            int priority = custom.Get<int?>(PRIORITY) ?? 0;
            if (material != null)
            {
                if (readMain && destination == CAMERA_TARGET && cameraDraws != null)
                    cameraDraws.Add((material, Math.Max(0, custom.Get<int?>(PASS) ?? 0)));
                if (!readMain || destination != CAMERA_TARGET || custom.Get<int?>(PASS) > 0)
                    chart.Excluded.Add(material);
                else
                {
                    if (!chart.Readers.TryGetValue(material, out var readers))
                        chart.Readers.Add(material, readers = new());
                    readers.Add((window, priority));
                }
            }

            if (destination == CAMERA_TARGET) continue;
            if (material != null || destination == null || !readMain || !(window.Duration > 0) ||
                !declarations.TryGetValue(destination, out float start) || start > window.Time)
            {
                ExcludeIds(target, conflicts);
                continue;
            }

            written.Add(destination);
            // A second, shorter writer can run before the matching refresh on the same frame.
            // Require a single stage for this texture and retain its earliest priority.
            if (chart.FirstWriters.TryGetValue(destination, out var first))
            {
                if (first.Stage != window.Stage) conflicts.Add(destination);
                if (priority > first.Priority) chart.FirstWriters[destination] = (window.Stage, priority);
            }
            else chart.FirstWriters.Add(destination, (window.Stage, priority));
            var key = (destination, window);
            if (!chart.Writers.TryAdd(key, priority)) chart.Writers[key] = null;
        }
        written.ExceptWith(conflicts);
        if (written.Count != 0)
        {
            histories = new string[written.Count];
            written.CopyTo(histories);
            Array.Sort(histories, StringComparer.Ordinal);
        }
        return chart.Readers.Count != 0 || cameraDraws?.Count > 0;
    }

    private static void ExcludeIds(object? names, HashSet<string> conflicts)
    {
        if (names is string single) conflicts.Add(single);
        if (names is List<object> list)
            foreach (object value in list)
                if (value is string id) conflicts.Add(id);
    }

    internal static bool CanOwnMaterial(Chart chart, string material)
        => !chart.Excluded.Contains(material) && chart.Readers.ContainsKey(material);

    internal static bool CanBlendCamera(Chart chart, string material)
    {
        if (chart.Overrides.Contains((material, "_MainTex"))) return false;
        foreach (var reader in chart.Readers[material])
            if (reader.Window.Stage != PostProcessingOrder.AfterMainEffect) return false;
        return true;
    }

    internal static bool HasOrderedProducer(Chart chart, string material, string history)
    {
        if (chart.Overrides.Contains((material, history)) ||
            !chart.FirstWriters.TryGetValue(history, out var first) ||
            !chart.Readers.TryGetValue(material, out var readers)) return false;
        foreach (var reader in readers)
            if (first.Stage != reader.Window.Stage || first.Priority >= reader.Priority ||
                !chart.Writers.TryGetValue((history, reader.Window), out int? writer) || !writer.HasValue)
                return false;
        return true;
    }
}
