using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ShaderConversion;
using ShaderConversion.Core;
using ShaderConversion.Unity;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using Logger = IPA.Logging.Logger;
using Object = UnityEngine.Object;

namespace AssetBundlePreview
{
    internal sealed class GalleryController : MonoBehaviour
    {
        private const float UpdatePollIntervalSeconds = 0.5f;
        private const float SettledFolderScanPollIntervalSeconds = 2f;
        private const float FolderScanErrorRetryIntervalSeconds = 2f;
        private const int MaximumGalleryConfigurationBytes = 65536;
        private const float MainMenuCameraReadinessTimeoutSeconds = 30f;
        private const float MainMenuSceneSettleDelaySeconds = 1.5f;
        private const float EndOfFrameCaptureTimeoutSeconds = 10f;
        private const float GalleryPngCompletionTimeoutSeconds = 10f;
        private const float NativeParticleSettleDurationSeconds = 1f;
        private const int NativeParticleSettleFrameCount = 2;
        private const float ShaderRegistrationReadinessTimeoutSeconds = 10f;
        private Dictionary<string, PreviewLoadedBundle> bundles = new Dictionary<string, PreviewLoadedBundle>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, JObject> bundleLoading = new Dictionary<string, JObject>(StringComparer.OrdinalIgnoreCase);
        private readonly PreviewShaderCompatibility shaderCompatibility = new PreviewShaderCompatibility();
        private PreviewDependencySession dependencySession;
        private readonly List<Material> ownedMaterials = new List<Material>();
        private readonly Dictionary<Material, PreviewMaterialColorCopy> materialColorCopies = new Dictionary<Material, PreviewMaterialColorCopy>();
        private PreviewMaterialReplacement materialReplacement;
        private Logger logger;
        private string gameDirectory;
        private string directory;
        private string configurationPath;
        private string lastInput;
        private string configurationSha256;
        private GalleryRequest configuration;
        private ConversionMeasurementSession publicationMeasurements;
        private PreviewDiagnosticPublication pendingPublication;
        private string publicationRequestId, publicationConfigurationHash;
        private JObject activeResult;
        private bool activeNormalizeDiagnostics;
        private JArray converterAssemblyIdentities;
        private string activeInput;
        private GameObject root;
        private bool initialized;
        private bool busy;
        private bool rebuild;
        private int generation;
        private float nextPoll;
        private float lastSceneChange;
        private Coroutine endFrameCapture;
        private bool captureSubmitted;
        private Exception captureFailure;
        private FolderDiscovery folderDiscovery;
        private Task<FolderDiscovery.Snapshot> folderScan;
        private readonly CancellationTokenSource folderCancellation = new CancellationTokenSource();
        private JObject folderInventory;
        private string lastScanError;
        private int lastFolderPage;
        private Dictionary<string, long> displayedFolderRevisions;
        private Vector3? nearbyGalleryAnchor;
        private Vector3 nearbyGalleryForward;

        internal void Initialize(Logger log, bool liveFolders = false, int pageSize = FolderDiscovery.DefaultPageSize, string layout = "arc")
        {
            logger = log;
            try
            {
                gameDirectory = Path.GetDirectoryName(Application.dataPath);
                directory = Path.Combine(gameDirectory, "UserData", "AssetBundlePreview");
                Directory.CreateDirectory(directory);
                var maximumDependencyLeases = liveFolders
                    ? (pageSize == FolderAuditControl.LogicalPageSize ? FolderAuditControl.MaximumBatchItems : pageSize)
                    : GalleryRequest.MaximumItems;
                dependencySession = PreviewDependencySession.Create(directory, shaderCompatibility, logger, maximumDependencyLeases);
                configurationPath = Path.Combine(directory, "gallery.json");
                if (liveFolders)
                {
                    // The scanner distinguishes case-sensitive filenames. Reuse must not associate
                    // another file's bundle, source hash or conversion report with this entry.
                    bundles = new Dictionary<string, PreviewLoadedBundle>(StringComparer.Ordinal);
                    bundleLoading = new Dictionary<string, JObject>(StringComparer.Ordinal);
                    folderDiscovery = new FolderDiscovery(gameDirectory, directory, pageSize, layout);
                }
                SceneManager.sceneLoaded += SceneLoaded;
                SceneManager.sceneUnloaded += SceneUnloaded;
                SceneManager.activeSceneChanged += ActiveSceneChanged;
                initialized = true;
                lastSceneChange = Time.realtimeSinceStartup;
                logger.Info(liveFolders
                    ? $"Live folder preview selected: CustomNotes, CustomSabers, CustomPlatforms, CustomAvatars and CustomWalls. Identical sources appear once. {folderDiscovery.PageSize} assets per page in {layout} layout; left/right arrows or folder-page.json select a page. Existing gallery.json is not used."
                    : "Explicit gallery mode selected: " + configurationPath);
            }
            catch (Exception exception)
            {
                logger.Error("Gallery initialization failed: " + exception);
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
            if (!initialized) return;
            ReadPageKeys();
            if (Time.realtimeSinceStartup < nextPoll) return;
            nextPoll = Time.realtimeSinceStartup + UpdatePollIntervalSeconds;
            if (folderDiscovery == null) ReadConfiguration();
            else ReadFolders(); // Poll even while busy so changed content cancels stale work.
            if (busy || !rebuild) return;
            rebuild = false;
            busy = true;
            StartCoroutine(Drive(generation, configuration, lastInput, configurationSha256));
        }

        private void ReadPageKeys()
        {
            if (folderDiscovery == null || folderInventory == null || !Application.isFocused) return;
            var keyboard = Keyboard.current;
            if (keyboard == null) return;
            var left = keyboard.leftArrowKey.wasPressedThisFrame;
            var right = keyboard.rightArrowKey.wasPressedThisFrame;
            if (left == right || SelectCamera() == null) return;
            var selected = EventSystem.current?.currentSelectedGameObject;
            if (selected != null && (selected.GetComponentInParent<TMP_InputField>()?.isFocused == true
                || selected.GetComponentInParent<UnityEngine.UI.InputField>()?.isFocused == true)) return;
            var pageCount = (int?)folderInventory["pageCount"] ?? 0;
            if (pageCount == 0) return;
            var path = Path.Combine(directory, "folder-page.json");
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                // Read the persisted request so rapid taps use the latest page even during a scan.
                var requested = File.Exists(path) ? FolderDiscovery.ParsePage(PreviewControlFile.Read(path)) : 0;
                var current = Math.Min(requested, pageCount - 1);
                var next = left ? Math.Max(0, current - 1) : Math.Min(pageCount - 1, current + 1);
                if (next == current) return;
                File.WriteAllText(temporary, new JObject { ["page"] = next }.ToString(Formatting.None));
                if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
                nextPoll = 0f;
                logger.Info($"Gallery page requested: {next + 1}/{pageCount} by {(left ? "left" : "right")} arrow.");
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException
                || exception is JsonException)
            {
                logger.Warn("Cannot change gallery page: " + exception.Message + " Check folder-page.json and retry.");
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    try { File.Delete(temporary); }
                    catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                    { logger.Warn("Cannot remove owned page-request temporary file: " + exception.Message); }
                }
            }
        }

