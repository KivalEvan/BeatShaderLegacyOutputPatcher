using System;
using System.Reflection;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.XR;

namespace AssetBundlePreview
{
    // Depends on the private health-warning view layout. Shared with the standalone preview probe.
    internal sealed class VrPreviewAutoAgree : MonoBehaviour
    {
        private const float StartupTimeoutSeconds = 120f;
        private const float PollIntervalSeconds = 0.5f;
        private static readonly FieldInfo ContinueButtonField = typeof(HealthWarningViewController)
            .GetField("_continueButton", BindingFlags.Instance | BindingFlags.NonPublic);
        private Func<bool> previewActive;
        private Action<string> info;
        private Action<string> warning;
        private HealthWarningFlowCoordinator flow;
        private HealthWarningViewController view;
        private UnityEngine.UI.Button button;
        private Task completion;
        private float deadline;
        private float nextDiscovery;
        private int readyFrame = -1;
        private bool initialized;

        internal string State { get; private set; } = "NotInitialized";
        internal int InvocationCount { get; private set; }
        internal int ButtonInstanceId { get; private set; }
        internal int ViewInstanceId { get; private set; }
        internal int FlowInstanceId { get; private set; }

        // Call once on Unity's main thread, after successful preview-controller initialization.
        // The predicate must become false when that preview is disabled or destroyed.
        internal void Initialize(Func<bool> isPreviewActive, Action<string> logInfo, Action<string> logWarning, bool autoAgree = true)
        {
            if (initialized) throw new InvalidOperationException("VR auto-agree is a one-shot startup helper.");
            previewActive = isPreviewActive ?? throw new ArgumentNullException(nameof(isPreviewActive));
            info = logInfo ?? throw new ArgumentNullException(nameof(logInfo));
            warning = logWarning ?? throw new ArgumentNullException(nameof(logWarning));
            initialized = true;
            deadline = Time.realtimeSinceStartup + StartupTimeoutSeconds;
            State = "WaitingForStartup";
            if (!autoAgree) Finish("Disabled", "Disabled by autoAgreeInVr=false.");
            else if (Array.Exists(Environment.GetCommandLineArgs(), argument =>
                string.Equals(argument.TrimStart('-'), "fpfc", StringComparison.OrdinalIgnoreCase)))
                Finish("FlatMode", "fpfc startup: no button will be invoked.");
            else if (ContinueButtonField == null || ContinueButtonField.FieldType != typeof(UnityEngine.UI.Button))
                Finish("UnsupportedGame", "The pinned health-warning button contract is unavailable. Use Agree manually.", true);
        }

        private void Update()
        {
            if (!initialized) return;
            try { Tick(); }
            catch (Exception exception)
            {
                Finish("Error", "Stopped: " + exception.Message + " Use Agree manually; no retry will occur.", true);
            }
        }

        private void Tick()
        {
            if (!previewActive()) { Finish("PreviewDisabled", "Preview is no longer active; no button will be invoked."); return; }
            if (Time.realtimeSinceStartup >= deadline)
            {
                Finish("TimedOut", "No ready VR health-warning button within 120 seconds. Use Agree manually, or disable autoAgreeInVr.", true);
                return;
            }
            if (view == null)
            {
                if (ViewInstanceId != 0) { Finish("ContextChanged", "The observed health-warning view was destroyed; no button will be invoked."); return; }
                if (Time.realtimeSinceStartup < nextDiscovery) return;
                nextDiscovery = Time.realtimeSinceStartup + PollIntervalSeconds;
                foreach (var menu in UnityEngine.Object.FindObjectsByType<MainMenuViewController>(FindObjectsSortMode.None))
                    if (menu.isActivated && menu.isActiveAndEnabled)
                    { Finish("AlreadyAtMainMenu", "Main menu is already active; no button will be invoked."); return; }
                foreach (var candidate in UnityEngine.Object.FindObjectsByType<HealthWarningFlowCoordinator>(FindObjectsSortMode.None))
                {
                    if (!candidate.isActivated || !candidate.isActiveAndEnabled || candidate.topViewController == null) continue;
                    if (flow != null) { Finish("AmbiguousFlow", "Multiple active health-warning flows; use Agree manually.", true); return; }
                    flow = candidate;
                }
                if (flow == null) return;
                if (flow.topViewController.GetType() != typeof(HealthWarningViewController))
                {
                    Finish("OtherStartupPrompt", "Startup shows " + flow.topViewController.GetType().Name + "; handle it manually. Only the health-warning Agree screen is supported.");
                    return;
                }
                var healthWarning = (HealthWarningViewController)flow.topViewController;
                if (!healthWarning.isActivated) { flow = null; return; }
                view = healthWarning;
                button = (UnityEngine.UI.Button)ContinueButtonField.GetValue(view);
                completion = view.WaitForCompletionAsync();
                FlowInstanceId = flow.GetInstanceID();
                ViewInstanceId = view.GetInstanceID();
                ButtonInstanceId = button == null ? 0 : button.GetInstanceID();
                State = "WaitingForReady";
            }
            if (completion == null || button == null)
            { Finish("UnsupportedView", "Health-warning completion or button is missing; use Agree manually.", true); return; }
            if (completion.IsCompleted)
            { Finish("AlreadyCompleted", "Health warning was completed before automation; no button will be invoked."); return; }
            if (flow == null || !flow.isActivated || flow.topViewController != view || flow.childFlowCoordinator != null || view.childViewController != null)
            { Finish("ContextChanged", "Health-warning context changed; no button will be invoked."); return; }
            if (!XRSettings.enabled || !XRSettings.isDeviceActive || !flow.isActiveAndEnabled || flow.isInTransition ||
                !view.isActiveAndEnabled || !view.isActivated || !view.isInViewControllerHierarchy || view.isInTransition ||
                !view.enableUserInteractions || !button.isActiveAndEnabled || !button.gameObject.activeInHierarchy || !button.IsInteractable())
            { readyFrame = -1; return; }
            // Allow an entire ready frame after HMUI activation/binding and any transition.
            if (readyFrame < 0) { readyFrame = Time.frameCount; return; }
            if (Time.frameCount == readyFrame) return;
            InvocationCount = 1;
            State = "Invoking";
            enabled = false; // Disable before the event: synchronous scene transitions cannot cause a second invocation.
            info("VR preview auto-agree: invoking HealthWarningViewController._continueButton.onClick once; flow=" +
                FlowInstanceId + ", view=" + ViewInstanceId + ", button=" + ButtonInstanceId + ".");
            button.onClick.Invoke();
            State = "Invoked";
            info("VR preview auto-agree: native button event returned; completion=" + completion.IsCompleted + ". Subsequent prompts remain manual.");
        }

        private void Finish(string state, string message, bool failed = false)
        {
            State = state;
            enabled = false;
            (failed ? warning : info)("VR preview auto-agree: " + message);
        }
    }
}
