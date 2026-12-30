using System;
using System.Collections.Generic;
using CustomJSONData.CustomBeatmap;
using Heck;
using static Vivify.VivifyController;

namespace Vivify.Managers;

internal static class PrefabBackground
{
    // The caller has already ruled out pooled prefabs and custom camera/render settings.
    internal static string? Resolve(CustomBeatmapData data, string reader)
    {
        var events = new List<(string Id, string? Asset, float Time)>();
        HashSet<string>? textureOrCameraIds = null;
        HashSet<string>? animatorIds = null;
        foreach (CustomEventData evt in data.customEventDatas)
        {
            var custom = evt.customData;
            switch (evt.eventType)
            {
                case INSTANTIATE_PREFAB:
                    if (!Finite(evt.time) || custom.Get<object>(ID_FIELD) is not string spawnId || !ValidName(spawnId) ||
                        custom.Get<object>(ASSET) is not string asset || !ValidName(asset) ||
                        !ValidTrack(custom.Get<object>(HeckController.TRACK))) return null;
                    events.Add((spawnId, asset, evt.time));
                    break;
                case DESTROY_PREFAB:
                    if (!Finite(evt.time)) return null;
                    var target = custom.Get<object>(ID_FIELD);
                    if (target is string id && ValidName(id)) events.Add((id, null, evt.time));
                    else if (target is List<object> ids)
                    {
                        foreach (object entry in ids)
                        {
                            if (entry is not string name || !ValidName(name)) return null;
                            events.Add((name, null, evt.time));
                        }
                    }
                    else return null;
                    break;
                case DECLARE_TEXTURE:
                case DECLARE_CULLING_TEXTURE:
                    if (custom.Get<object>(ID_FIELD) is not string owner || !ValidName(owner)) return null;
                    (textureOrCameraIds ??= new HashSet<string>(StringComparer.Ordinal)).Add(owner);
                    break;
                case SET_ANIMATOR_PROPERTY:
                    if (custom.Get<object>(ID_FIELD) is not string animated || !ValidName(animated)) return null;
                    (animatorIds ??= new HashSet<string>(StringComparer.Ordinal)).Add(animated);
                    break;
            }
        }

        // Within a frame, separate IDs can hand off at the same time. A spawn and
        // destroy of the same ID at that time are ambiguous regardless of list order.
        events.Sort(static (left, right) =>
        {
            int timeOrder = left.Time.CompareTo(right.Time);
            return timeOrder != 0 ? timeOrder : (left.Asset == null).CompareTo(right.Asset == null);
        });
        var active = new Dictionary<string, int>(StringComparer.Ordinal);
        var lifetimes = new List<(string Id, string Asset, float Start, float End)>();
        var retiredIds = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string>? repeatedRetirements = null;
        int readerIndex = -1;
        foreach (var evt in events)
        {
            if (evt.Asset is string asset)
            {
                if (active.ContainsKey(evt.Id)) return null;
                if (asset == reader)
                {
                    if (readerIndex >= 0) return null;
                    readerIndex = lifetimes.Count;
                }
                active.Add(evt.Id, lifetimes.Count);
                lifetimes.Add((evt.Id, asset, evt.Time, float.PositiveInfinity));
                continue;
            }

            if (!retiredIds.Add(evt.Id))
                (repeatedRetirements ??= new HashSet<string>(StringComparer.Ordinal)).Add(evt.Id);
            // DestroyObject removes these owners before looking up an instantiated prefab.
            if (textureOrCameraIds?.Contains(evt.Id) == true || !active.TryGetValue(evt.Id, out int index)) continue;
            var lifetime = lifetimes[index];
            if (lifetime.Start == evt.Time) return null;
            lifetime.End = evt.Time;
            lifetimes[index] = lifetime;
            active.Remove(evt.Id);
        }

        if (readerIndex < 0) return null;
        var readerLife = lifetimes[readerIndex];
        if (!Finite(readerLife.End) || repeatedRetirements?.Contains(readerLife.Id) == true ||
            animatorIds?.Contains(readerLife.Id) == true) return null;

        int backgroundIndex = -1;
        for (int i = 0; i < lifetimes.Count; i++)
        {
            var life = lifetimes[i];
            if (life.Start >= readerLife.Start || life.End <= readerLife.Start) continue;
            if (backgroundIndex >= 0) return null;
            backgroundIndex = i;
        }
        if (backgroundIndex < 0) return null;
        var background = lifetimes[backgroundIndex];
        if (background.End != readerLife.End || background.Id == readerLife.Id ||
            repeatedRetirements?.Contains(background.Id) == true || animatorIds?.Contains(background.Id) == true) return null;

        for (int i = 0; i < lifetimes.Count; i++)
        {
            if (i == readerIndex || i == backgroundIndex) continue;
            var life = lifetimes[i];
            // Restrict the complete background lifetime, including the lead-in before the reader.
            if (life.Id == readerLife.Id || life.Id == background.Id || life.Asset == background.Asset ||
                life.Start < background.End && life.End > background.Start) return null;
        }
        return background.Asset;
    }

    private static bool ValidTrack(object? value)
    {
        if (value == null) return true;
        if (value is string name) return ValidName(name);
        if (value is not List<object> tracks) return false;
        foreach (object track in tracks)
            if (track is not string item || !ValidName(item)) return false;
        return true;
    }

    private static bool ValidName(string value) => value.Length != 0 && value.IndexOf('\0') < 0;

    private static bool Finite(float time) => !float.IsNaN(time) && !float.IsInfinity(time);
}
