using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ShaderConversion;
using ShaderConversion.Unity;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Logger = IPA.Logging.Logger;
using Object = UnityEngine.Object;

namespace AssetBundlePreview
{
    // Unity operations, request handling and capture all run on the game's main thread.
    internal sealed class PreviewController : MonoBehaviour
    {
        private const int MaximumPreviewRequestBytes = 65536;
        private const int PreviewResultWriterBufferCharacters = 65536;
        private const float RequestPollIntervalSeconds = 0.5f;
        private const float CameraReadinessTimeoutSeconds = 30f;
        private const float SceneSettleDelaySeconds = 1.5f;
        private const float PreviewActivationSettleDurationSeconds = 1f;
        private const int PreviewActivationSettleFrameCount = 2;
        private const float ShaderRegistrationReadinessTimeoutSeconds = 10f;
        private const float ScreenshotCompletionTimeoutSeconds = 10f;
        private readonly List<Material> ownedMaterials = new List<Material>();
        private readonly Dictionary<Material, PreviewMaterialColorCopy> materialColorCopies = new Dictionary<Material, PreviewMaterialColorCopy>();
        private PreviewMaterialReplacement materialReplacement;
        private readonly PreviewShaderCompatibility shaderCompatibility = new PreviewShaderCompatibility();
        private PreviewDependencySession dependencySession;
        private Logger logger;
        private string gameDirectory;
        private FileInfo requestFile;
        private string resultsDirectory;
        private string lastInput;
        private string lastCompletedId;
        private float nextPoll;
        private bool initialized;
        private bool busy;
        private bool waitingForCamera;
        private float lastSceneChange;
        private string cancellation;
        private JObject result;
        private bool normalizeDiagnostics;
        private PreviewLoadedBundle bundle;
        private PreviewLoadedBundle retiringBundle;
        private GameObject preview;
        private GameObject retiringPreview;

        internal void Initialize(Logger log)
        {
            logger = log;
            try
            {
                gameDirectory = Path.GetDirectoryName(Application.dataPath);
                var directory = Path.Combine(gameDirectory, "UserData", "AssetBundlePreview");
                requestFile = new FileInfo(Path.Combine(directory, "request.json"));
                resultsDirectory = Path.Combine(directory, "results");
                Directory.CreateDirectory(resultsDirectory);
                dependencySession = PreviewDependencySession.Create(directory, shaderCompatibility, logger);
                SceneManager.sceneLoaded += SceneLoaded;
                SceneManager.sceneUnloaded += SceneUnloaded;
                initialized = true;
                lastSceneChange = Time.realtimeSinceStartup;
                logger.Info("Original asset preview ready. Request file: " + requestFile.FullName);
            }
            catch (Exception exception)
            {
                logger.Error("AssetBundlePreview could not initialize: " + exception);
                dependencySession?.Close();
                enabled = false;
            }
        }

        private void LateUpdate()
        {
            if (initialized) shaderCompatibility.RefreshAnimatedMaterials();
        }

        private void Update()
        {
            if (!initialized || busy || Time.realtimeSinceStartup < nextPoll) return;
            nextPoll = Time.realtimeSinceStartup + RequestPollIntervalSeconds;
            try
            {
                requestFile.Refresh();
                if (!requestFile.Exists) return;
                if (requestFile.Length > MaximumPreviewRequestBytes) throw new InvalidDataException("request.json exceeds 64 KiB.");
                var input = File.ReadAllText(requestFile.FullName);
                if (input == lastInput) return;
                lastInput = input;
                string id;
                JObject json;
                try
                {
                    json = JObject.Parse(input);
                    id = PreviewRequest.ReadId(json);
                }
                catch (Exception exception)
                {
                    PublishInvalid(exception.Message);
                    return;
                }
                if (id == lastCompletedId || File.Exists(ResultPath(id))) return;
                result = PreviewDiagnostics.Environment();
                normalizeDiagnostics = false;
                result["id"] = id;
                result["status"] = "error";
                result["error"] = null;
                result["capturePath"] = null;
                result["sourceSha256"] = null;
                result["limitations"] = "Captured means bundle loaded and game-view PNG saved; it does not establish visual parity, CustomNotes loader compatibility, or stereo/SPI correctness.";
                result["shaderDependencies"] = dependencySession?.Capture();
                PreviewRequest request;
                try { request = PreviewRequest.Parse(json, gameDirectory); }
                catch (Exception exception)
                {
                    CompleteError(exception.Message);
                    result = null;
                    return;
                }
                normalizeDiagnostics = request.NormalizeDiagnostics;
                busy = true;
                cancellation = null;
                StartCoroutine(Drive(PreviewAndCapture(request)));
            }
            catch (Exception exception)
            {
                // A bad file is retried only when its contents or size change, not every frame.
                var signature = "io-error:" + exception.Message;
                if (lastInput == signature) return;
                lastInput = signature;
                PublishInvalid(exception.Message);
            }
        }