        private void ReadFolders()
        {
            if (folderScan == null)
            {
                folderScan = Task.Run(() => folderDiscovery.Scan(folderCancellation.Token), folderCancellation.Token);
                return;
            }
            if (!folderScan.IsCompleted) return;
            var parsedFolderMetadata = false;
            try
            {
                var snapshot = folderScan.GetAwaiter().GetResult();
                parsedFolderMetadata = snapshot.ParsedMetadata;
                folderInventory = snapshot.Inventory;
                lastScanError = null;
                var displayedContentChanged = displayedFolderRevisions != null && displayedFolderRevisions.Any(source =>
                    !snapshot.ContentRevisions.TryGetValue(source.Key, out var revision) || revision != source.Value);
                // Publish a loading shell once, then coalesce metadata progress until the
                // selected page settles. Actual source changes and page requests still cancel.
                if (snapshot.Request != null && lastInput != snapshot.Fingerprint
                    && (snapshot.PageReady || configuration == null || lastFolderPage != snapshot.RequestedPage || displayedContentChanged))
                {
                    Invalidate();
                    lastInput = snapshot.Fingerprint;
                    configurationSha256 = Hash(Encoding.UTF8.GetBytes(lastInput));
                    configuration = snapshot.Request;
                    lastFolderPage = snapshot.RequestedPage;
                    displayedFolderRevisions = snapshot.SelectedRevisions;
                }
                nextPoll = Time.realtimeSinceStartup + (snapshot.MoreWork ? 0f : SettledFolderScanPollIntervalSeconds);
            }
            catch (Exception exception)
            {
                if (lastScanError != exception.Message)
                {
                    lastScanError = exception.Message;
                    logger.Error("Live folder scan failed; preserving the current page and retrying: " + exception);
                }
                nextPoll = Time.realtimeSinceStartup + FolderScanErrorRetryIntervalSeconds;
            }
            folderScan = null;
            // Metadata decoding can expand hundreds of MiB even when no card is loaded.
            // Collect once after that task releases its buffers, never during hash-only scans.
            if (parsedFolderMetadata) GC.Collect();
        }

