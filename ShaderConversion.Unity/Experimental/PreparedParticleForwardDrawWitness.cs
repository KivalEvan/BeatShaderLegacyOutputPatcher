using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity.Experimental
{
    /// <summary>Opt-in GPU witness for owned unlit Billboards. Authored draws stay isolated. Only the stock control can enter normal URP.</summary>
    public sealed class PreparedParticleForwardDrawWitness : IDisposable
    {
        private readonly List<Entry> bodies = new List<Entry>();
        private readonly WitnessPass pass;
        private readonly Action<string> report;
        private readonly bool runPositiveControl;
        private readonly bool compareGeometry;
        private RenderTexture color;
        private RTHandle target;
        private Camera camera;
        private List<ScriptableRendererFeature> installedFeatures;
        private WitnessFeature feature;
        private GameObject surrogate;
        private GameObject normalQuad;
        private MeshRenderer normalQuadRenderer;
        private ParticleSystemRenderer surrogateRenderer;
        private ParticleSystem surrogateSystem;
        private Entry surrogateInput;
        private Material stockControl;
        private Mesh bakedControl;
        private int surrogateFrame;
        private float clearedAt = -1f;
        private int pending, samples, nextFrame, beginMatches, enqueueCount, graphCount, recordedDraws;
        private bool clearOnlyRecorded, controlDraw;
        private bool stopped, reportedInvalidCamera, finished;
        private WitnessSample lastMode;
        private bool traceLifecycle;
        private float lifecycleStart = -1f;
        private int lifecycleStep;
        private Entry cullingControl;
        private ParticleSystemCullingMode originalCulling;

        private enum WitnessSample
        {
            Clear, AuthoredEmitters, AuthoredRenderer, StockRenderer, AuthoredBaked, StockBaked,
            ColorMarker, StockBakedLegacyDepth, NormalQuadOff, NormalQuadOn
        }

        /// <summary>Observes a live emitter in the temporary Vivify test and runs a reversible offscreen-culling control.</summary>
        public void TraceLifecycle(GameObject root, ParticleSystemRenderer renderer)
        {
            if (stopped || !root || !renderer) return;
            foreach (var entry in bodies)
            {
                if (entry.Body.Renderer != renderer || entry.LifecycleRoot) continue;
                entry.LifecycleRoot = root;
                traceLifecycle = true;
                ReportLifecycle(entry, "prepared");
                return;
            }
        }

        private void ReportLifecycle(Entry entry, string phase)
        {
            var system = entry.Source;
            var renderer = entry.Body.Renderer;
            if (!entry.LifecycleRoot || !system || !renderer) return;
            var main = system.main;
            var emission = system.emission;
            report(FormattableString.Invariant($"PARTICLE_LIFECYCLE phase={phase} root={entry.LifecycleRoot.GetInstanceID()} emitter={system.name} renderer={renderer.GetInstanceID()} system={system.GetInstanceID()} frame={Time.frameCount} wall={Time.unscaledTime:F3} elapsed={system.time:F4} particles={system.particleCount} active={system.gameObject.activeInHierarchy} playing={system.isPlaying} paused={system.isPaused} stopped={system.isStopped} emitting={system.isEmitting} emissionModule={emission.enabled} rate={emission.rateOverTime.constant:F2} loop={main.loop} playOnAwake={main.playOnAwake} culling={main.cullingMode} visible={renderer.isVisible} forcedOff={renderer.forceRenderingOff} timeScale={Time.timeScale:F3} systemSpeed={main.simulationSpeed:F3}"));
        }

        private void SampleLifecycle()
        {
            if (!traceLifecycle || lifecycleStep >= 6) return;
            if (lifecycleStart < 0f)
            {
                if (!bodies.Exists(entry => entry.LifecycleRoot && entry.Source && entry.Source.gameObject.activeInHierarchy)) return;
                lifecycleStart = Time.unscaledTime;
            }
            float elapsed = Time.unscaledTime - lifecycleStart;
            float threshold = lifecycleStep switch { 0 => 0f, 1 => .4f, 2 => 1.05f, 3 => 1.45f, 4 => 2.15f, _ => 3.2f };
            if (elapsed < threshold) return;
            string phase = lifecycleStep switch { 0 => "activated", 1 => "baseline-early", 2 => "baseline-late", 3 => "control-early", 4 => "control-late", _ => "restored" };
            foreach (var entry in bodies) ReportLifecycle(entry, phase);
            if (lifecycleStep == 2 && Time.timeScale > 0f)
            {
                foreach (var entry in bodies)
                {
                    var system = entry.Source;
                    if (!entry.LifecycleRoot || !system || !system.gameObject.activeInHierarchy || !system.isPlaying
                        || system.isPaused || system.particleCount != 0) continue;
                    var main = system.main;
                    var emission = system.emission;
                    if (!main.loop || !main.playOnAwake || !emission.enabled || emission.rateOverTime.mode != ParticleSystemCurveMode.Constant
                        || emission.rateOverTime.constant <= 0f || main.cullingMode == ParticleSystemCullingMode.AlwaysSimulate) continue;
                    originalCulling = main.cullingMode;
                    main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
                    cullingControl = entry;
                    ReportLifecycle(entry, "control-enabled");
                    break;
                }
            }
            if (lifecycleStep == 4) RestoreDiagnosticCulling();
            lifecycleStep++;
        }

        private void RestoreDiagnosticCulling()
        {
            var entry = cullingControl;
            cullingControl = null;
            if (entry == null || !entry.Source) return;
            var main = entry.Source.main;
            if (main.cullingMode != ParticleSystemCullingMode.AlwaysSimulate) return;
            main.cullingMode = originalCulling;
            ReportLifecycle(entry, "control-restored");
        }

        /// <summary>Installs a render-pipeline witness that reports diagnostic particle draws and readbacks.</summary>
        /// <remarks>The callback receives lifecycle and draw observations. Enable the positive control to record a known draw and geometry comparison to attach the end-of-camera observer. Dispose the witness on Unity's main thread.</remarks>
        public PreparedParticleForwardDrawWitness(Action<string> report, bool runPositiveControl = false, bool compareGeometry = false)
        {
            this.report = report ?? throw new ArgumentNullException(nameof(report));
            this.runPositiveControl = runPositiveControl;
            this.compareGeometry = compareGeometry;
            pass = new WitnessPass(this);
            RenderPipelineManager.beginCameraRendering += OnCamera;
            if (compareGeometry) RenderPipelineManager.endCameraRendering += AfterCamera;
        }

        private void AfterCamera(ScriptableRenderContext _, Camera current)
        {
            if (current == camera && normalQuadRenderer) normalQuadRenderer.enabled = false;
        }

        /// <summary>Supplies the independently verified stock Unlit shader for the diagnostic comparison.</summary>
        public bool TrySetStockControl(Shader shader)
        {
            if (!compareGeometry || stopped) return false;
            if (stockControl) return true;
            var body = bodies.FirstOrDefault(entry => entry.Body.RenderMode == ParticleSystemRenderMode.Billboard);
            if (body == null) return false;
            if (!shader || !shader.isSupported || shader.passCount != 1 || shader.subshaderCount != 1)
                throw new NotSupportedException("Particle comparison needs the supported single-pass stock shader.");
            string mode = shader.FindPassTagValue(0, new ShaderTagId("LightMode")).name;
            if (string.IsNullOrEmpty(mode)) mode = shader.FindPassTagValue(0, new ShaderTagId("LIGHTMODE")).name;
            if (!string.Equals(mode, "SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException("Stock particle comparison expected the unlit pass, found " + mode + ".");
            var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, enableInstancing = false };
            if (!material.HasProperty("_Color") || !material.HasProperty("_MainTex") || material.renderQueue != 3000)
            {
                Object.DestroyImmediate(material);
                throw new NotSupportedException("Stock particle comparison expected transparent state and native color and texture fields.");
            }
            stockControl = material;
            ConfigureNeutralControl(stockControl);
            surrogateInput = body;
            report("PARTICLE_GPU_WITNESS stock control " + stockControl.shader.name + " pass=0 mode=" + mode);
            return true;
        }

        private static void ConfigureNeutralControl(Material material)
        {
            material.SetColor("_Color", Color.white);
            material.SetTexture("_MainTex", Texture2D.whiteTexture);
            material.SetTextureScale("_MainTex", Vector2.one);
            material.SetTextureOffset("_MainTex", Vector2.zero);
        }

        /// <summary>Records the unaltered native emitter and its own private submission resources.</summary>
        public bool TryAdd(OriginalPreparedGraphCaptureLoadPlan plan, OriginalContentLease lease, PreparedStoredParticleBody body)
        {
            if (stopped || body == null || !body.Renderer || !body.SourceMaterial) return false;
            if (body.MaterialPlan.SceneDepthProgramPairs.Count != 0) return false;
            foreach (var entry in bodies)
                if (entry.Body.Renderer == body.Renderer) return true;
            if (!MatchesUnlitInputProfile(body)) return Hold("candidate is outside the unlit camera/material bank profile");
            var borrow = plan.BorrowParticleForwardShader(lease, body.Carrier, out var shader);
            Entry owned;
            try { owned = new Entry(body, shader, borrow); }
            catch { borrow.Dispose(); throw; }
            if (!owned.NativeBlocksAreCompatible())
            {
                owned.Dispose();
                return Hold("renderer overrides an owned camera/draw input or native constant-buffer group");
            }
            bodies.Add(owned);
            return true;

            bool Hold(string reason)
            {
                report("PARTICLE_GPU_WITNESS skipped " + body.Renderer.name + ": " + reason);
                return false;
            }
        }

        private static bool MatchesUnlitInputProfile(PreparedStoredParticleBody body)
        {
            var indices = new HashSet<int>();
            foreach (var pair in body.MaterialPlan.OriginalProgramPairs) { indices.Add(pair.Vertex); indices.Add(pair.Fragment); }
            var stages = body.MaterialPlan.Report.RuntimeRequirements.Select(r => r.OriginalSpiSource)
                .Where(r => r != null && indices.Contains(r.OriginalProgramIndex)).ToArray();
            return stages.Length == indices.Count && stages.Length != 0
                && stages.All(stage => stage.Textures.All(t => t.BindingName == "_MainTex" && t.UnityDimension == 2)
                    && stage.Buffers.All(bank => ExactBank(bank.Layout))
                    && stage.OriginalBufferViewReads.Count == 0)
                && body.SourceMaterial.HasProperty("_Color") && body.SourceMaterial.HasProperty("_MainTex")
                && (!body.SourceMaterial.GetTexture("_MainTex") || body.SourceMaterial.GetTexture("_MainTex") is Texture2D);
        }

        private static bool ExactBank(RuntimeNativeBufferPlan bank)
        {
            bool Field(RuntimeBufferParameter value)
            {
                if (value.NumericType != UnityShaderNumericType.Float32 || value.ComponentCount != 4) return false;
                int offset = value.ByteOffset;
                int rows = value.MatrixRows;
                int count = value.ArrayCount;
                switch (bank.SourceBufferName)
                {
                    case "$Globals": return bank.ByteSize == 176 && rows == 0 && count == 0
                        && (value.Semantic == "_MainTex_ST" && offset == 64 || value.Semantic == "_Color" && offset == 80);
                    case "UnityPerDraw": return bank.ByteSize == 176 && rows == 4 && count == 0
                        && value.Semantic == "unity_ObjectToWorld" && offset == 0;
                    case "UnityPerCamera": return bank.ByteSize == 128 && rows == 0 && count == 0
                        && value.Semantic == "_ProjectionParams" && offset == 64;
                    case "UnityStereoGlobals": return bank.ByteSize == 1088 && rows == 4 && count == 2
                        && (value.Semantic == "unity_StereoMatrixV" && offset == 128 || value.Semantic == "unity_StereoMatrixVP" && offset == 384);
                    default: return false;
                }
            }
            return bank.Members.Count > 0 && bank.Members.All(member => Field(member.Parameter));
        }

        private void OnCamera(ScriptableRenderContext _, Camera current)
        {
            if (stopped || bodies.Count == 0
                || current == null || current != Camera.main || current.cameraType != CameraType.Game) return;
            SampleLifecycle();
            if (finished || pending != 0 || Time.frameCount < nextFrame) return;
            camera = current;
            beginMatches++;
            if (compareGeometry && stockControl && bakedControl && samples >= 7)
            {
                if (!normalQuad) InitializeNormalQuad();
                if (normalQuadRenderer) normalQuadRenderer.enabled = samples == 8;
            }
            if (runPositiveControl && clearedAt >= 0f && Time.unscaledTime > clearedAt + 0.25f && !surrogate
                && (!compareGeometry || stockControl))
                InitializePositiveControl();
            if (installedFeatures != null) return;
            PinnedUrpContract.Validate();
            var asset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (!asset) return;
            var renderer = camera.TryGetComponent<UniversalAdditionalCameraData>(out var extra)
                ? extra.scriptableRenderer : asset.GetRenderer(-1);
            installedFeatures = PinnedUrpContract.FeatureList.GetValue(renderer) as List<ScriptableRendererFeature>;
            if (installedFeatures == null) return;
            feature = ScriptableObject.CreateInstance<WitnessFeature>();
            feature.hideFlags = HideFlags.HideAndDontSave;
            feature.Owner = this;
            feature.SetActive(true);
            installedFeatures.Add(feature);
            report("PARTICLE_GPU_WITNESS attached " + camera.name);
        }

        private void InitializeNormalQuad()
        {
            if ((camera.cullingMask & 1) == 0) return;
            normalQuad = new GameObject("Stock particle witness mesh control") { hideFlags = HideFlags.HideAndDontSave };
            normalQuad.AddComponent<MeshFilter>().sharedMesh = bakedControl;
            normalQuadRenderer = normalQuad.AddComponent<MeshRenderer>();
            normalQuadRenderer.enabled = false;
            normalQuadRenderer.sharedMaterial = stockControl;
            normalQuadRenderer.shadowCastingMode = ShadowCastingMode.Off;
            normalQuadRenderer.receiveShadows = false;
            report("PARTICLE_GPU_WITNESS normal URP quad layer=" + normalQuad.layer);
        }

        private void InitializePositiveControl()
        {
            if (surrogate != null) return;
            // Use the exact authored Shader, Material and vertex-stream layout, but generate one
            // controlled particle. This is a separate positive control, not an authored-emission claim.
            surrogateInput ??= bodies.FirstOrDefault(body => body.Body.RenderMode == ParticleSystemRenderMode.Billboard);
            if (surrogateInput == null) return;
            if (compareGeometry) ConfigureNeutralControl(surrogateInput.Copy);
            surrogate = new GameObject("Isolated particle draw positive control") { hideFlags = HideFlags.HideAndDontSave };
            surrogate.transform.position = camera.transform.position + camera.transform.forward * 1.4f;
            surrogateSystem = surrogate.AddComponent<ParticleSystem>();
            surrogateSystem.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = surrogateSystem.main;
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.startSpeed = 0; main.startSize = 0.25f; main.startLifetime = 2f; main.startColor = Color.white;
            var emission = surrogateSystem.emission; emission.enabled = false;
            var shape = surrogateSystem.shape; shape.enabled = false;
            surrogateRenderer = surrogate.GetComponent<ParticleSystemRenderer>();
            surrogateRenderer.renderMode = surrogateInput.Body.RenderMode;
            surrogateRenderer.SetActiveVertexStreams(new List<ParticleSystemVertexStream>(surrogateInput.Body.VertexStreams));
            surrogateRenderer.sharedMaterial = stockControl ? stockControl : surrogateInput.Body.SourceMaterial;
            surrogateRenderer.forceRenderingOff = true;
            surrogateSystem.Play();
            surrogateSystem.Emit(1);
            if (compareGeometry) surrogateSystem.Pause(false);
            surrogateFrame = Time.frameCount;
            report("PARTICLE_GPU_WITNESS positive control particleCount=" + surrogateSystem.particleCount);
        }

        private bool PrepareBakedControl()
        {
            if (bakedControl) return true;
            if (Time.frameCount <= surrogateFrame || !surrogateRenderer || surrogateSystem.particleCount != 1) return false;
            var mesh = new Mesh { name = "Isolated baked particle control", hideFlags = HideFlags.HideAndDontSave };
            surrogateRenderer.BakeMesh(mesh, camera, ParticleSystemBakeMeshOptions.BakePosition | ParticleSystemBakeMeshOptions.BakeRotationAndScale);
            if (mesh.vertexCount < 3 || mesh.vertexCount > 64 || mesh.subMeshCount != 1 || mesh.GetIndexCount(0) < 3
                || (mesh.bounds.center - surrogate.transform.position).sqrMagnitude > 0.5f
                || !mesh.HasVertexAttribute(VertexAttribute.Color) || !mesh.HasVertexAttribute(VertexAttribute.TexCoord0))
            {
                report("PARTICLE_GPU_WITNESS baked geometry held vertices=" + mesh.vertexCount + " center=" + mesh.bounds.center);
                Object.Destroy(mesh);
                finished = true;
                return false;
            }
            bakedControl = mesh;
            report("PARTICLE_GPU_WITNESS baked geometry vertices=" + mesh.vertexCount + " indices=" + mesh.GetIndexCount(0)
                + " center=" + mesh.bounds.center);
            return true;
        }

        private sealed class WitnessFeature : ScriptableRendererFeature
        {
            internal PreparedParticleForwardDrawWitness Owner;
            public override void Create() { }
            public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData data)
            {
                var owner = Owner;
                if (owner != null && !owner.stopped && !owner.finished && owner.pending == 0
                    && Time.frameCount >= owner.nextFrame && data.cameraData.camera == owner.camera)
                {
                    owner.enqueueCount++;
                    renderer.EnqueuePass(owner.pass);
                }
            }
        }

        private sealed class Entry : IDisposable
        {
            internal readonly PreparedStoredParticleBody Body;
            internal readonly ParticleSystem Source;
            internal readonly Material Copy;
            internal GameObject LifecycleRoot;
            private readonly IDisposable borrow;
            private readonly GraphicsBuffer view, camera;
            private readonly Vector4[] eyes = new Vector4[68], clip = new Vector4[8];
            private readonly MaterialPropertyBlock slotBlock = new MaterialPropertyBlock(), rendererBlock = new MaterialPropertyBlock();
            private static readonly string[] bankNames = { "UnityStereoGlobals", "UnityPerCamera", "UnityPerDraw", "$Globals" };
            private static readonly int[] protectedBanks = bankNames.Select(Shader.PropertyToID).ToArray();
            private static readonly int[] protectedProperties = { Shader.PropertyToID("unity_StereoMatrixV"),
                Shader.PropertyToID("unity_StereoMatrixVP"), Shader.PropertyToID("_ProjectionParams"), Shader.PropertyToID("unity_ObjectToWorld") };
            private static readonly int MainTexture = Shader.PropertyToID("_MainTex");
            private int peakParticles, liveChecks, rejectedBlocks;
            internal Entry(PreparedStoredParticleBody body, Shader shader, IDisposable borrow)
            {
                Body = body; Source = body.Renderer.GetComponent<ParticleSystem>(); this.borrow = borrow;
                try
                {
                    Copy = new Material(body.SourceMaterial) { shader = shader, hideFlags = HideFlags.HideAndDontSave, enableInstancing = false };
                    foreach (var keyword in shader.keywordSpace.keywords)
                        if (body.SourceMaterial.IsKeywordEnabled(keyword.name)) Copy.EnableKeyword(keyword.name); else Copy.DisableKeyword(keyword.name);
                    Copy.EnableKeyword("ASSET_PIPELINE_COMPATIBILITY");
                    Copy.EnableKeyword("STEREO_INSTANCING_ON");
                    if (Copy.passCount != 1) throw new NotSupportedException("Isolated particle witness needs one executable pass.");
                    view = Create(Copy, "UnityStereoGlobals", eyes);
                    camera = Create(Copy, "UnityPerCamera", clip);
                }
                catch { view?.Dispose(); camera?.Dispose(); if (Copy) Object.DestroyImmediate(Copy); throw; }
            }
            private static GraphicsBuffer Create(Material owner, string name, Vector4[] words)
            {
                var storage = new GraphicsBuffer(GraphicsBuffer.Target.Constant, words.Length, 16);
                try
                {
                    owner.SetConstantBuffer(Shader.PropertyToID(name), storage, 0, words.Length * 16);
                    if (owner.GetConstantBuffer(name).Equals(default(GraphicsBufferHandle)))
                        throw new NotSupportedException("The native Material did not retain the witness input bank " + name + ".");
                    return storage;
                }
                catch { storage.Dispose(); throw; }
            }
            internal bool Eligible()
            {
                if (!Source || !Body.Renderer) return false;
                int count = Source.particleCount;
                peakParticles = Math.Max(count, peakParticles);
                if (!Body.Renderer.enabled || !Body.Renderer.gameObject.activeInHierarchy
                    || Body.Renderer.renderMode != Body.RenderMode || !Body.SourceMaterial) return false;
                liveChecks++;
                if (count == 0) return false;
                if (NativeBlocksAreCompatible()) return true;
                rejectedBlocks++;
                return false;
            }
            internal string Summary() => "PARTICLE_GPU_WITNESS authored " + (Body.Renderer ? Body.Renderer.name : Body.MaterialPlan.PathId.ToString())
                + " peakParticles=" + peakParticles + " liveChecks=" + liveChecks + " rejectedBlocks=" + rejectedBlocks;
            internal bool NativeBlocksAreCompatible()
            {
                foreach (string name in bankNames)
                    if (!Body.SourceMaterial.GetConstantBuffer(name).Equals(default(GraphicsBufferHandle))) return false;
                var renderer = Body.Renderer;
                if (!renderer.HasPropertyBlock()) return true;
                renderer.GetPropertyBlock(slotBlock, 0);
                var block = slotBlock;
                if (slotBlock.isEmpty) { renderer.GetPropertyBlock(rendererBlock); block = rendererBlock; }
                foreach (int id in protectedBanks)
                    if (block.HasConstantBuffer(id)) return false;
                foreach (int id in protectedProperties)
                    if (block.HasProperty(id)) return false;
                if (!block.HasTexture(MainTexture)) return true;
                var texture = block.GetTexture(MainTexture);
                return !texture || texture is Texture2D;
            }
            internal void Upload(CommandBuffer cmd, UniversalCameraData current, bool flipped)
            {
                for (int eye = 0; eye < 2; eye++)
                {
                    var v = current.GetViewMatrix(eye);
                    var vp = PinnedUrpContract.Projection(current, flipped, eye) * v;
                    for (int col = 0; col < 4; col++)
                    {
                        eyes[8 + eye * 4 + col] = v.GetColumn(col);
                        eyes[24 + eye * 4 + col] = vp.GetColumn(col);
                    }
                }
                float far = current.camera.farClipPlane;
                clip[4] = new Vector4(flipped ? -1f : 1f, current.camera.nearClipPlane, far, 1f / far);
                cmd.SetBufferData(view, eyes);
                cmd.SetBufferData(camera, clip);
            }
            internal BankHandles Import(RenderGraph graph) => new BankHandles(graph.ImportBuffer(view), graph.ImportBuffer(camera));
            public void Dispose()
            {
                if (Copy) Object.DestroyImmediate(Copy);
                view.Dispose(); camera.Dispose(); borrow.Dispose();
            }
        }

        private readonly struct BankHandles
        {
            private readonly BufferHandle view, camera;
            internal BankHandles(BufferHandle view, BufferHandle camera)
            { this.view = view; this.camera = camera; }
            internal void Declare(IBaseRenderGraphBuilder builder, AccessFlags access)
            { builder.UseBuffer(view, access); builder.UseBuffer(camera, access); }
        }

        private sealed class WitnessPass : ScriptableRenderPass
        {
            private readonly PreparedParticleForwardDrawWitness owner;
            private sealed class Data
            {
                internal PreparedParticleForwardDrawWitness Owner;
                internal UniversalCameraData Camera;
                internal TextureHandle Color;
                internal Entry[] Draws;
                internal ParticleSystemRenderer Control;
                internal WitnessSample Mode;
                internal Mesh Mesh;
                internal Material Material;
                internal int MaterialPass;
            }
            internal WitnessPass(PreparedParticleForwardDrawWitness owner)
            { this.owner = owner; renderPassEvent = RenderPassEvent.AfterRenderingTransparents; }
            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var current = frameData.Get<UniversalCameraData>();
                if (owner.stopped || owner.pending != 0 || owner.finished || current.camera != owner.camera) return;
                owner.graphCount++;
                bool clearOnly = !owner.clearOnlyRecorded;
                var draws = clearOnly ? Array.Empty<Entry>() : owner.bodies.Where(body => body.Eligible()).ToArray();
                var mode = clearOnly ? WitnessSample.Clear : WitnessSample.AuthoredEmitters;
                bool control = !clearOnly && draws.Length == 0 && owner.surrogateRenderer && owner.surrogateSystem.particleCount > 0;
                if (owner.compareGeometry && !clearOnly)
                {
                    if (!owner.stockControl) return;
                    if (owner.samples >= 2 && !owner.PrepareBakedControl()) return;
                    mode = owner.samples switch
                    {
                        1 => WitnessSample.ColorMarker, 2 => WitnessSample.StockBakedLegacyDepth,
                        3 => WitnessSample.StockBaked, 4 => WitnessSample.StockRenderer,
                        5 => WitnessSample.AuthoredBaked, 6 => WitnessSample.AuthoredRenderer,
                        7 => WitnessSample.NormalQuadOff, _ => WitnessSample.NormalQuadOn
                    };
                    control = mode != WitnessSample.ColorMarker && mode != WitnessSample.NormalQuadOff && mode != WitnessSample.NormalQuadOn;
                    draws = Array.Empty<Entry>();
                }
                else if (control) mode = WitnessSample.AuthoredRenderer;
                if (!owner.compareGeometry && !clearOnly && draws.Length == 0 && !control) return;
                bool stock = mode == WitnessSample.StockRenderer || mode == WitnessSample.StockBaked || mode == WitnessSample.StockBakedLegacyDepth;
                if (control) draws = stock ? Array.Empty<Entry>() : new[] { owner.surrogateInput };
                var active = frameData.Get<UniversalResourceData>().activeColorTexture;
                if (!active.IsValid() || !current.xr.enabled || !current.xr.singlePassEnabled || current.xr.viewCount != 2
                    || current.xr.supportsFoveatedRendering || current.renderType != CameraRenderType.Base
                    || graph.GetTextureDesc(active).dimension != TextureDimension.Tex2DArray)
                {
                    if (!owner.reportedInvalidCamera) owner.report("PARTICLE_GPU_WITNESS held: current two-eye camera attachment is unavailable");
                    owner.reportedInvalidCamera = true; return;
                }
                var info = graph.GetRenderTargetInfo(active);
                if (info.width < 2 || info.height < 2 || info.volumeDepth != 2 || info.width > 4096 || info.height > 4096) return;
                if (mode == WitnessSample.NormalQuadOff || mode == WitnessSample.NormalQuadOn)
                {
                    if (!owner.normalQuadRenderer || info.msaaSamples != 1)
                    {
                        owner.report("PARTICLE_GPU_WITNESS normal URP comparison unavailable: layer or multisampled camera target");
                        owner.finished = true;
                        return;
                    }
                    owner.recordedDraws = 0;
                    owner.controlDraw = false;
                    owner.lastMode = mode;
                    using var tap = graph.AddUnsafePass<Data>("Vivify stock quad camera readback", out var capture);
                    capture.Owner = owner; capture.Color = active;
                    tap.UseTexture(active, AccessFlags.Read);
                    tap.AllowPassCulling(false);
                    tap.SetRenderFunc(static (Data d, UnsafeGraphContext context) =>
                    {
                        RTHandle source = d.Color;
                        if (!source.rt)
                        {
                            d.Owner.report("PARTICLE_GPU_WITNESS normal URP comparison unavailable: camera target is not readable");
                            d.Owner.finished = true;
                            return;
                        }
                        d.Owner.pending++;
                        d.Owner.samples++;
                        CommandBufferHelpers.GetNativeCommandBuffer(context.cmd).RequestAsyncReadback(source.rt, 0, TextureFormat.RGBA32, d.Owner.Read);
                    });
                    return;
                }
                if (!owner.EnsureTarget(info.width, info.height)) return;
                owner.clearOnlyRecorded = true;
                owner.recordedDraws = control ? 1 : draws.Length;
                owner.controlDraw = control;
                owner.lastMode = mode;
                var texture = graph.ImportTexture(owner.target);
                var handles = draws.Select(draw => draw.Import(graph)).ToArray();
                var depth = graph.CreateTexture(new TextureDesc(info.width, info.height) { dimension = TextureDimension.Tex2DArray,
                    slices = 2, depthBufferBits = DepthBits.Depth24, name = "Particle witness private depth" });
                using (var builder = graph.AddUnsafePass<Data>("Vivify isolated particle camera inputs", out var data))
                {
                    data.Owner = owner; data.Camera = current; data.Color = active; data.Draws = draws;
                    builder.UseTexture(active, AccessFlags.Read);
                    foreach (var bank in handles) bank.Declare(builder, AccessFlags.Write);
                    builder.AllowPassCulling(false);
                    builder.SetRenderFunc(static (Data d, UnsafeGraphContext context) =>
                    {
                        bool flip = SystemInfo.graphicsUVStartsAtTop && context.GetTextureUVOrigin(in d.Color) == TextureUVOrigin.BottomLeft;
                        var native = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                        foreach (var body in d.Draws) body.Upload(native, d.Camera, flip);
                    });
                }
                using (var builder = graph.AddRasterRenderPass<Data>("Vivify isolated authored particle witness", out var data))
                {
                    data.Owner = owner; data.Camera = current; data.Color = texture; data.Draws = draws;
                    data.Control = control ? owner.surrogateRenderer : null;
                    data.Mode = mode;
                    data.Mesh = mode == WitnessSample.StockBaked || mode == WitnessSample.StockBakedLegacyDepth
                        || mode == WitnessSample.AuthoredBaked ? owner.bakedControl : null;
                    data.Material = stock ? owner.stockControl : control ? owner.surrogateInput.Copy : null;
                    data.MaterialPass = 0;
                    builder.SetRenderAttachment(texture, 0, AccessFlags.Write);
                    builder.SetRenderAttachmentDepth(depth, AccessFlags.Write);
                    foreach (var bank in handles) bank.Declare(builder, AccessFlags.Read);
                    builder.AllowPassCulling(false);
                    builder.SetRenderFunc(static (Data d, RasterGraphContext context) =>
                    {
                        var clear = d.Mode == WitnessSample.ColorMarker ? Color.blue : Color.clear;
                        // Compare Unity's normalized depth clear to the previous reversed-Z assumption.
                        bool legacyDepthControl = d.Mode == WitnessSample.StockBakedLegacyDepth && SystemInfo.usesReversedZBuffer;
                        context.cmd.ClearRenderTarget(RTClearFlags.All, clear, legacyDepthControl ? 0f : 1f, 0);
                        // Keep the native transform prefix attached to the original emitter.
                        if (d.Mesh) context.cmd.DrawMesh(d.Mesh, Matrix4x4.identity, d.Material, 0, d.MaterialPass);
                        else if (d.Control) context.cmd.DrawRenderer(d.Control, d.Material, 0, d.MaterialPass);
                        else foreach (var body in d.Draws) context.cmd.DrawRenderer(body.Body.Renderer, body.Copy, 0, 0);
                    });
                }
                using (var builder = graph.AddUnsafePass<Data>("Vivify particle witness readback", out var data))
                {
                    data.Owner = owner;
                    builder.UseTexture(texture, AccessFlags.Read);
                    builder.AllowPassCulling(false);
                    builder.SetRenderFunc(static (Data d, UnsafeGraphContext context) =>
                    {
                        d.Owner.pending++;
                        d.Owner.samples++;
                        CommandBufferHelpers.GetNativeCommandBuffer(context.cmd).RequestAsyncReadback(d.Owner.color, 0, d.Owner.Read);
                    });
                }
            }
        }

        private bool EnsureTarget(int width, int height)
        {
            if (target != null) return color && color.width == width && color.height == height;
            var descriptor = new RenderTextureDescriptor(width, height, GraphicsFormat.R8G8B8A8_UNorm, 0)
            { dimension = TextureDimension.Tex2DArray, volumeDepth = 2, msaaSamples = 1, vrUsage = VRTextureUsage.TwoEyes };
            color = new RenderTexture(descriptor) { name = "Vivify isolated particle two-eye witness" };
            if (!color.Create()) { Object.Destroy(color); color = null; return false; }
            target = RTHandles.Alloc(color);
            return true;
        }

        private void Read(AsyncGPUReadbackRequest request)
        {
            pending--;
            nextFrame = Time.frameCount + 12;
            if (stopped) return;
            if (request.hasError || request.layerCount != 2) { report("PARTICLE_GPU_WITNESS readback rejected"); finished = true; return; }
            var left = Count(0); var right = Count(1);
            report("PARTICLE_GPU_WITNESS sample=" + samples + " draws=" + recordedDraws + " left=" + left.Coverage + " right=" + right.Coverage
                + " leftRgb=" + left.Color + " rightRgb=" + right.Color + " control=" + controlDraw + " mode=" + lastMode
                + " leftBlue=" + left.Blue + " rightBlue=" + right.Blue + " leftPink=" + left.Pink + " rightPink=" + right.Pink);
            if (samples == 1 && recordedDraws == 0 && left.Coverage == 0 && right.Coverage == 0) clearedAt = Time.unscaledTime;
            if (lastMode == WitnessSample.ColorMarker) stockControl.SetColor("_Color", Color.magenta);
            if (lastMode == WitnessSample.NormalQuadOn && normalQuadRenderer) normalQuadRenderer.enabled = false;
            finished = compareGeometry ? samples >= 9 : left.Color > 0 && right.Color > 0 || samples >= 12;
            (int Coverage, int Color, int Blue, int Pink) Count(int layer)
            {
                var pixels = request.GetData<Color32>(layer);
                int coverage = 0, rgb = 0, blue = 0, pink = 0;
                for (int i = 0; i < pixels.Length; i++)
                {
                    bool hasRgb = pixels[i].r != 0 || pixels[i].g != 0 || pixels[i].b != 0;
                    if (hasRgb) rgb++;
                    if (hasRgb || pixels[i].a != 0) coverage++;
                    if (pixels[i].r < 8 && pixels[i].g < 8 && pixels[i].b > 247) blue++;
                    if (pixels[i].r > 247 && pixels[i].g < 8 && pixels[i].b > 247) pink++;
                }
                return (coverage, rgb, blue, pink);
            }
        }

        /// <summary>Unhooks camera callbacks, restores the diagnostic culling override, waits for pending GPU readbacks and releases owned objects.</summary>
        public void Dispose()
        {
            if (stopped) return;
            stopped = true;
            RenderPipelineManager.beginCameraRendering -= OnCamera;
            if (compareGeometry) RenderPipelineManager.endCameraRendering -= AfterCamera;
            RestoreDiagnosticCulling();
            report("PARTICLE_GPU_WITNESS retired cameraFrames=" + beginMatches + " enqueued=" + enqueueCount
                + " recorded=" + graphCount + " samples=" + samples + " bodies=" + bodies.Count);
            if (feature)
            {
                feature.Owner = null;
                installedFeatures?.Remove(feature);
                Object.Destroy(feature);
            }
            if (pending != 0) AsyncGPUReadback.WaitAllRequests();
            if (surrogate) Object.DestroyImmediate(surrogate);
            if (normalQuad) Object.DestroyImmediate(normalQuad);
            if (bakedControl) Object.DestroyImmediate(bakedControl);
            if (stockControl) Object.DestroyImmediate(stockControl);
            foreach (var body in bodies) { report(body.Summary()); body.Dispose(); }
            bodies.Clear();
            target?.Release();
            if (color) { color.Release(); Object.Destroy(color); }
        }
    }
}