        private IEnumerator Drive(IEnumerator operation)
        {
            Exception failure = null;
            while (true)
            {
                bool moved = false;
                object current = null;
                try
                {
                    if (cancellation != null) throw new OperationCanceledException(cancellation);
                    moved = operation.MoveNext();
                    if (moved) current = operation.Current;
                }
                catch (Exception exception) { failure = exception; }
                if (failure != null || !moved) break;
                yield return current;
            }
            (operation as IDisposable)?.Dispose();
            if (failure != null)
            {
                if (result != null)
                {
                    result["retryable"] = failure is OperationCanceledException;
                    result["exception"] = failure.ToString();
                }
                CompleteError(failure.Message);
                DestroyPreview();
                yield return null; // Destroy is deferred. Never reload a shared CAB while its clone survives.
                while (retiringPreview != null) yield return null;
                while (shaderCompatibility.HasPendingCleanup) yield return null;
                yield return RetireMaterials();
                try { UnloadBundle(); }
                catch (Exception exception) { logger.Error("Preview bundle cleanup failed: " + exception.Message); }
                while (dependencySession?.HasOutstandingOwnership == true) yield return null;
                while (!TryCompleteBundleRelease()) yield return null;
            }
            result = null;
            cancellation = null;
            busy = false;
            waitingForCamera = false;
        }

        private IEnumerator PreviewAndCapture(PreviewRequest request)
            => PreviewMeasurements.Wrap(request, result, PreviewAndCaptureCore(request));

