using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

#pragma warning disable CS0649 // Deserialized from the launcher request.
[Serializable]
internal sealed class Placement
{
    public string address, branch;
    public bool overrideTransform;
    public Vector3 position, euler, scale;
}

[Serializable]
internal sealed class DirectionalBank
{
    public int byteSize;
    public Vector3 euler;
    public float intensity;
}

[Serializable]
internal sealed class ProbeRequest
{
    public string path, pipeline, unity;
    public uint crc, seed;
    public bool stereo, list, fit, backdrop, forceActive, shadows;
    public Placement[] objects;
    public string[] sceneColor;
    public int afterOpaqueCopyLayers;
    public DirectionalBank directionalBank;
    public Vector3 position, euler, keyEuler;
    public float verticalFov, ambient, directional, particleTime, nearClip, farClip;
    public int frames;
}
#pragma warning restore CS0649

[Serializable]
internal sealed class ProbeReport
{
    public string status, error, unity, pipeline, device, adapter, colorSpace;
    public bool stereo, loaded;
    public float sampleTime, nearClip, farClip;
    public long bundleMillis;
    public string[] addresses;
    public Vector3 cameraPosition, cameraEuler;
    public ProbeInventory instance, rendered;
    public List<ProbeCapture> captures = new List<ProbeCapture>();
    public List<ProbeCapture> opaque = new List<ProbeCapture>();
    public int afterOpaqueCopyLayers;
    public DirectionalBank directionalBank;
    public List<string> messages = new List<string>();
    public int errors, warnings;
}

public sealed class BundleProbe : MonoBehaviour
{
    public Shader unlit;
    readonly ProbeReport report = new ProbeReport();
    ProbeRequest request;
    string folder;
    GameObject subject;
    Camera view;
    RenderTexture mono;
    AssetBundle bundle;

    void Awake()
    {
        QualitySettings.vSyncCount = 0;
        QualitySettings.antiAliasing = 0;
        Application.targetFrameRate = 60;
        Application.runInBackground = true;
        Time.captureFramerate = 60;
        Application.logMessageReceived += Observe;
    }

    void Observe(string message, string stack, LogType kind)
    {
        if (kind == LogType.Log) return;
        if (kind == LogType.Warning) report.warnings++; else report.errors++;
        if (report.messages.Count < 32) report.messages.Add(kind + " " + message);
    }

    IEnumerator Start()
    {
        var run = Run();
        while (true)
        {
            bool more;
            try { more = run.MoveNext(); }
            catch (Exception e)
            {
                report.error = e.ToString();
                Debug.LogException(e);
                break;
            }
            if (!more) break;
            yield return run.Current;
        }
        try
        {
            if (subject) { subject.SetActive(false); Destroy(subject); }
            if (mono) { view.targetTexture = null; mono.Release(); Destroy(mono); }
#if UNITY_6000_0_OR_NEWER
            ProbeOpaque.End();
            if (request != null && request.stereo) ProbeCapture.StopStereo();
#endif
            if (bundle) bundle.Unload(true);
        }
        catch (Exception e) { report.error += "\nCleanup failed " + e; }
        Application.logMessageReceived -= Observe;
        bool failed = !string.IsNullOrEmpty(report.error);
        if (!string.IsNullOrEmpty(folder)) Write(failed ? "failed" : request.list ? "listed" : "captured");
        Application.Quit(failed ? 2 : 0);
    }

    void Write(string stage)
    {
        report.status = stage;
        File.WriteAllText(Path.Combine(folder, "report.json"), JsonUtility.ToJson(report, true));
        Debug.Log("HARNESS_STAGE " + stage);
    }

    IEnumerator Run()
    {
        var args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "-probe");
        if (index < 0 || index + 1 >= args.Length) throw new ArgumentException("Expected -probe request.json");
        string file = args[index + 1];
        folder = Path.GetDirectoryName(file);
        request = JsonUtility.FromJson<ProbeRequest>(File.ReadAllText(file));
        report.unity = Application.unityVersion;
        var pipeline = GraphicsSettings.currentRenderPipeline;
        report.pipeline = pipeline ? pipeline.GetType().Name : "BuiltIn";
        report.device = SystemInfo.graphicsDeviceType.ToString();
        report.adapter = SystemInfo.graphicsDeviceName;
        report.colorSpace = QualitySettings.activeColorSpace.ToString();
        report.stereo = request.stereo;
        Write("starting");
        if (report.device != "Direct3D11" || report.colorSpace != "Linear" ||
            report.unity != request.unity ||
            report.pipeline != (request.pipeline == "urp" ? "UniversalRenderPipelineAsset" : "BuiltIn"))
            throw new InvalidOperationException("Unexpected graphics API, color space, engine or pipeline");
        if (request.stereo)
        {
#if UNITY_6000_0_OR_NEWER
            ProbeCapture.StartStereo();
            for (int i = 0; i < 180 && !ProbeCapture.StereoReady(); ++i) yield return null;
            if (!ProbeCapture.StereoReady()) throw new TimeoutException("No running mock display");
#else
            throw new NotSupportedException("Reference player only supports mono");
#endif
        }
        if (!string.IsNullOrEmpty(request.path))
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            bundle = AssetBundle.LoadFromFile(request.path, request.crc);
            report.bundleMillis = watch.ElapsedMilliseconds;
            if (!bundle) throw new InvalidDataException("AssetBundle.LoadFromFile failed");
            report.loaded = true;
            report.addresses = bundle.GetAllAssetNames();
            Array.Sort(report.addresses, StringComparer.Ordinal);
            Write("loaded");
            if (request.list) yield break;
        }
        UnityEngine.Random.InitState((int)request.seed);
        PrepareScene();
