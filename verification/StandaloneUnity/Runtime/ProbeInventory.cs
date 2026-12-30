using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

// Snapshot only at load/capture boundaries. Slot indices point into a table of
// shared materials, never Renderer.material, which would instantiate a copy.
[Serializable]
internal sealed class ProbeInventory
{
    [Serializable] internal struct Slot
    {
        public string path, type, mesh, shadowCasting;
        public bool receiveShadows;
        public bool active, enabled;
        public int layer, submeshes, live;
        public int[] materials;
        public bool trails, autoSeed;
        public uint seed;
    }

    [Serializable] internal struct Binding
    {
        public string property, name, dimension;
        public int width, height;
    }

    [Serializable] internal sealed class Surface
    {
        public string name, shader, renderType;
        public bool supported;
        public int queue, shaderQueue;
        public string[] passes, keywords;
        public Binding[] textures;
    }

    [Serializable] internal struct Label
    {
        public string path, text, font, atlas, materialTexture, fontMaterial;
        public bool active, linked;
        public int glyphs, vertices;
    }

    [Serializable] internal struct CanvasSlot
    {
        public string path, mode, graphic;
        public int materials;
        public bool active, culled;
    }

    [Serializable] internal struct LightInfo
    {
        public string path, type, shadows;
        public bool enabled;
        public float intensity, range;
        public int mask;
    }

    public LightInfo[] lightSources;
    public int transforms, inactive, missingScripts, missingMaterials, shaderErrors;
    public int meshRenderers, particleRenderers, cameraCount, animators;
    public Slot[] renderers;
    public CanvasSlot[] canvasRenderers;
    public List<Surface> materials = new List<Surface>();
    public Label[] labels;

    static string Name(Transform t)
    {
        string path = t.name;
        while (t.parent)
        {
            path = t.parent.name + "/" + t.GetSiblingIndex() + "-" + path;
            t = t.parent;
        }
        return path;
    }

    static Surface Describe(Material m)
    {
        var shader = m.shader;
        var s = new Surface
        {
            name = m.name, shader = shader ? shader.name : null,
            supported = shader && shader.isSupported && shader.name != "Hidden/InternalErrorShader",
            queue = m.renderQueue, shaderQueue = shader ? shader.renderQueue : -1, renderType = m.GetTag("RenderType", false),
            keywords = m.shaderKeywords, passes = new string[m.passCount]
        };
        for (int i = 0; i < s.passes.Length; ++i) s.passes[i] = m.GetPassName(i);
        // All exposed texture properties, including author-defined names.
        string[] props = m.GetTexturePropertyNames();
        s.textures = new Binding[props.Length];
        for (int i = 0; i < props.Length; ++i)
        {
            var t = m.GetTexture(props[i]);
            s.textures[i] = new Binding { property = props[i], name = t ? t.name : null,
                dimension = t ? t.dimension.ToString() : null, width = t ? t.width : 0, height = t ? t.height : 0 };
        }
        return s;
    }

    public ProbeInventory(GameObject root, bool rendered = false)
    {
        foreach (var component in root.GetComponentsInChildren<Component>(true))
        {
            if (!component) { missingScripts++; continue; }
            if (component is Transform tr) { transforms++; if (!tr.gameObject.activeSelf) inactive++; }
            else if (component is Camera) cameraCount++;
            else if (component is Animator) animators++;
        }
        var sources = root.GetComponentsInChildren<Light>(true);
        lightSources = new LightInfo[sources.Length];
        for (int i = 0; i < sources.Length; i++)
        {
            var light = sources[i];
            lightSources[i] = new LightInfo { path = Name(light.transform), type = light.type.ToString(),
                shadows = light.shadows.ToString(), enabled = light.isActiveAndEnabled,
                intensity = light.intensity, range = light.range, mask = light.cullingMask };
        }
        var all = root.GetComponentsInChildren<Renderer>(true);
        renderers = new Slot[all.Length];
        var indices = new Dictionary<Material, int>();
        var shared = new List<Material>();
        for (int i = 0; i < all.Length; ++i)
        {
            Renderer r = all[i];
            var filter = r.GetComponent<MeshFilter>();
            var mesh = r is SkinnedMeshRenderer skinned ? skinned.sharedMesh : filter ? filter.sharedMesh : null;
            r.GetSharedMaterials(shared);
            var slot = new Slot { path = Name(r.transform), type = r.GetType().Name,
                active = r.gameObject.activeInHierarchy, enabled = r.enabled, layer = r.gameObject.layer,
                shadowCasting = r.shadowCastingMode.ToString(), receiveShadows = r.receiveShadows,
                mesh = mesh ? mesh.name : null, submeshes = mesh ? mesh.subMeshCount : 0,
                materials = new int[shared.Count] };
            if (r is MeshRenderer || r is SkinnedMeshRenderer) meshRenderers++;
            if (r is ParticleSystemRenderer)
            {
                particleRenderers++;
                var ps = r.GetComponent<ParticleSystem>();
                if (ps)
                {
                    slot.live = ps.particleCount;
                    slot.trails = ps.trails.enabled;
                    slot.autoSeed = ps.useAutoRandomSeed;
                    slot.seed = ps.randomSeed;
                }
            }
            for (int n = 0; n < shared.Count; ++n)
            {
                var m = shared[n];
                if (!m)
                {
                    slot.materials[n] = -1;
                    missingMaterials++;
                    continue;
                }
                if (!indices.TryGetValue(m, out int index))
                {
                    index = materials.Count;
                    var info = Describe(m);
                    materials.Add(info);
                    indices.Add(m, index);
                    if (!info.supported) shaderErrors++;
                }
                slot.materials[n] = index;
            }
            renderers[i] = slot;
        }
        // CanvasRenderer isn't a Renderer. A host-defined Graphic can be
        // absent even when the RectTransform and CanvasRenderer both survived.
        var canvases = root.GetComponentsInChildren<CanvasRenderer>(true);
        canvasRenderers = new CanvasSlot[canvases.Length];
        for (int i = 0; i < canvases.Length; ++i)
        {
            var canvas = canvases[i];
            var graphic = canvas.GetComponent<Graphic>();
            var parent = canvas.GetComponentInParent<Canvas>();
            canvasRenderers[i] = new CanvasSlot { path = Name(canvas.transform),
                mode = parent ? parent.renderMode.ToString() : null,
                active = canvas.gameObject.activeInHierarchy, culled = canvas.cull,
                graphic = graphic ? graphic.GetType().FullName : null, materials = canvas.materialCount };
        }
        var texts = root.GetComponentsInChildren<TMP_Text>(true);
        labels = new Label[texts.Length];
        for (int i = 0; i < texts.Length; ++i)
        {
            var text = texts[i];
            var font = text.font;
            var atlas = font ? font.atlasTexture : null;
            var m = text.fontSharedMaterial;
            var texture = m && m.HasProperty("_MainTex") ? m.GetTexture("_MainTex") : null;
            // The UI mesh getter can create a mesh. Do not call it before
            // activation or on labels that were never selected for drawing.
            var mesh = rendered && text.isActiveAndEnabled ? text.mesh : null;
            labels[i] = new Label { path = Name(text.transform), text = text.text, active = text.isActiveAndEnabled,
                fontMaterial = font && font.material ? font.material.name : null,
                font = font ? font.name : null, atlas = atlas ? atlas.name : null,
                materialTexture = texture ? texture.name : null, linked = atlas && texture == atlas,
                glyphs = font && font.glyphTable != null ? font.glyphTable.Count : 0,
                vertices = mesh ? mesh.vertexCount : 0 };
        }
    }
}