        private IEnumerator PreviewAndCaptureCore(PreviewRequest request)
        {
            waitingForCamera = true;
            DestroyPreview();
            yield return null;
            while (retiringPreview != null) yield return null;
            while (shaderCompatibility.HasPendingCleanup) yield return null;
            yield return RetireMaterials();
            UnloadBundle();
            while (dependencySession?.HasOutstandingOwnership == true) yield return null;
            while (!TryCompleteBundleRelease()) yield return null;
            var deadline = Time.realtimeSinceStartup + CameraReadinessTimeoutSeconds;
            Camera camera;
            while ((camera = SelectCamera(request.CameraPrefabAddress != null)) == null || Screen.width <= 0 || Screen.height <= 0
                || Time.realtimeSinceStartup < lastSceneChange + SceneSettleDelaySeconds)
            {
                if (Time.realtimeSinceStartup >= deadline)
                    throw new TimeoutException("No enabled perspective game camera with nonzero viewport/screen became ready within 30 seconds. Wait for the fpfc main menu and submit a new id.");
                yield return null;
            }
            waitingForCamera = false;
            materialReplacement = PreviewMaterialReplacement.Capture();
            result["materialReplacementSnapshot"] = materialReplacement.SnapshotDiagnostics();
            result["bundlePath"] = request.BundlePath;
            result["assetAddress"] = request.AssetAddress;
            if (request.CameraPrefabAddress != null) result["cameraPrefabAddress"] = request.CameraPrefabAddress;
            result["childName"] = request.SaberPair ? null : request.ChildName;
            result["distance"] = request.Distance;
            result["scale"] = request.Scale;
            result["centerBounds"] = request.CenterBounds;
            var loading = PreviewBundleLoader.Load(request, result, loaded => bundle = loaded,
                () => !initialized || cancellation != null, logger,
                converted => { }, converted => shaderCompatibility.Prepare(converted, camera, (string)result["assetAddress"], deferDormantSourceNullShaders: true), dependencySession?.Context,
                graph => shaderCompatibility.Prepare(graph, (string)result["assetAddress"], camera, deferDormantSourceNullShaders: true),
                    plan => shaderCompatibility.PrepareCurrentUrpForward(plan, camera),
                    plan => shaderCompatibility.PreparePreparedGraph(plan, camera));
            try { while (loading.MoveNext()) yield return loading.Current; }
            finally { (loading as IDisposable)?.Dispose(); }
            if (bundle == null || !bundle.IsLoaded)
                throw new InvalidDataException("AssetBundle loading returned null. Check game logs for bundle format, target platform, Unity compatibility or an already-loaded identical CAB id.");
            var assetAddress = (string)result["assetAddress"];
            var prefab = bundle.LoadPrefab(assetAddress);
            if (prefab == null)
                throw new InvalidDataException("Prefab asset not found: " + assetAddress + ". Available addresses: " + string.Join(", ", bundle.GetAllAssetNames().Take(32)));

            preview = new GameObject("AssetBundlePreview.Preview");
            Object.DontDestroyOnLoad(preview);
            preview.SetActive(false);
            var placement = preview.transform;
            if (request.CameraPrefabAddress != null)
            {
                placement = new GameObject("Model placement").transform;
                placement.SetParent(preview.transform, false);
            }
            var modelParent = placement;
            if (request.RotationEuler != Vector3.zero)
            {
                var model = new GameObject("Model orientation");
                model.transform.SetParent(placement, false);
                model.transform.localRotation = Quaternion.Euler(request.RotationEuler);
                modelParent = model.transform;
            }
            var modelPreview = PreviewModel.Create(prefab, request, modelParent, result);
            var instance = modelPreview.Root;
            bundle.PrepareOwnedClone(prefab, instance, assetAddress, result);
            PreviewShaderCompatibility.ReserveCloneLayer(instance, result);
            logger.Info("Source SHA256: " + result["sourceSha256"] + "; selected bundle SHA256: " + result["selectedBundleSha256"]
                + "; missing prefab scripts: " + result["prefabMissingScriptCount"] + " (no loader-compatibility claim)");
            result["rotationEuler"] = new JArray(request.RotationEuler.x, request.RotationEuler.y, request.RotationEuler.z);
            foreach (var collider in instance.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
            foreach (var body in instance.GetComponentsInChildren<Rigidbody>(true))
            {
                body.isKinematic = true;
                body.detectCollisions = false;
            }
            result["disabledColliderCount"] = instance.GetComponentsInChildren<Collider>(true).Length;
            result["disabledRigidbodyCount"] = instance.GetComponentsInChildren<Rigidbody>(true).Length;
            if (instance.GetComponentsInChildren<Renderer>(true).Length == 0)
                throw new InvalidDataException("The selected child contains no renderers.");
            (GameObject Prefab, RenderTexture Target) companion = default;
            Camera sourceProducer = null;
            if (request.CameraPrefabAddress != null)
            {
                companion = bundle.LoadCameraCompanion();
                sourceProducer = companion.Prefab.GetComponentInChildren<Camera>(true);
                if (!sourceProducer || !sourceProducer.enabled || sourceProducer.targetTexture != companion.Target
                    || companion.Target.dimension != TextureDimension.Tex2D)
                    throw new InvalidDataException("The camera companion must retain its enabled camera and original two-dimensional target.");
            }
            result["layerChanges"] = VisibleLayers(instance, camera, logger, sourceProducer ? sourceProducer.cullingMask : 0);
            placement.SetPositionAndRotation(camera.transform.position + camera.transform.forward * request.Distance, camera.transform.rotation);
            placement.localScale = Vector3.one * request.Scale;
            result["orientationConvention"] = "Original note front assumed local -Z; wrapper +Z follows camera.forward. Source child and descendant rotations are unchanged.";
            var preparation = modelPreview.WaitForPreparation(result);
            try { while (preparation.MoveNext()) yield return preparation.Current; }
            finally { (preparation as IDisposable)?.Dispose(); }
            // Settle native producers without exposing draws before their owners register.
            var settlingRenderers = instance.GetComponentsInChildren<Renderer>(true)
                .ToDictionary(renderer => renderer, renderer => renderer.forceRenderingOff);
            foreach (var pair in settlingRenderers) pair.Key.forceRenderingOff = true;
            modelPreview.ActivateOwnedClone(preview, result);
            if (request.CenterBounds && !request.SaberPair)
            {
                // Imported variant roots can retain editor layout offsets. Move only
                // the wrapper; source child transforms and material references stay intact.
                yield return null;
                var bounds = PreviewBounds.Active(instance);
                placement.position += camera.transform.position + camera.transform.forward * request.Distance - bounds.center;
            }
            result["previewPose"] = PreviewDiagnostics.Pose(placement);
            result["childPose"] = PreviewDiagnostics.Pose(instance.transform);
            result["camera"] = PreviewDiagnostics.CameraInfo(camera);
            result["cameraStereoEnabled"] = camera.stereoEnabled;
            result["cameraCandidates"] = new JArray(Cameras().Select(PreviewDiagnostics.CameraInfo));
            logger.Info("Preview camera: " + result["camera"].ToString(Formatting.None));

            var settleUntil = Time.realtimeSinceStartup + PreviewActivationSettleDurationSeconds;
            var settleFrame = Time.frameCount + PreviewActivationSettleFrameCount;
            while (Time.realtimeSinceStartup < settleUntil || Time.frameCount < settleFrame) yield return null;
            if (camera == null || !camera.isActiveAndEnabled || preview == null)
                throw new InvalidOperationException("The selected camera or preview disappeared before capture. Submit a new id after the scene settles.");
            materialReplacement.Apply(instance.transform, result, logger, ownedMaterials);
            var producer = sourceProducer ? ActivateCameraCompanion(companion.Prefab, companion.Target, instance, camera, preview.transform, result) : null;
            var preparedColorCopy = shaderCompatibility.PrepareGraphFallback(instance, bundle, settlingRenderers, out _);
            PreviewColorOverrides.Apply(instance.transform, request, result, logger, ownedMaterials, materialColorCopies, preparedColorCopy);
            if (preparedColorCopy == null)
                foreach (var pair in settlingRenderers)
                    if (pair.Key) pair.Key.forceRenderingOff = pair.Value;
            var registration = shaderCompatibility.Register(instance, prefab, assetAddress, bundle, result, materialColorCopies,
                deferDormantSourceNullShaders: true, sourceRendererOrigins: modelPreview.SourceRendererOrigins, ownedMaterials: ownedMaterials,
                noGeometryParticleActivations: modelPreview.NoGeometryParticleActivations);
            var runtimeDeadline = Time.realtimeSinceStartup + ShaderRegistrationReadinessTimeoutSeconds;
            while (registration != null && !registration.IsReady && string.IsNullOrEmpty(registration.Error))
            {
                if (Time.realtimeSinceStartup >= runtimeDeadline)
                {
                    PreviewShaderCompatibility.CaptureRegistration(registration, result);
                    result["shaderCompatibilityRuntime"] = shaderCompatibility.Capture();
                    throw new TimeoutException("The URP compatibility feature did not fulfill the shader requirements within 10 seconds. Check shaderRuntime diagnostics and submit a new id after MainMenu settles.");
                }
                yield return null;
            }
            PreviewShaderCompatibility.CaptureRegistration(registration, result);
            result["shaderCompatibilityRuntime"] = shaderCompatibility.Capture();
            if (!string.IsNullOrEmpty(registration?.Error)) throw new InvalidOperationException(registration.Error);
            modelPreview.CaptureSaberParts(result);
            result["renderers"] = PreviewDiagnostics.Renderers(instance);
            result["shaderSupported"] = new JArray(instance.GetComponentsInChildren<Renderer>(true)
                .SelectMany(renderer => renderer.sharedMaterials).Select(material => material != null && material.shader != null && material.shader.isSupported));
            result["captureCamera"] = PreviewDiagnostics.CameraInfo(camera);
            result["pipelineCompatibility"] = PipelineCompatibilityProbe.Capture(camera);
            logger.Info("Original preview renderer/material diagnostics: " + result["renderers"].ToString(Formatting.None));
            var capturePath = Path.Combine(resultsDirectory, request.Id + ".png");
            if (File.Exists(capturePath)) File.Delete(capturePath);
            yield return new WaitForEndOfFrame();
            PreviewShaderCompatibility.CaptureRegistration(registration, result);
            result["shaderCompatibilityRuntime"] = shaderCompatibility.Capture();
            if (registration != null && !registration.IsReady)
                throw new InvalidOperationException("Shader runtime services became unavailable before capture: "
                    + (registration.Error ?? "The attached camera did not execute this frame."));
            if (producer)
            {
                if (!producer.isActiveAndEnabled || producer.stereoEnabled || producer.targetTexture != companion.Target || !companion.Target.IsCreated())
                    throw new InvalidOperationException("The offscreen camera did not retain its active mono texture before capture.");
                result["cameraCompanion"]["targetCreated"] = true;
            }
            result["screenWidth"] = Screen.width;
            result["screenHeight"] = Screen.height;
            result["captureFrame"] = Time.frameCount;
            result["capturePath"] = capturePath;
            ScreenCapture.CaptureScreenshot(capturePath);
            var captureDeadline = Time.realtimeSinceStartup + ScreenshotCompletionTimeoutSeconds;
            while (!PngReady(capturePath))
            {
                if (Time.realtimeSinceStartup >= captureDeadline)
                    throw new TimeoutException("ScreenCapture did not produce a complete PNG within 10 seconds: " + capturePath);
                yield return null;
            }
            result["status"] = "captured";
            result["error"] = null;
            PublishResult();
            result = null; // A later scene transition must not overwrite a completed capture result.
        }

        internal static Camera[] Cameras() => Resources.FindObjectsOfTypeAll<Camera>()
            .Where(camera => camera != null && camera.gameObject.scene.IsValid() && camera.gameObject.scene.isLoaded
                && camera.isActiveAndEnabled && camera.pixelWidth > 0 && camera.pixelHeight > 0 && camera.cullingMask != 0).ToArray();

        private static Camera SelectCamera(bool requireDisplayCamera) => Cameras().Where(camera => !camera.orthographic && camera.targetDisplay == 0
                && (!requireDisplayCamera || !camera.targetTexture))
            .OrderByDescending(camera => PreviewDiagnostics.Path(camera.transform).IndexOf("fpfc", StringComparison.OrdinalIgnoreCase) >= 0)
            .ThenByDescending(camera => camera.CompareTag("MainCamera"))
            .ThenByDescending(camera => (long)camera.pixelWidth * camera.pixelHeight)
            .ThenByDescending(camera => camera.depth)
            .ThenBy(camera => PreviewDiagnostics.Path(camera.transform), StringComparer.Ordinal).FirstOrDefault();

        private static Camera ActivateCameraCompanion(GameObject prefab, RenderTexture target, GameObject consumer,
            Camera display, Transform parent, JObject result)
        {
            var materials = consumer.GetComponentsInChildren<Renderer>(true).SelectMany(renderer => renderer.sharedMaterials).Distinct();
            if (!materials.Any(material => material && material.GetTexturePropertyNameIDs().Any(id => material.GetTexture(id) == target)))
                throw new InvalidDataException("The preview instance has no Material sampling the camera companion's exact target.");
            var mount = new GameObject("AssetBundlePreview.CameraCompanion");
            mount.SetActive(false);
            mount.transform.SetParent(parent, false);
            mount.transform.SetPositionAndRotation(display.transform.position, display.transform.rotation);
            var clone = Object.Instantiate(prefab, mount.transform, false);
            var producer = clone.GetComponentInChildren<Camera>(true);
            if (!producer || producer.targetTexture != target)
                throw new InvalidDataException("The cloned camera lost its original shared texture.");
            producer.GetUniversalAdditionalCameraData().allowXRRendering = false;
            mount.SetActive(true);
            result["cameraCompanion"] = new JObject
            {
                ["camera"] = PreviewDiagnostics.CameraInfo(producer), ["textureId"] = target.GetInstanceID(),
                ["width"] = target.width, ["height"] = target.height
            };
            return producer;
        }

        internal static JArray VisibleLayers(GameObject instance, Camera camera, Logger logger, int excludedMask = 0)
        {
            var changes = new JArray();
            int visibleMask = camera.cullingMask & ~excludedMask;
            // Prefer Default. Otherwise choose the first actual bit included by this camera.
            var fallback = 0;
            while (fallback < 32 && (visibleMask & (1 << fallback)) == 0) fallback++;
            if (fallback == 32) throw new InvalidOperationException(excludedMask == 0 ? "Selected camera has no visible layer."
                : "The display camera has no layer excluded by the offscreen camera. The preview would feed back into itself.");
            foreach (var transform in instance.GetComponentsInChildren<Transform>(true))
            {
                var original = transform.gameObject.layer;
                if ((visibleMask & (1 << original)) != 0) continue;
                transform.gameObject.layer = fallback;
                var change = new JObject { ["path"] = PreviewDiagnostics.Path(transform), ["from"] = original, ["to"] = fallback };
                changes.Add(change);
                logger.Info("Preview-only layer change: " + change.ToString(Formatting.None));
            }
            return changes;
        }

        internal static bool PngReady(string path)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (stream.Length < 32) return false;
                    var signature = new byte[8];
                    if (stream.Read(signature, 0, 8) != 8 || !signature.SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return false;
                    stream.Seek(-12, SeekOrigin.End);
                    var end = new byte[12];
                    return stream.Read(end, 0, 12) == 12 && end[0] == 0 && end[1] == 0 && end[2] == 0 && end[3] == 0
                        && end[4] == 'I' && end[5] == 'E' && end[6] == 'N' && end[7] == 'D';
                }
            }
            catch (IOException) { return false; }
        }