        private void ReadConfiguration()
        {
            string input;
            string hash = null;
            try
            {
                if (!File.Exists(configurationPath)) throw new FileNotFoundException("gallery.json was removed. Restart the game to return to single-request mode, or restore gallery.json to rebuild the gallery.");
                if (new FileInfo(configurationPath).Length > MaximumGalleryConfigurationBytes) throw new InvalidDataException("gallery.json exceeds 64 KiB.");
                var bytes = File.ReadAllBytes(configurationPath);
                if (bytes.Length > MaximumGalleryConfigurationBytes) throw new InvalidDataException("gallery.json exceeds 64 KiB.");
                input = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
                hash = Hash(bytes);
            }
            catch (Exception exception)
            {
                input = "io-error:" + exception.Message;
                if (lastInput == input) return;
                Invalidate();
                lastInput = input;
                configuration = null;
                configurationSha256 = null;
                PublishInvalid(null, exception.Message);
                return;
            }
            if (lastInput == input && configurationSha256 == hash) return;
            Invalidate();
            lastInput = input;
            configurationSha256 = hash;
            configuration = null;
            JObject json = null;
            try
            {
                json = JObject.Parse(input, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                configuration = GalleryRequest.Parse(json, gameDirectory);
                logger.Info("Gallery configuration accepted: " + configuration.Id + "; items: " + configuration.Items.Length + "; SHA256: " + hash);
            }
            catch (Exception exception)
            {
                string safeId = null;
                try { if (json != null) safeId = PreviewRequest.ReadId(json); } catch (ArgumentException) { }
                PublishInvalid(safeId, "Invalid gallery.json: " + exception.Message);
            }
        }

        private void Invalidate()
        {
            generation++;
            pendingPublication?.Cancel();
            rebuild = true;
            if (root != null) root.SetActive(false);
        }

        private IEnumerator Drive(int version, GalleryRequest request, string input, string hash)
        {
            // One owner serializes destruction, bundle unloading, loading and capture.
            yield return Cleanup();
            if (version != generation || request == null) { busy = false; yield break; }
            publicationMeasurements?.Dispose();
            publicationMeasurements = request.MeasureConversion || request.Items.Any(item => item.Preview?.MeasureConversion == true)
                ? ConversionMeasurements.CreateRequest("gallery-publication:" + request.Id) : null;
            publicationRequestId = request.Id; publicationConfigurationHash = hash;
            publicationMeasurements?.SetUnavailable("native-retirement-and-first-usable-frame", "Report publication and runtime snapshot capture do not establish native ownership release or complete camera/eye fulfillment.");
            var result = NewResult(request.Id, hash);
            activeResult = result;
            activeNormalizeDiagnostics = request.NormalizeDiagnostics;
            activeInput = input;
            var operation = BuildAndCapture(request, result);
            Exception failure = null;
            while (true)
            {
                bool moved = false;
                object current = null;
                try
                {
                    if (version != generation) throw new OperationCanceledException("Gallery configuration or scenes changed during rebuild; it will retry after MainMenu settles.");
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
                result["status"] = "error";
                result["error"] = failure.Message;
                result["retryable"] = failure is OperationCanceledException;
                // Screenshot failure alone must not remove a usable VR gallery.
                var keepGallery = version == generation && (bool?)result["galleryReady"] == true && SelectCamera() != null;
                result["galleryRemainsVisible"] = keepGallery;
                logger.Error("Gallery " + request.Id + ": " + failure.Message);
                if (!keepGallery) yield return Cleanup();
            }
            // Invalid/new content already owns the result; an old coroutine must not overwrite it.
            if (lastInput == input && configurationSha256 == hash)
            {
                if (failure == null && initialized && version == generation)
                {
                    try
                    {
                        pendingPublication = new PreviewDiagnosticPublication(result,
                            Path.Combine(directory, "gallery-result.json"), request.NormalizeDiagnostics, publicationMeasurements);
                    }
                    catch (Exception exception) { logger.Error("Cannot prepare gallery-result.json: " + exception.Message); }
                    if (pendingPublication != null)
                    {
                        var publication = pendingPublication;
                        while (!publication.Writing.IsCompleted) yield return null;
                        try
                        {
                            publication.Complete();
                            if (initialized && version == generation && lastInput == input && configurationSha256 == hash)
                                Publish(result, request.NormalizeDiagnostics, publication.TemporaryPath);
                        }
                        catch (OperationCanceledException) when (version != generation || !initialized) { }
                        catch (Exception exception) { logger.Error("Cannot write gallery-result.json: " + exception.Message); }
                        finally { StopPendingPublication(); }
                    }
                }
                else
                {
                    try { Publish(result, request.NormalizeDiagnostics); }
                    catch (Exception exception) { logger.Error("Cannot write gallery-result.json: " + exception.Message); }
                }
            }
            busy = false;
            activeResult = null;
            activeInput = null;
            publicationMeasurements?.Dispose();
            WritePublicationMeasurements();
        }

        private IEnumerator BuildAndCapture(GalleryRequest request, JObject result)
        {
            var buildGeneration = generation;
            var deadline = Time.realtimeSinceStartup + MainMenuCameraReadinessTimeoutSeconds;
            Camera camera;
            while ((camera = SelectCamera()) == null || Screen.width <= 0 || Screen.height <= 0 || Time.realtimeSinceStartup < lastSceneChange + MainMenuSceneSettleDelaySeconds)
            {
                if (Time.realtimeSinceStartup >= deadline)
                    throw new TimeoutException("No active perspective MainMenu camera became ready within 30 seconds. Return to MainMenu to retry. No XR/camera settings were changed.");
                yield return null;
            }
            var font = SelectFont();
            if (font == null)
                throw new InvalidOperationException("Gallery labels cannot be created: no loaded TMP font asset with a supported material and atlas was found. Wait for MainMenu fonts to load and reload MainMenu to retry.");
            materialReplacement = PreviewMaterialReplacement.Capture();
            result["materialReplacementSnapshot"] = materialReplacement.SnapshotDiagnostics();

            var flatForward = Vector3.ProjectOnPlane(camera.transform.forward, Vector3.up);
            if (flatForward.sqrMagnitude < 0.0001f)
                flatForward = Vector3.Cross(Vector3.ProjectOnPlane(camera.transform.right, Vector3.up), Vector3.up);
            if (flatForward.sqrMagnitude < 0.0001f) flatForward = Vector3.forward;
            flatForward.Normalize();
            var surround = request.Layout == "surround";
            var compact = request.Layout == "compact";
            var keepUsableCards = folderDiscovery != null || request.ContinueOnItemError;
            // Close compact previews and rings use the initial viewer height.
            var heightAboveCamera = surround || compact ? 0f : 1f;
            var anchor = camera.transform.position + Vector3.up * heightAboveCamera;
            var nearbyFolderPage = compact && folderDiscovery?.PageSize == 16;
            if (nearbyFolderPage)
            {
                // Keep pages in the same place when the viewer turns toward the keyboard.
                if (!nearbyGalleryAnchor.HasValue)
                {
                    nearbyGalleryAnchor = anchor;
                    nearbyGalleryForward = flatForward;
                }
                anchor = nearbyGalleryAnchor.Value;
                flatForward = nearbyGalleryForward;
            }
            var anchorRotation = Quaternion.LookRotation(flatForward, Vector3.up);
            root = new GameObject("AssetBundlePreview.Gallery");
            Object.DontDestroyOnLoad(root);
            root.transform.SetPositionAndRotation(anchor, anchorRotation);
            result["anchor"] = PreviewDiagnostics.Pose(root.transform);
            result["radius"] = request.Radius;
            result["layout"] = request.Layout;
            result["continueOnItemError"] = keepUsableCards;
            result["spacingDegrees"] = surround ? 360f / request.Columns : request.SpacingDegrees;
            result["size"] = request.Size;
            result["columns"] = request.Columns;
            result["rowSpacing"] = request.RowSpacing;
            result["fitSaberPairCards"] = request.FitSaberPairCards;
            result["heightAboveCamera"] = heightAboveCamera;
            result["camera"] = PreviewDiagnostics.CameraInfo(camera);
            result["cameraStereoEnabled"] = camera.stereoEnabled;
            result["cameraCandidates"] = new JArray(PreviewController.Cameras().Select(PreviewDiagnostics.CameraInfo));
            result["labelFont"] = font.name;
            result["labelFontMaterial"] = font.material.name;
            result["orientationConvention"] = "World-upright " + (surround ? "rings" : "rows of arcs") + " anchored at initial camera horizontal yaw; card +Z points away from viewer; original note front assumed local -Z. Explicit rotationEuler affects a preview-only parent; serialized child transforms are unchanged.";
            var items = new JArray();
            result["items"] = items;
            var cards = new BuiltCard[request.Items.Length];
            var shaderRegistrations = new PreviewShaderRegistration[request.Items.Length];
            var repeatedBundlePaths = FindRepeatedBundlePaths(request.Items, bundles.Comparer);
            var rowCount = (request.Items.Length + request.Columns - 1) / request.Columns;
            TextMeshPro loadingLabel = null;
            if (nearbyFolderPage && request.Items.Length != 0)
                loadingLabel = CreateLabel(new GalleryItem { Label = "Loading page…", Status = "Loading" },
                    anchor + flatForward * request.Radius + Vector3.up * 0.22f, anchorRotation, font, camera, true);
            PublishProgress(request, cards, 0, null);
            for (var index = 0; index < request.Items.Length; index++)
            {
                if (loadingLabel != null) loadingLabel.text = $"Loading {index + 1}/{request.Items.Length}…";
                var item = request.Items[index];
                var single = item.Preview;
                var diagnostics = new JObject
                {
                    ["index"] = index, ["label"] = item.Label, ["status"] = item.Status,
                    ["bundlePath"] = single.BundlePath, ["assetAddress"] = single.AssetAddress,
                    ["childName"] = single.SaberPair ? null : single.ChildName, ["scale"] = single.Scale
                };
                if (single.SaberPair)
                    diagnostics["saberPairFraming"] = request.FitSaberPairCards ? "fitted-to-card-bounds" : "authored-unit-scale";
                if (item.Audit != null) diagnostics["audit"] = item.Audit.DeepClone();
                items.Add(diagnostics);
                var row = index / request.Columns;
                var column = index % request.Columns;
                var rowItems = Math.Min(request.Columns, request.Items.Length - row * request.Columns);
                var angle = surround ? column * (360f / request.Columns)
                    : (column - (rowItems - 1) * 0.5f) * request.SpacingDegrees;
                var direction = Quaternion.AngleAxis(angle, Vector3.up) * flatForward;
                var position = anchor + direction * request.Radius + Vector3.up * ((rowCount - 1) * 0.5f - row) * request.RowSpacing;
                var card = new BuiltCard { Position = position, Rotation = Quaternion.LookRotation(direction, Vector3.up) };
                cards[index] = card;
                diagnostics["angleDegrees"] = angle;
                diagnostics["row"] = row;
                diagnostics["column"] = column;
                PublishProgress(request, cards, index, item.Label);
                var build = BuildVisibleCard(request, item, index, diagnostics, card, camera, buildGeneration, repeatedBundlePaths);
                Exception itemFailure = null;
                try
                {
                    while (true)
                    {
                        bool moved = false;
                        object current = null;
                        try { moved = build.MoveNext(); if (moved) current = build.Current; }
                        catch (Exception exception) { itemFailure = exception; }
                        if (itemFailure != null || !moved) break;
                        yield return current;
                    }
                }
                finally { (build as IDisposable)?.Dispose(); build = null; }
                if (itemFailure != null)
                {
                    if (itemFailure is OperationCanceledException
                        || !keepUsableCards && !(itemFailure is PreviewGrabPassBlockedException)) throw itemFailure;
                    FailCard(card, diagnostics, itemFailure.Message);
                    itemFailure = null;
                }
                shaderRegistrations[index] = card.Failed ? null : card.Registration;
                CreateCardLabel(item, diagnostics, card, font, camera, compact, keepUsableCards);
                if (CanReleaseFailedCardBundle(cards, index, card))
                {
                    var release = ReleaseFailedCardBundle(card, diagnostics);
                    Exception releaseFailure = null;
                    try
                    {
                        while (true)
                        {
                            bool moved = false;
                            object current = null;
                            try { moved = release.MoveNext(); if (moved) current = release.Current; }
                            catch (Exception exception) { releaseFailure = exception; }
                            if (releaseFailure != null || !moved) break;
                            yield return current;
                        }
                    }
                    finally { (release as IDisposable)?.Dispose(); release = null; }
                    if (releaseFailure != null)
                    {
                        RecordFailedCardReleaseError(diagnostics, releaseFailure);
                        logger.Warn("Preview bundle release after a pre-registration failure was incomplete for "
                            + item.Label + ": " + releaseFailure.Message + ". The gallery will continue and the existing owner retains the bundle.");
                    }
                }
                // Conversion and rejection leave large short-lived managed buffers. Reclaim
                // them at this idle boundary, before the next asset raises the live peak.
                if (!card.Pending && item.DiscoveryError == null) GC.Collect();
                diagnostics["managedHeapAfterCollection"] = GC.GetTotalMemory(false);
                PublishProgress(request, cards, index + 1, null);
                logger.Info($"Gallery item ready: {index + 1}/{request.Items.Length}; {item.Label}; {diagnostics["status"]}.");
                yield return null;
            }
            result["shaderCompatibilityRuntime"] = CaptureShaderDiagnostics();
            for (var index = 0; index < request.Items.Length; index++)
            {
                var diagnostics = (JObject)items[index];
                PreviewShaderCompatibility.CaptureRegistration(shaderRegistrations[index], diagnostics);
                if (!string.IsNullOrEmpty(shaderRegistrations[index]?.Error))
                {
                    if (!keepUsableCards) throw new InvalidOperationException(request.Items[index].Label + ": " + shaderRegistrations[index].Error);
                    FailCard(cards[index], diagnostics, shaderRegistrations[index].Error);
                    shaderRegistrations[index] = null;
                    if (cards[index].Label != null)
                    {
                        cards[index].Label.text = compact ? request.Items[index].Label + "\nBlocked" : request.Items[index].Label + "\nerror";
                        cards[index].Label.color = new Color(1f, 0.73f, 0.3f, 1f);
                    }
                }
                if (!cards[index].Failed && !cards[index].Pending && !cards[index].InventoryOnly) diagnostics["renderers"] = PreviewDiagnostics.Renderers(cards[index].Preview.Root);
            }
            result["galleryReady"] = true;
            result["galleryRemainsVisible"] = true;
            result["itemErrorCount"] = cards.Count(card => card.Failed);
            result["itemPendingCount"] = cards.Count(card => card.Pending);
            result["inventoryOnlyCount"] = cards.Count(card => card.InventoryOnly);
            result["labelErrorCount"] = items.Count(item => item["labelError"] != null);
            PublishProgress(request, cards, cards.Length, null);
            if (loadingLabel != null)
            {
                var loadingMaterial = loadingLabel.fontSharedMaterial;
                ownedMaterials.Remove(loadingMaterial);
                Object.Destroy(loadingMaterial);
                Object.Destroy(loadingLabel.gameObject);
            }
            if (folderDiscovery != null && request.Items.Length == 0)
                CreateLabel(new GalleryItem { Label = "No custom assets found", Status = "Check folder-inventory.json" },
                    anchor + flatForward * request.Radius, anchorRotation, font, camera);
            logger.Info("Gallery ready for manual inspection: " + request.Items.Length + " labeled previews; camera stereoEnabled=" + camera.stereoEnabled);
            yield return null;
            var capturePath = Path.Combine(directory, "gallery.png");
            captureSubmitted = false;
            captureFailure = null;
            endFrameCapture = StartCoroutine(CaptureAtEndOfFrame(capturePath, camera, result, shaderRegistrations));
            var frameDeadline = Time.realtimeSinceStartup + EndOfFrameCaptureTimeoutSeconds;
            while (!captureSubmitted)
            {
                if (Time.realtimeSinceStartup >= frameDeadline)
                {
                    StopPendingCapture();
                    throw new TimeoutException("Gallery remains visible, but no end-of-frame screenshot opportunity occurred within 10 seconds. Keep the game rendering and reload MainMenu to retry capture.");
                }
                yield return null;
            }
            if (captureFailure != null) throw captureFailure;
            var captureDeadline = Time.realtimeSinceStartup + GalleryPngCompletionTimeoutSeconds;
            while (!PreviewController.PngReady(capturePath))
            {
                if (Time.realtimeSinceStartup >= captureDeadline)
                    throw new TimeoutException("Gallery remains visible, but ScreenCapture did not produce a complete gallery.png within 10 seconds. Keep the game rendering and reload MainMenu to retry capture.");
                yield return null;
            }
            result["status"] = "captured";
            result["error"] = null;
        }

        private static HashSet<string> FindRepeatedBundlePaths(GalleryItem[] items, IEqualityComparer<string> comparer)
        {
            var repeated = new HashSet<string>(comparer);
            var seen = new HashSet<string>(comparer);
            foreach (var item in items)
            {
                if (item == null || item.InventoryOnly || item.DiscoveryPending
                    || item.DiscoveryError != null || item.Preview == null) continue;
                var bundlePath = item.Preview.BundlePath;
                if (string.IsNullOrEmpty(bundlePath)) continue;
                if (!seen.Add(bundlePath)) repeated.Add(bundlePath);
            }
            return repeated;
        }

        private sealed class BuiltCard
        {
            internal PreviewModel Preview;
            internal GameObject Prefab, Wrapper;
            internal PreviewLoadedBundle Bundle;
            internal string BundlePath;
            internal string AssetAddress;
            internal Vector3 Position;
            internal Quaternion Rotation;
            internal Renderer[] Renderers;
            internal bool[] AuthoredVisibility;
            internal bool OwnsBundle, NoRendererMaterialHandoff;
            internal PreviewShaderRegistrationAttempt RegistrationAttempt;
            internal bool Failed, Pending, InventoryOnly;
            internal PreviewShaderRegistration Registration;
            internal TextMeshPro Label;
        }

        private IEnumerator BuildVisibleCard(GalleryRequest request, GalleryItem item, int index, JObject diagnostics,
            BuiltCard card, Camera camera, int buildGeneration, HashSet<string> repeatedBundlePaths)
            => PreviewMeasurements.Wrap(item.Preview, diagnostics, BuildVisibleCardCore(request, item, index, diagnostics,
                card, camera, buildGeneration, repeatedBundlePaths));

        private IEnumerator BuildVisibleCardCore(GalleryRequest request, GalleryItem item, int index, JObject diagnostics,
            BuiltCard card, Camera camera, int buildGeneration, HashSet<string> repeatedBundlePaths)
        {
            if (item.InventoryOnly)
            {
                card.InventoryOnly = true; diagnostics["status"] = "Inventory only";
                yield break;
            }
            GameObject instance = null;
            try
            {
                var build = BuildCard(item, index, diagnostics, card, camera, buildGeneration, repeatedBundlePaths);
                try { while (build.MoveNext()) yield return build.Current; }
                finally { (build as IDisposable)?.Dispose(); build = null; }
                if (card.Pending) yield break;
                instance = card.Preview.Root;
                var cullingOverrides = new List<KeyValuePair<ParticleSystem, ParticleSystemCullingMode>>();
                // Hidden particle-only previews can pause before any geometry exists for framing.
                // Advance only already-playing emitters during the existing settle, then restore.
                try
                {
                    var hasGeometry = card.Renderers.Any(renderer => renderer && renderer.enabled && renderer.gameObject.activeInHierarchy
                        && (!(renderer is ParticleSystemRenderer) || renderer.GetComponent<ParticleSystem>().particleCount != 0));
                    if (!hasGeometry)
                        foreach (var system in instance.GetComponentsInChildren<ParticleSystem>(true))
                        {
                            var renderer = system.GetComponent<ParticleSystemRenderer>();
                            var main = system.main;
                            if (!system.gameObject.activeInHierarchy || !system.isPlaying || !main.loop
                                || !renderer || !renderer.enabled || !renderer.forceRenderingOff
                                || (main.cullingMode != ParticleSystemCullingMode.Automatic
                                    && main.cullingMode != ParticleSystemCullingMode.PauseAndCatchup)) continue;
                            cullingOverrides.Add(new KeyValuePair<ParticleSystem, ParticleSystemCullingMode>(system, main.cullingMode));
                            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
                        }
                    var settleUntil = Time.realtimeSinceStartup + NativeParticleSettleDurationSeconds;
                    var settleFrame = Time.frameCount + NativeParticleSettleFrameCount;
                    while (Time.realtimeSinceStartup < settleUntil || Time.frameCount < settleFrame) yield return null;
                }
                finally
                {
                    foreach (var pair in cullingOverrides)
                        if (pair.Key) { var main = pair.Key.main; main.cullingMode = pair.Value; }
                }
                diagnostics["particleFramingSettle"] = new JArray(cullingOverrides.Select(pair => new JObject
                {
                    ["path"] = pair.Key ? PreviewDiagnostics.Path(pair.Key.transform) : null,
                    ["originalCullingMode"] = pair.Value.ToString(),
                    ["restoredCullingMode"] = pair.Key ? pair.Key.main.cullingMode.ToString() : null,
                    ["particleCount"] = pair.Key ? (int?)pair.Key.particleCount : null
                }));
                if (camera == null || !camera.isActiveAndEnabled || root == null)
                    throw new InvalidOperationException("MainMenu camera or gallery disappeared during settling. Reload MainMenu to retry.");
                card.Preview.CaptureNoGeometryParticleMaterials(diagnostics, "after-native-settle");
                if (card.Preview.HasPendingNoGeometryCanonicalization && (!initialized || generation != buildGeneration
                    || card.Bundle == null || !card.Bundle.IsLoaded))
                    throw new OperationCanceledException("The owned particle settle lost its current gallery or loaded source lease.");
                card.Preview.CompleteNoGeometryParticleSettle(card.Wrapper, diagnostics);
            }
            finally { card.Preview?.DiscardPendingNoGeometryCanonicalization(); }
            var wrapper = card.Wrapper;
            var before = ActiveBounds(instance);
            diagnostics["boundsBeforeNormalization"] = BoundsInfo(before);
            diagnostics["meshRenderersBeforeNormalization"] = PreviewDiagnostics.Renderers(instance, meshRenderersOnly: true);
            var normalizeBounds = !item.Preview.SaberPair || request.FitSaberPairCards;
            if (normalizeBounds)
            {
                var dimension = Mathf.Max(before.size.x, Mathf.Max(before.size.y, before.size.z));
                if (float.IsNaN(dimension) || float.IsInfinity(dimension) || dimension <= 0)
                    throw new InvalidDataException(item.Label + ": active renderer bounds have no finite positive dimension; cannot normalize this preview.");
                wrapper.transform.localScale *= request.Size / dimension;
                // Fitted saber cards change only their card wrapper; keep authored child transforms untouched.
                if (!item.Preview.SaberPair)
                    PreviewCherryParticleProbe.NormalizeLocalEmitterScale(instance, wrapper.transform.localScale.x, diagnostics);
                diagnostics["meshRenderersAfterNormalizationScale"] = PreviewDiagnostics.Renderers(instance, meshRenderersOnly: true);
                wrapper.transform.position += card.Position - ActiveBounds(instance).center;
            }
            diagnostics["boundsNormalizationApplied"] = normalizeBounds;
            var ownedMaterialCountBeforeHandoffs = ownedMaterials.Count;
            var replacementDiagnostics = materialReplacement.Apply(instance.transform, diagnostics, logger, ownedMaterials);
            card.Preview.CaptureNoGeometryParticleMaterials(diagnostics, "after-material-replacement");
            var preparedColorCopy = shaderCompatibility.PrepareGraphFallback(instance, card.Bundle,
                card.Renderers.Select((renderer, rendererIndex) => new { renderer, forceOff = card.AuthoredVisibility[rendererIndex] })
                    .ToDictionary(pair => pair.renderer, pair => pair.forceOff), out card.Registration);
            PreviewColorOverrides.Apply(instance.transform, item.Preview, diagnostics, logger, ownedMaterials, materialColorCopies, preparedColorCopy);
            card.NoRendererMaterialHandoff = (int?)replacementDiagnostics["replacedSlotCount"] == 0
                && diagnostics["colorOverrides"] is JArray colorOverrides && colorOverrides.Count == 0
                && ownedMaterials.Count == ownedMaterialCountBeforeHandoffs;
            if (preparedColorCopy == null)
                for (var rendererIndex = 0; rendererIndex < card.Renderers.Length; rendererIndex++)
                    card.Renderers[rendererIndex].forceRenderingOff = card.AuthoredVisibility[rendererIndex];
            card.Preview.CaptureNoGeometryParticleMaterials(diagnostics, "before-shader-registration");
            card.RegistrationAttempt = new PreviewShaderRegistrationAttempt(card.Bundle, instance);
            card.Registration = shaderCompatibility.Register(instance, card.Prefab, card.AssetAddress,
                card.Bundle, diagnostics, materialColorCopies, deferDormantSourceNullShaders: true,
                sourceRendererOrigins: card.Preview.SourceRendererOrigins, ownedMaterials: ownedMaterials,
                noGeometryParticleActivations: card.Preview.NoGeometryParticleActivations,
                registrationAttempt: card.RegistrationAttempt);
            diagnostics["previewPose"] = PreviewDiagnostics.Pose(wrapper.transform);
            diagnostics["childPose"] = PreviewDiagnostics.Pose(instance.transform);
            card.Preview.CaptureSaberParts(diagnostics);
            diagnostics["bounds"] = BoundsInfo(ActiveBounds(instance));
            diagnostics["shaderSupported"] = new JArray(instance.GetComponentsInChildren<Renderer>(true).SelectMany(renderer => renderer.sharedMaterials)
                .Select(material => material != null && material.shader != null && material.shader.isSupported));
            var runtimeDeadline = Time.realtimeSinceStartup + ShaderRegistrationReadinessTimeoutSeconds;
            while (card.Registration != null && !card.Registration.IsReady && string.IsNullOrEmpty(card.Registration.Error))
            {
                if (Time.realtimeSinceStartup >= runtimeDeadline)
                {
                    PreviewShaderCompatibility.CaptureRegistration(card.Registration, diagnostics);
                    throw new TimeoutException("Shader runtime readiness timed out. Reload MainMenu or change page to retry.");
                }
                yield return null;
            }
            PreviewShaderCompatibility.CaptureRegistration(card.Registration, diagnostics);
            if (!string.IsNullOrEmpty(card.Registration?.Error)) throw new InvalidOperationException(card.Registration.Error);
            if ((!item.Preview.SaberPair || request.FitSaberPairCards) && card.Registration != null
                && card.Registration.TryFitCurrentGeometry(wrapper.transform, request.Size, card.Position, out var framingBounds))
            {
                diagnostics["framingBounds"] = BoundsInfo(framingBounds);
                diagnostics["previewPose"] = PreviewDiagnostics.Pose(wrapper.transform);
                diagnostics["childPose"] = PreviewDiagnostics.Pose(instance.transform);
                diagnostics["bounds"] = BoundsInfo(ActiveBounds(instance));
            }
            diagnostics["renderers"] = PreviewDiagnostics.Renderers(instance);
            diagnostics["readyFrame"] = Time.frameCount;
        }

        private void CreateCardLabel(GalleryItem item, JObject diagnostics, BuiltCard card, TMP_FontAsset font,
            Camera camera, bool compact, bool keepUsableCards)
        {
            try
            {
                card.Label = CreateLabel(new GalleryItem { Label = item.Label, Status = (string)diagnostics["status"], Preview = item.Preview },
                    card.Position, card.Rotation, font, camera, compact);
                diagnostics["labelPose"] = PreviewDiagnostics.Pose(card.Label.transform);
                diagnostics["labelFontSize"] = card.Label.fontSize;
                diagnostics["labelMaterial"] = card.Label.fontSharedMaterial.name;
                diagnostics["labelRenderers"] = PreviewDiagnostics.Renderers(card.Label.gameObject);
            }
            catch (InvalidOperationException exception) when (keepUsableCards)
            {
                diagnostics["labelError"] = exception.Message;
                logger.Warn("Folder preview label " + item.Label + ": " + exception.Message + " The preview model remains visible.");
            }
        }

        private void PublishProgress(GalleryRequest request, IReadOnlyList<BuiltCard> cards, int completed, string loading)
        {
            var finished = cards.Take(completed).ToArray();
            var pending = finished.Count(card => card.Pending);
            var progress = new JObject
            {
                ["id"] = request.Id, ["page"] = activeResult?["folderSource"]?["page"],
                ["itemCount"] = cards.Count, ["completedItemCount"] = completed,
                ["visibleItemCount"] = finished.Count(card => !card.Failed && !card.Pending && !card.InventoryOnly),
                ["inventoryOnlyCount"] = finished.Count(card => card.InventoryOnly),
                ["itemErrorCount"] = finished.Count(card => card.Failed), ["itemPendingCount"] = pending,
                ["loadingAsset"] = loading, ["frame"] = Time.frameCount,
                ["managedHeapBytes"] = GC.GetTotalMemory(false), ["fullCollectionCount"] = GC.CollectionCount(GC.MaxGeneration),
                ["status"] = completed != cards.Count ? "loading" : pending != 0 ? "waitingForMetadata" : "ready"
            };
            var path = Path.Combine(directory, "gallery-progress.json");
            var temporary = path + ".tmp";
            try
            {
                File.WriteAllText(temporary, progress.ToString(Formatting.None));
                if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            { logger.Warn("Cannot write gallery-progress.json: " + exception.Message); }
        }

        private IEnumerator BuildCard(GalleryItem item, int index, JObject diagnostics, BuiltCard card, Camera camera, int buildGeneration,
            HashSet<string> repeatedBundlePaths)
        {
            if (item.DiscoveryPending)
            {
                card.Pending = true;
                diagnostics["status"] = "Loading";
                diagnostics["discoveryPending"] = true;
                diagnostics["loadingDetail"] = "Waiting for unchanged size and modification time on a separate observation, then selected-page metadata inspection.";
                yield break;
            }
            if (item.DiscoveryError != null) throw new InvalidDataException(item.DiscoveryError);
            var single = item.Preview;
            card.BundlePath = single.BundlePath;
            diagnostics["sourceSha256"] = single.ExpectedSourceSha256;
            PreviewLoadedBundle bundle;
            if (!bundles.TryGetValue(single.BundlePath, out bundle))
            {
                bundle = null;
                var loading = PreviewBundleLoader.Load(single, diagnostics, loaded => bundle = loaded,
                    () => !initialized || generation != buildGeneration, logger,
                    converted => { }, converted => shaderCompatibility.Prepare(converted, camera, (string)diagnostics["assetAddress"], deferDormantSourceNullShaders: true), dependencySession?.Context,
                    graph => shaderCompatibility.Prepare(graph, (string)diagnostics["assetAddress"], camera, deferDormantSourceNullShaders: true),
                    plan => shaderCompatibility.PrepareCurrentUrpForward(plan, camera),
                    plan => shaderCompatibility.PreparePreparedGraph(plan, camera));
                try { while (loading.MoveNext()) yield return loading.Current; }
                finally { (loading as IDisposable)?.Dispose(); loading = null; }
                if (bundle == null || !bundle.IsLoaded)
                    throw new InvalidDataException(item.Label + ": AssetBundle loading returned null. Check CAB identity conflicts, platform, Unity version and game logs. Reload MainMenu or change page to retry.");
                bundles.Add(single.BundlePath, bundle);
                card.Bundle = bundle;
                card.OwnsBundle = true;
                if (repeatedBundlePaths.Contains(single.BundlePath))
                    bundleLoading.Add(single.BundlePath, PreviewLoadMetadata.Capture(single, diagnostics));
            }
            else
            {
                card.Bundle = bundle;
                if (!bundle.IsLoaded)
                {
                    var releaseError = bundle.ReleaseCleanupError;
                    diagnostics["bundleReuseBlockedByPendingRelease"] = new JObject
                    {
                        ["bundlePath"] = single.BundlePath,
                        ["releaseCleanupError"] = releaseError,
                        ["ownershipRetained"] = true
                    };
                    throw new InvalidDataException(item.Label + ": this bundle path is still owned by a prior release operation and cannot be loaded again yet. "
                        + (releaseError ?? "Keep the current preview owner running while it completes ordered cleanup."));
                }
                PreviewLoadMetadata.ApplyCached(single, bundleLoading[single.BundlePath], diagnostics);
            }
            if (single.ConvertShaders)
                diagnostics["status"] = (bool?)diagnostics["conversion"]?["loadedConvertedBytes"] != true ? "Original: SPI unconverted"
                    : (bool?)diagnostics["conversion"]?["isPartial"] == true ? "Partial SPI candidate" : "SPI candidate";
            diagnostics["wholePrefab"] = single.WholePrefab;
            card.AssetAddress = (string)diagnostics["assetAddress"];
            logger.Debug("Getting complete source prefab: " + single.BundlePath);
            card.Prefab = bundle.LoadPrefab(card.AssetAddress);
            logger.Debug("Complete source prefab getter finished: " + single.BundlePath);
            if (card.Prefab == null)
                throw new InvalidDataException(item.Label + ": prefab not found: " + card.AssetAddress + ". Available: " + string.Join(", ", bundle.GetAllAssetNames().Take(32)));
            card.Wrapper = new GameObject("Card " + index + ": " + item.Label);
            card.Wrapper.transform.SetParent(root.transform, false);
            card.Wrapper.SetActive(false);
            card.Wrapper.transform.SetPositionAndRotation(card.Position, card.Rotation);
            card.Wrapper.transform.localScale = Vector3.one * single.Scale;
            var modelParent = card.Wrapper.transform;
            if (single.RotationEuler != Vector3.zero)
            {
                var model = new GameObject("Model orientation");
                model.transform.SetParent(card.Wrapper.transform, false);
                model.transform.localRotation = Quaternion.Euler(single.RotationEuler);
                modelParent = model.transform;
            }
            logger.Debug("Cloning complete source prefab: " + single.BundlePath);
            card.Preview = PreviewModel.Create(card.Prefab, single, modelParent, diagnostics);
            logger.Debug("Complete source prefab clone finished: " + single.BundlePath);
            var instance = card.Preview.Root;
            bundle.PrepareOwnedClone(card.Prefab, instance, card.AssetAddress, diagnostics);
            card.Preview.CaptureNoGeometryParticleMaterials(diagnostics, "after-owned-clone-preparation");
            PreviewShaderCompatibility.ReserveCloneLayer(instance, diagnostics);
            foreach (var collider in instance.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
            foreach (var body in instance.GetComponentsInChildren<Rigidbody>(true)) { body.isKinematic = true; body.detectCollisions = false; }
            diagnostics["disabledColliderCount"] = instance.GetComponentsInChildren<Collider>(true).Length;
            diagnostics["disabledRigidbodyCount"] = instance.GetComponentsInChildren<Rigidbody>(true).Length;
            diagnostics["layerChanges"] = PreviewController.VisibleLayers(instance, camera, logger);
            diagnostics["rotationEuler"] = new JArray(single.RotationEuler.x, single.RotationEuler.y, single.RotationEuler.z);
            // Settling must not flash oversized editor-layout meshes across the menu.
            card.Renderers = instance.GetComponentsInChildren<Renderer>(true);
            card.AuthoredVisibility = card.Renderers.Select(renderer => renderer.forceRenderingOff).ToArray();
            foreach (var renderer in card.Renderers) renderer.forceRenderingOff = true;
            var preparation = card.Preview.WaitForPreparation(diagnostics);
            try { while (preparation.MoveNext()) yield return preparation.Current; }
            finally { (preparation as IDisposable)?.Dispose(); }
            card.Preview.ActivateOwnedClone(card.Wrapper, diagnostics, deferNoGeometryCanonicalization: true);
        }

        private bool CanReleaseFailedCardBundle(BuiltCard[] cards, int index, BuiltCard card)
        {
            if (!card.Failed || !card.OwnsBundle || !card.NoRendererMaterialHandoff || card.Registration != null
                || card.Bundle == null || card.Preview == null || card.RegistrationAttempt == null
                || !(card.Bundle.IsDependencyGraph || card.Bundle.IsLegacyGraphConsumer)
                || !card.RegistrationAttempt.ProvesIdentityMappingFailureBeforeHandoff(card.Bundle, card.Preview.Root)
                || !bundles.TryGetValue(card.BundlePath, out var current) || !ReferenceEquals(current, card.Bundle)) return false;
            for (var previousIndex = 0; previousIndex < index; previousIndex++)
            {
                var previous = cards[previousIndex];
                if (previous != null && !previous.Failed && !previous.Pending && !previous.InventoryOnly
                    && bundles.Comparer.Equals(previous.BundlePath, card.BundlePath)) return false;
            }
            return true;
        }

        private IEnumerator ReleaseFailedCardBundle(BuiltCard card, JObject diagnostics)
        {
            var path = card.BundlePath;
            var bundle = card.Bundle;
            var wrapper = card.Wrapper;
            diagnostics["failedCardNativeRelease"] = new JObject
            {
                ["stage"] = "Identity mapping failed before this card began renderer/material handoff",
                ["bundlePath"] = path,
                ["newlyOwnedByFailedCard"] = true,
                ["otherSuccessfulCardsOnPath"] = false,
                ["cloneDestroyRequested"] = false,
                ["leaseReleaseRequested"] = false,
                ["leaseReleaseCompleted"] = false,
                ["releaseStatus"] = "destroyingFailedClone"
            };
            if (wrapper)
            {
                wrapper.SetActive(false);
                Object.Destroy(wrapper);
                diagnostics["failedCardNativeRelease"]["cloneDestroyRequested"] = true;
            }
            card.Wrapper = null;
            card.Preview = null;
            card.Prefab = null;
            card.Renderers = Array.Empty<Renderer>();
            card.AuthoredVisibility = Array.Empty<bool>();
            card.RegistrationAttempt = null;
            while (wrapper != null) yield return null;

            diagnostics["failedCardNativeRelease"]["cloneDestroyCompleted"] = true;
            Exception releaseRequestError = null;
            try { bundle.Dispose(); }
            catch (Exception exception) { releaseRequestError = exception; }
            if (releaseRequestError != null)
            {
                diagnostics["failedCardNativeRelease"]["releaseStatus"] = "releaseRequestFailed";
                diagnostics["failedCardNativeRelease"]["releaseError"] = releaseRequestError.Message;
                yield break;
            }
            diagnostics["failedCardNativeRelease"]["leaseReleaseRequested"] = true;
            diagnostics["failedCardNativeRelease"]["releaseStatus"] = "waitingForExactLease";
            while (true)
            {
                bool complete = false;
                Exception completionCheckError = null;
                string cleanupError = null;
                try
                {
                    complete = bundle.IsReleaseComplete;
                    cleanupError = bundle.ReleaseCleanupError;
                }
                catch (Exception exception) { completionCheckError = exception; }
                if (completionCheckError != null)
                {
                    diagnostics["failedCardNativeRelease"]["releaseStatus"] = "releaseCheckFailed";
                    diagnostics["failedCardNativeRelease"]["releaseError"] = completionCheckError.Message;
                    yield break;
                }
                if (complete) break;
                if (!string.IsNullOrEmpty(cleanupError))
                {
                    diagnostics["failedCardNativeRelease"]["releaseStatus"] = "cleanupBlocked";
                    diagnostics["failedCardNativeRelease"]["releaseError"] = cleanupError;
                    yield break;
                }
                yield return null;
            }
            diagnostics["failedCardNativeRelease"]["leaseReleaseCompleted"] = true;
            diagnostics["failedCardNativeRelease"]["releaseStatus"] = "released";

            if (bundles.TryGetValue(path, out var current) && ReferenceEquals(current, bundle))
            {
                bundles.Remove(path);
                bundleLoading.Remove(path);
                diagnostics["failedCardNativeRelease"]["bundleEntryRemoved"] = true;
            }
            card.Bundle = null;
            card.OwnsBundle = false;
        }

        private static void RecordFailedCardReleaseError(JObject diagnostics, Exception failure)
        {
            if (diagnostics["failedCardNativeRelease"] is JObject release)
            {
                release["releaseStatus"] = "releaseOperationFailed";
                release["releaseError"] = failure.Message;
            }
        }

        private void FailCard(BuiltCard card, JObject diagnostics, string message)
        {
            message = PreviewPreparationFailure.AddContext(diagnostics, message);
            card.Failed = true;
            card.Registration?.Dispose();
            if (card.Wrapper != null) card.Wrapper.SetActive(false);
            diagnostics["status"] = "error";
            diagnostics["error"] = message;
            logger.Warn("Folder preview " + diagnostics["bundlePath"] + ": " + message);
        }

        private IEnumerator CaptureAtEndOfFrame(string capturePath, Camera camera, JObject result,
            IReadOnlyList<PreviewShaderRegistration> registrations)
        {
            yield return new WaitForEndOfFrame();
            try
            {
                if (camera == null || !camera.isActiveAndEnabled || root == null || !root.activeInHierarchy)
                    throw new InvalidOperationException("MainMenu camera or gallery disappeared before capture. Reload MainMenu to retry.");
                if (File.Exists(capturePath)) File.Delete(capturePath);
                result["captureCamera"] = PreviewDiagnostics.CameraInfo(camera);
                result["pipelineCompatibility"] = PipelineCompatibilityProbe.Capture(camera);
                result["shaderCompatibilityRuntime"] = CaptureShaderDiagnostics();
                for (var index = 0; index < registrations.Count; index++)
                {
                    PreviewShaderCompatibility.CaptureRegistration(registrations[index], (JObject)result["items"][index]);
                    if (registrations[index] != null && !registrations[index].IsReady)
                        throw new InvalidOperationException("Shader runtime services became unavailable before capture: "
                            + (registrations[index].Error ?? "The attached camera did not execute this frame."));
                }
                result["capturePath"] = capturePath;
                result["captureFrame"] = Time.frameCount;
                result["screenWidth"] = Screen.width;
                result["screenHeight"] = Screen.height;
                ScreenCapture.CaptureScreenshot(capturePath);
            }
            catch (Exception exception) { captureFailure = exception; }
            captureSubmitted = true;
            endFrameCapture = null;
        }

        private void StopPendingCapture()
        {
            if (endFrameCapture != null) StopCoroutine(endFrameCapture);
            endFrameCapture = null;
        }

        private TextMeshPro CreateLabel(GalleryItem item, Vector3 center, Quaternion rotation, TMP_FontAsset font, Camera camera, bool compact = false)
        {
            var labelObject = new GameObject("Label: " + item.Label);
            labelObject.transform.SetParent(root.transform, false);
            labelObject.transform.SetPositionAndRotation(center - Vector3.up * (compact ? 0.22f : 0.45f), rotation);
            var label = labelObject.AddComponent<TextMeshPro>();
            label.font = font;
            var material = new Material(font.material) { name = font.material.name + " (AssetBundlePreview label)" };
            ownedMaterials.Add(material);
            label.fontSharedMaterial = material;
            label.richText = false;
            label.text = compact ? item.Label + (item.Status == "Loading" ? "\nLoading" : item.Status == "error" ? "\nBlocked" : "")
                : item.Label + "\n" + item.Status;
            label.color = item.Status == "SPI candidate" ? new Color(0.5f, 1f, 0.65f, 1f) : new Color(1f, 0.73f, 0.3f, 1f);
            label.alignment = TextAlignmentOptions.Center;
            label.textWrappingMode = TextWrappingModes.Normal;
            label.overflowMode = TextOverflowModes.Overflow;
            label.enableAutoSizing = true;
            label.fontSize = compact ? 0.45f : 2f;
            label.fontSizeMin = compact ? 0.2f : 1f;
            label.fontSizeMax = compact ? 0.45f : 2f;
            label.rectTransform.sizeDelta = compact ? new Vector2(0.25f, 0.07f) : new Vector2(0.72f, 0.35f);
            label.ForceMeshUpdate();
            if (label.textInfo == null || label.textInfo.characterCount == 0 || label.GetComponent<Renderer>() == null)
            {
                ownedMaterials.Remove(material);
                Object.Destroy(material);
                Object.Destroy(labelObject);
                throw new InvalidOperationException("TMP could not generate gallery label geometry for '" + item.Label + "'. Check the loaded game's TMP font/material and reload MainMenu.");
            }
            PreviewController.VisibleLayers(labelObject, camera, logger);
            return label;
        }

        private static TMP_FontAsset SelectFont()
        {
            var fallback = TMP_Settings.defaultFontAsset;
            var loaded = Resources.FindObjectsOfTypeAll<TextMeshProUGUI>().Where(text => text != null && text.isActiveAndEnabled)
                .Select(text => text.font).Concat(Resources.FindObjectsOfTypeAll<TMP_FontAsset>());
            return new[] { fallback }.Concat(loaded).FirstOrDefault(font => font != null && font.atlasTexture != null && font.material != null
                && font.material.shader != null && font.material.shader.isSupported);
        }

        private static Camera SelectCamera() => PreviewController.Cameras()
            .Where(camera => camera.gameObject.scene.name == "MainMenu" && !camera.orthographic && camera.targetDisplay == 0)
            .OrderByDescending(camera => camera.stereoEnabled)
            .ThenByDescending(camera => PreviewDiagnostics.Path(camera.transform).IndexOf("fpfc", StringComparison.OrdinalIgnoreCase) >= 0)
            .ThenByDescending(camera => camera.CompareTag("MainCamera"))
            .ThenByDescending(camera => (long)camera.pixelWidth * camera.pixelHeight)
            .ThenByDescending(camera => camera.depth)
            .ThenBy(camera => PreviewDiagnostics.Path(camera.transform), StringComparer.Ordinal).FirstOrDefault();

        private static Bounds ActiveBounds(GameObject instance)
            => PreviewBounds.Active(instance);

        private static JObject BoundsInfo(Bounds bounds) => new JObject
        {
            ["center"] = new JArray(bounds.center.x, bounds.center.y, bounds.center.z),
            ["size"] = new JArray(bounds.size.x, bounds.size.y, bounds.size.z)
        };

        private IEnumerator Cleanup()
        {
            StopPendingPublication();
            while (pendingPublication != null) yield return null;
            StopPendingCapture();
            var oldRoot = root;
            if (oldRoot != null) oldRoot.SetActive(false);
            shaderCompatibility.Dispose();
            root = null;
            while (shaderCompatibility.RequiresBorrowedRootDrain) yield return null;
            if (oldRoot != null) Object.Destroy(oldRoot);
            yield return null;
            while (oldRoot != null) yield return null;
            while (shaderCompatibility.HasPendingCleanup) yield return null;
            foreach (var material in ownedMaterials) if (material != null) Object.Destroy(material);
            ownedMaterials.Clear();
            materialColorCopies.Clear();
            materialReplacement = null;
            yield return null;
            foreach (var bundle in bundles.Values)
            {
                if (bundle == null) continue;
                try { bundle.Dispose(); }
                catch (Exception exception) { logger.Error("Gallery bundle cleanup failed: " + exception.Message
                    + ". The owned bundle is retained and page rebuilding is blocked. Investigate this cleanup failure before restarting; no automatic release retry is performed."); }
            }
            while (dependencySession?.HasOutstandingOwnership == true) yield return null;
            while (bundles.Values.Any(bundle => bundle != null && !bundle.IsReleaseComplete)) yield return null;
            bundles.Clear();
            bundleLoading.Clear();
        }

        private JObject NewResult(string id, string hash)
        {
            var result = PreviewDiagnostics.Environment();
            result["id"] = id;
            result["mode"] = folderDiscovery == null ? "gallery" : "folders";
            if (folderInventory != null) result["folderSource"] = folderInventory.DeepClone();
            result["status"] = "error";
            result["error"] = null;
            result["configurationSha256"] = hash;
            result["capturePath"] = null;
            result["galleryReady"] = false;
            result["pluginVersion"] = typeof(Plugin).Assembly.GetName().Version.ToString();
            result["pluginModuleVersionId"] = typeof(Plugin).Module.ModuleVersionId.ToString();
            try
            {
                var assemblyPath = typeof(Plugin).Assembly.Location;
                if (File.Exists(assemblyPath))
                    using (var stream = File.OpenRead(assemblyPath))
                    using (var sha = SHA256.Create()) result["pluginSha256"] = Hex(sha.ComputeHash(stream));
            }
            catch (Exception exception) { result["pluginHashError"] = exception.Message; }
            if (converterAssemblyIdentities == null)
            {
                converterAssemblyIdentities = new JArray();
                foreach (var assembly in new[] { typeof(BundleConverter).Assembly,
                    typeof(ShaderConversion.Core.ProgramRetargetingPlan).Assembly, typeof(PreviewMonoShaderRuntime).Assembly })
                {
                    var identity = new JObject
                    {
                        ["name"] = assembly.GetName().Name,
                        ["version"] = assembly.GetName().Version.ToString(),
                        ["location"] = assembly.Location,
                        ["moduleVersionId"] = assembly.ManifestModule.ModuleVersionId.ToString(),
                        ["hashSource"] = "file at the loaded assembly location"
                    };
                    try
                    {
                        using (var stream = File.OpenRead(assembly.Location))
                        using (var sha = SHA256.Create()) identity["sha256"] = Hex(sha.ComputeHash(stream));
                    }
                    catch (Exception exception) { identity["hashError"] = exception.Message; }
                    converterAssemblyIdentities.Add(identity);
                }
            }
            result["loadedConverterAssemblies"] = converterAssemblyIdentities.DeepClone();
            result["limitations"] = "Captured means game-view PNG saved, not SPI/stereo proof, visual parity, or CustomNotes loader compatibility. Check in VR manually. Gallery stays world-anchored while the viewer moves.";
            result["shaderDependencies"] = dependencySession?.Capture();
            return result;
        }

        private void PublishInvalid(string id, string message)
        {
            logger.Error(message);
            try
            {
                var result = NewResult(id, configurationSha256);
                result["error"] = message;
                Publish(result);
            }
            catch (Exception exception) { logger.Error("Cannot write gallery configuration error: " + exception.Message); }
        }

        private JObject CaptureShaderDiagnostics()
        {
            using (publicationMeasurements?.Activate())
            using (ConversionMeasurements.BeginSpan("diagnostics.global-runtime-capture"))
                return shaderCompatibility.Capture();
        }

        private void WritePublicationMeasurements()
        {
            if (publicationMeasurements == null) return;
            PreviewMeasurements.WritePublicationSidecar(publicationMeasurements,
                new JObject { ["galleryId"] = publicationRequestId, ["configurationSha256"] = publicationConfigurationHash,
                    ["scope"] = "Global runtime snapshot construction and gallery report publication. Own sidecar serialization/I/O excluded." },
                Path.Combine(directory, "gallery-measurements.json"), message => logger.Warn(message));
        }

        private void Publish(JObject result, bool normalizeDiagnostics = false, string stagedPath = null)
        {
            var measured = (string)result["id"] == publicationRequestId
                && (string)result["configurationSha256"] == publicationConfigurationHash ? publicationMeasurements : null;
            using (var activation = measured?.Activate())
            using (var publication = ConversionMeasurements.BeginSpan("diagnostics.gallery-publication"))
            {
                var path = Path.Combine(directory, "gallery-result.json");
                var temporary = stagedPath ?? path + ".tmp";
                try
                {
                    if (stagedPath == null)
                    {
                        using (ConversionMeasurements.BeginSpan("diagnostics.gallery-serialization-and-file-write"))
                        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.Read))
                            PreviewDiagnosticPublication.Write(stream, result, normalizeDiagnostics);
                    }
                    if (measured != null)
                    {
                        try { measured.Add("diagnostics.gallery.bytes-written", new FileInfo(temporary).Length); }
                        catch (Exception error) { logger.Warn("Measurement byte observation failed: " + error.Message); }
                    }
                    using (ConversionMeasurements.BeginSpan("diagnostics.gallery-atomic-commit"))
                    {
                        if (File.Exists(path)) File.Replace(temporary, path, null);
                        else File.Move(temporary, path);
                    }
                    ConversionMeasurements.Add("diagnostics.gallery.commits");
                    logger.Info("Gallery result: " + result["status"] + "; " + path);
                }
                finally
                {
                    publication?.Dispose();
                    if (measured != null) WritePublicationMeasurements();
                }
            }
        }

        private static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(bytes));
        }
        private static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();