#if UNITY_6000_0_OR_NEWER
        // JsonUtility can materialize an inline object for a null JSON value.
        var bank = request.directionalBank;
        if (bank != null && bank.byteSize == 0) bank = null;
        if (request.sceneColor.Length != 0 || request.afterOpaqueCopyLayers != 0 || bank != null)
        {
            ProbeOpaque.Begin(view, request.sceneColor, request.afterOpaqueCopyLayers, bank);
            report.afterOpaqueCopyLayers = request.afterOpaqueCopyLayers;
            report.directionalBank = bank;
        }
#endif
        subject = new GameObject("Subject");
        subject.SetActive(false);
        if (bundle)
        {
            foreach (var p in request.objects) InstantiateAddress(p);
        }
        else
        {
            Cube(subject.transform, new Vector3(-.32f, .05f, 0f), new Vector3(.35f, .85f, .3f), Color.red);
            Cube(subject.transform, new Vector3(.29f, -.22f, -.4f), new Vector3(.55f, .36f, .2f), Color.cyan);
        }
        // Observe deserialization before activation can replace materials or fonts.
        report.instance = new ProbeInventory(subject);
        Write("instantiated");
        if (report.instance.renderers.Length == 0 && report.instance.canvasRenderers.Length == 0)
            throw new InvalidOperationException("No renderer or canvas renderer on subject");
        if (bundle)
            for (int i = 0; i < request.objects.Length; i++)
                SelectBranch(subject.transform.GetChild(i), request.objects[i].branch);
        subject.SetActive(true);
        if (request.particleTime >= 0f) SampleParticles();
        for (int i = 0; i < request.frames; ++i) yield return null;
        if (request.fit) FrameSubject();
        if (request.backdrop) Backdrop();
        report.cameraPosition = view.transform.position;
        report.cameraEuler = view.transform.eulerAngles;
        report.nearClip = view.nearClipPlane;
        report.farClip = view.farClipPlane;
        var end = new WaitForEndOfFrame();
        yield return null;
        yield return end;
        report.sampleTime = Time.time;
        ProbeCapture.Read(report.captures, folder, "subject", view, request.stereo);
#if UNITY_6000_0_OR_NEWER
        if (request.sceneColor.Length != 0)
            ProbeCapture.Read(report.opaque, folder, "opaque", view, request.stereo, ProbeOpaque.Result);