        private string ResultPath(string id) => Path.Combine(resultsDirectory, id + ".json");

        private void PublishResult()
        {
            PreviewMeasurements.CaptureCurrent(result);
            var id = (string)result["id"];
            var path = ResultPath(id);
            var temporary = path + ".tmp";
            using (var stream = new StreamWriter(temporary, false, new System.Text.UTF8Encoding(false), PreviewResultWriterBufferCharacters))
            using (var writer = new JsonTextWriter(stream) { Formatting = Formatting.Indented })
                PreviewDiagnosticEvidence.Write(writer, result, normalizeDiagnostics);
            if (File.Exists(path)) File.Delete(path);
            File.Move(temporary, path);
            lastCompletedId = id;
            logger.Info("Preview result " + id + ": " + result["status"] + "; " + path);
        }

        private void CompleteError(string message)
        {
            if (result == null || (string)result["id"] == lastCompletedId) return;
            message = PreviewPreparationFailure.AddContext(result, message);
            result["status"] = "error";
            result["error"] = message;
            logger.Error("Preview request " + result["id"] + " failed: " + message);
            try { PublishResult(); }
            catch (Exception exception) { logger.Error("Cannot write preview result: " + exception.Message); }
            lastCompletedId = (string)result["id"];
        }

        private void PublishInvalid(string message)
        {
            logger.Error("Invalid preview request: " + message);
            var invalid = new JObject { ["id"] = null, ["status"] = "error", ["error"] = message };
            try { File.WriteAllText(Path.Combine(Path.GetDirectoryName(resultsDirectory), "request-error.json"), invalid.ToString(Formatting.Indented)); }
            catch (Exception exception) { logger.Error("Cannot write request-error.json: " + exception.Message); }
        }