        private void SceneLoaded(Scene scene, LoadSceneMode mode) => SceneChanged("loaded " + scene.name);
        private void SceneUnloaded(Scene scene) => SceneChanged("unloaded " + scene.name);
        private void ActiveSceneChanged(Scene previous, Scene current) => SceneChanged("active " + current.name);
        private void SceneChanged(string reason)
        {
            lastSceneChange = Time.realtimeSinceStartup;
            nearbyGalleryAnchor = null;
            Invalidate();
            logger.Info("Gallery scene changed: " + reason + "; rebuild deferred until MainMenu is ready.");
        }

        private void StopPendingPublication()
        {
            var publication = pendingPublication;
            if (publication == null) return;
            try { publication.Dispose(); }
            catch (Exception exception) { logger.Error("Cannot drain gallery report staging at '" + publication.TemporaryPath + "': " + exception.Message); }
            finally { if (publication.IsDisposed) pendingPublication = null; }
        }

        private void OnDisable()
        {
            if (!initialized) return;
            initialized = false;
            folderCancellation.Cancel();
            if (folderScan == null) folderDiscovery?.Dispose();
            else folderScan.ContinueWith(task => { _ = task.Exception; folderDiscovery?.Dispose(); }, TaskScheduler.Default);
            SceneManager.sceneLoaded -= SceneLoaded;
            SceneManager.sceneUnloaded -= SceneUnloaded;
            SceneManager.activeSceneChanged -= ActiveSceneChanged;
            StopAllCoroutines();
            StopPendingPublication();
            endFrameCapture = null;
            if (activeResult != null && activeInput == lastInput && (string)activeResult["configurationSha256"] == configurationSha256)
            {
                activeResult["status"] = "error";
                activeResult["error"] = "Gallery controller disabled or game exiting before capture completed.";
                activeResult["galleryRemainsVisible"] = false;
                try { Publish(activeResult, activeNormalizeDiagnostics); }
                catch (Exception exception) { logger.Error("Cannot write interrupted gallery result: " + exception.Message); }
            }
            activeResult = null;
            activeInput = null;
            if (root != null) root.SetActive(false);
            shaderCompatibility.Dispose();
            PreviewResourceCleanup.Schedule(root, bundles.Values, ownedMaterials, shaderCompatibility, dependencySession, logger);
            root = null;
            bundles.Clear();
            bundleLoading.Clear();
            ownedMaterials.Clear();
            materialColorCopies.Clear();
            materialReplacement = null;
            busy = false;
        }
    }
}