#endif
        report.rendered = new ProbeInventory(subject, true);
        Write("sampled");
        // Same rig and camera without the subject. Capture differences include
        // any light or global effect contributed by the subject.
        subject.SetActive(false);
        yield return null;
        yield return end;
        ProbeCapture.Read(report.captures, folder, "empty", view, request.stereo);
    }

    void PrepareScene()
    {
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = Color.white * request.ambient;
        RenderSettings.fog = false;
        var light = new GameObject("Key").AddComponent<Light>();
        light.type = LightType.Directional;
        light.color = Color.white;
        light.intensity = request.directional;
        light.shadows = request.shadows ? LightShadows.Hard : LightShadows.None;
        light.transform.rotation = Quaternion.Euler(request.keyEuler);
        if (request.shadows)
        {
            QualitySettings.shadows = ShadowQuality.HardOnly;
            QualitySettings.shadowDistance = 50f;
            QualitySettings.shadowCascades = 0;
        }
        RenderSettings.sun = light;
        view = new GameObject("View").AddComponent<Camera>();
        view.tag = "MainCamera";
        view.transform.SetPositionAndRotation(request.position, Quaternion.Euler(request.euler));
        view.clearFlags = CameraClearFlags.SolidColor;
        view.backgroundColor = new Color(.104f, .14f, .18f);
        view.nearClipPlane = request.nearClip;
        view.farClipPlane = request.farClip;
        if (!request.stereo) view.fieldOfView = request.verticalFov;
        view.allowHDR = view.allowMSAA = false;
        view.depthTextureMode = DepthTextureMode.Depth;
        view.useOcclusionCulling = false;
        // Batch players may have no readable swapchain, even on D3D11.
        if (!request.stereo)
        {
            mono = new RenderTexture(640, 640, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            if (!mono.Create()) throw new InvalidOperationException("Cannot create mono target");
            view.targetTexture = mono;
        }
    }

    void InstantiateAddress(Placement p)
    {
        if (Array.BinarySearch(report.addresses, p.address, StringComparer.Ordinal) < 0)
            throw new ArgumentException("Missing exact bundle address " + p.address);
        var obj = bundle.LoadAsset(p.address);
        GameObject instance;
        if (obj is GameObject prefab)
        {
            instance = Instantiate(prefab, subject.transform, false);
            foreach (var c in instance.GetComponentsInChildren<Camera>(true)) c.enabled = false;
        }
        else if (obj is Material material)
        {
            instance = GameObject.CreatePrimitive(PrimitiveType.Quad);
            instance.transform.SetParent(subject.transform, false);
            instance.GetComponent<Renderer>().sharedMaterial = material;
        }
        else throw new InvalidOperationException("Expected a prefab or material at " + p.address);
        instance.name = obj.name;
        if (!p.overrideTransform) return;
        instance.transform.localPosition = p.position;
        instance.transform.localRotation = Quaternion.Euler(p.euler);
        instance.transform.localScale = p.scale;
    }

    // Keep ancestors and references intact. A stale path must never silently
    // select a different sibling. Branches are explicit diagnostic overrides.
    void SelectBranch(Transform root, string branch)
    {
        if (request.forceActive) root.gameObject.SetActive(true);
        if (string.IsNullOrEmpty(branch)) return;
        foreach (string segment in branch.Split('/'))
        {
            int separator = segment.IndexOf('-');
            if (separator < 1 || !int.TryParse(segment.Substring(0, separator), out int selected) ||
                selected < 0 || selected >= root.childCount || root.GetChild(selected).name != segment.Substring(separator + 1))
                throw new ArgumentException("Missing branch segment " + segment + " under " + root.name);
            var animator = root.GetComponent<Animator>();
            if (animator) animator.enabled = false;
            var renderer = root.GetComponent<Renderer>();
            if (renderer) renderer.forceRenderingOff = true;
            for (int i = 0; i < root.childCount; i++)
                if (i != selected) root.GetChild(i).gameObject.SetActive(false);
            root = root.GetChild(selected);
            if (request.forceActive) root.gameObject.SetActive(true);
        }
    }

    void SampleParticles()
    {
        var systems = subject.GetComponentsInChildren<ParticleSystem>(true);
        for (int i = 0; i < systems.Length; ++i)
        {
            var ps = systems[i];
            if (!ps.gameObject.activeInHierarchy) continue;
            ps.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            if (ps.useAutoRandomSeed) ps.randomSeed = request.seed + (uint)i;
            ps.Simulate(request.particleTime, false, true, true);
            ps.Pause(false);
        }
    }

    void FrameSubject()
    {
        Bounds bounds = default;
        bool found = false;
        foreach (var r in subject.GetComponentsInChildren<Renderer>(true))
        {
            if (!r.enabled || r.forceRenderingOff || !r.gameObject.activeInHierarchy || r.bounds.extents.sqrMagnitude == 0) continue;
            if (!found) { bounds = r.bounds; found = true; }
            else bounds.Encapsulate(r.bounds);
        }
        var corners = new Vector3[4];
        foreach (var r in subject.GetComponentsInChildren<CanvasRenderer>())
        {
            var canvas = r.GetComponentInParent<Canvas>();
            if (!canvas || canvas.renderMode != RenderMode.WorldSpace || !(r.transform is RectTransform rect)) continue;
            rect.GetWorldCorners(corners);
            if (!found) { bounds = new Bounds(corners[0], Vector3.zero); found = true; }
            foreach (var corner in corners) bounds.Encapsulate(corner);
        }
        if (!found) throw new InvalidOperationException("No active renderer bounds. Supply a fixed camera to diagnose");
        float radius = bounds.extents.magnitude * 1.1f;
        float distance = Mathf.Max(.1f, radius / Mathf.Sin(request.verticalFov * .5f * Mathf.Deg2Rad));
        // A scene-sized prefab can move the fitted camera behind its original
        // far plane. Freeze the new clipping range along with the first pose.
        view.farClipPlane = Mathf.Max(view.farClipPlane, distance + radius);
        view.transform.position = bounds.center - view.transform.forward * distance;
    }

    void Backdrop()
    {
        var parent = view.transform;
        float distance = 20f;
        Cube(parent, new Vector3(-20f, 0, distance), new Vector3(40f, 80f, .01f), new Color(.1f, .36f, .61f));
        Cube(parent, new Vector3(20f, 0, distance), new Vector3(40f, 80f, .01f), new Color(.68f, .31f, .11f));
    }

    void Cube(Transform parent, Vector3 position, Vector3 scale, Color color)
    {
        var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cube.transform.SetParent(parent, false);
        cube.transform.localPosition = position;
        cube.transform.localScale = scale;
        var material = new Material(unlit);
        material.SetColor(material.HasProperty("_BaseColor") ? "_BaseColor" : "_Color", color);
        cube.GetComponent<Renderer>().sharedMaterial = material;
    }
}