        private void DestroyPreview()
        {
            if (preview != null) preview.SetActive(false);
            shaderCompatibility.Dispose();
            if (preview == null) return;
            PreviewResourceCleanup.DestroyWhenUnborrowed(preview, shaderCompatibility);
            retiringPreview = preview;
            preview = null;
        }

        private void UnloadBundle()
        {
            if (bundle == null) return;
            if (retiringPreview != null) throw new InvalidOperationException("Cannot unload a preview bundle before its owned hierarchy is destroyed.");
            if (shaderCompatibility.HasPendingCleanup) throw new InvalidOperationException("Cannot release preview source assets before shader resource ownership drains.");
            if (ownedMaterials.Count != 0) throw new InvalidOperationException("Cannot release preview source assets before owned material copies are destroyed.");
            if (retiringBundle != null) throw new InvalidOperationException("The previous preview bundle has not finished releasing.");
            bundle.Dispose();
            retiringBundle = bundle;
            bundle = null;
        }

        private bool TryCompleteBundleRelease()
        {
            if (retiringBundle == null) return true;
            if (!retiringBundle.IsReleaseComplete) return false;
            // Deferred draw data may still retain the wrapper after its native leases drain.
            retiringBundle = null;
            return true;
        }

        private IEnumerator RetireMaterials()
        {
            foreach (var material in ownedMaterials) if (material != null) Object.Destroy(material);
            if (ownedMaterials.Count != 0) yield return null;
            while (ownedMaterials.Any(material => material != null)) yield return null;
            ownedMaterials.Clear();
            materialColorCopies.Clear();
            materialReplacement = null;
        }

        private void SceneLoaded(Scene scene, LoadSceneMode mode) => SceneChanged("Scene loaded: " + scene.name);
        private void SceneUnloaded(Scene scene) => SceneChanged("Scene unloaded: " + scene.name);

        private void SceneChanged(string reason)
        {
            lastSceneChange = Time.realtimeSinceStartup;
            DestroyPreview();
            if (busy && !waitingForCamera) cancellation = reason + ". Request cancelled; submit a new id after the scene settles.";
            else if (!busy && bundle != null)
            {
                busy = true;
                cancellation = null;
                StartCoroutine(Drive(SceneCleanup()));
            }
        }

        private IEnumerator SceneCleanup()
        {
            yield return null;
            while (retiringPreview != null) yield return null;
            while (shaderCompatibility.HasPendingCleanup) yield return null;
            yield return RetireMaterials();
            UnloadBundle();
            while (dependencySession?.HasOutstandingOwnership == true) yield return null;
            while (!TryCompleteBundleRelease()) yield return null;
        }

        private void OnDisable()
        {
            if (!initialized) return;
            initialized = false;
            SceneManager.sceneLoaded -= SceneLoaded;
            SceneManager.sceneUnloaded -= SceneUnloaded;
            StopAllCoroutines();
            if (busy) CompleteError("Preview controller disabled or game exiting before completion.");
            if (preview != null) preview.SetActive(false);
            if (retiringPreview != null) retiringPreview.SetActive(false);
            shaderCompatibility.Dispose();
            PreviewResourceCleanup.Schedule(preview != null ? preview : retiringPreview, new[] { bundle, retiringBundle }.Where(owner => owner != null).ToArray(), ownedMaterials,
                shaderCompatibility, dependencySession, logger);
            preview = null;
            retiringPreview = null;
            bundle = null;
            retiringBundle = null;
            ownedMaterials.Clear();
            materialColorCopies.Clear();
            materialReplacement = null;
            result = null;
            busy = false;
        }
    }
}
