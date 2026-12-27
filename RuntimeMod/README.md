# Beat Shader Runtime

**Beat Shader Runtime** is the shared BSIPA plugin for **Beat Shader Legacy Output Patcher (BSLOP)**. The experimental `BeatShaderRuntime` 0.1.0 build targets Beat Saber **1.47.0** (build 38915), Unity 6000.3.19f1, URP 17.3 with Render Graph and Direct3D 11. It supplies a shared shader host, game lighting and bloom/fog observations. Each consuming mod gets its own client.

The plugin does not scan custom folders or select a saber. A consuming mod loads the bundle, instantiates its prefab and supplies any animation, trail geometry or effect events. Installing the plugin alone will not change what an existing loader draws.

## Install a runtime build

1. Use a compatible BSIPA installation. The plugin manifest declares `BSIPA ^4.3.7`.
2. With the game closed, place `BeatShaderRuntime.dll` in `Plugins` and the matching adapter, converter, Core and their dependencies in `Libs`. Check for conflicting copies in other mods. Keep the game's own Unity assemblies.
3. On startup look for `Shared shader runtime available.` in the log. This confirms service publication. Verify each consumer's registration separately.

A consumer controls which assets to load and how to bind them. The runtime only publishes shared services.

## Prepared consumer flow

Reference `ShaderConversion.dll`, `ShaderConversion.Core.dll` and `ShaderConversion.Unity.dll` from the same build. The shared provider is discoverable through the adapter. A consumer can avoid a direct assembly reference to `BeatShaderRuntime.dll`. If your mod requires the plugin, declare the dependency under its BSIPA ID `BeatShaderRuntime`.

Acquire the client once after the provider starts. The following example assumes your mod supports prepared groups on shared cameras. Keep the client, the recipe and the binding with their respective owners.

```csharp
using System;
using ShaderConversion.Unity;
using UnityEngine;

public static class RuntimeClientExample
{
    public static LegacyShaderRuntimeHost.Client OpenClient(
        out INativeShaderResources resources)
    {
        var provider = LegacyShaderRuntimeServices.Current;
        if (provider == null)
            throw new NotSupportedException("The shared shader runtime is unavailable.");
        resources = provider.NativeResources;
        return provider.CreateClient("Example asset loader");
    }

    public static PreparedRootCompatibilityBinding BindClone(
        PreparedRootCompatibilityPlan recipe, GameObject ownedClone,
        GameObject inactiveSourceProjection)
    {
        var cohort = recipe.ChooseCohort(PreparedCompatibilityViewPolicy.SharedCameras);
        var binding = recipe.Bind(ownedClone, cohort, inactiveSourceProjection);
        binding.PrepareForRegistration();
        return binding;
    }
}
```

The example stops before registration. It assumes the clone retains its original Material arrays. If your mod creates color copies, record them before calling `PrepareForRegistration`.

1. On a worker, prepare the original bytes and input policy. Follow the [standalone loading contract](../ShaderConversion.Unity/README.md#prepare-and-bind-a-standalone-archive). A complete update without a forward plan has no forward roles to register.
2. On Unity's main thread, load the exact prepared bytes, resolve their object addresses and construct `LoadedCurrentUrpForwardBundle`. Retain any loaded fallback companion. Keep the original prefab and a separate inactive planning copy.
3. Create the recipe with `loaded.PrepareRootCompatibility(source, resources, loadedFallback, ownedInactivePlanningCopy)`. Reuse it while the source, provider, policy and ownership remain valid.
4. Record every clone renderer's authored `forceRenderingOff` and `renderingLayerMask` before changing either. Bind the clone with its own inactive source projection.
5. Follow `binding.RegistrationCohort` and the [registration table](../ShaderConversion.Unity/README.md#plan-bind-and-register-clones). If `binding.HasOriginalGroups` is false, use `client.RegisterNativeCompatibility(binding, authoredForceOff, acquired)`. Capture the registration handle in `acquired` so it survives a failed initialization or cancellation.
6. Maintain suppression on the consumer's main thread. Inspect `GroupStates` when readiness changes. This property creates a snapshot, so avoid polling it per frame.

| Group outcome | What the consumer should show |
| --- | --- |
| Working | The original path has a direct treatment. Wait for readiness and check the draw. |
| Degraded | A qualified substitute is in use. Identify the selected strategy and its visual limits. |
| Blocked | Keep this group suppressed and report the reason and dependency. Preserve unrelated working groups. |

Check each group. A registration can become ready while one effect is still blocked. A valid live `_AudioTexture` can be borrowed. An eligible silent fallback supplies no music data and never satisfies a map's requirement for a real AudioLink producer.

## Live material writes

A private fallback Material is a separate object. `UrpMaterialFallbackTint.Immutable` captures the tint at creation. `CallerOwned` permits the supported `_Color` change on that private copy. For a caller-created `new Material(source)`, call `binding.RetainCallerColorCopy(source, copy)` at creation, before recoloring. Keep every other property unchanged.

Forward events to the instance the selected program reads. Passing opacity to alpha alone can leave RGB visible in a screen blend. Test off/on/off events in both eyes. If a selected approximation cannot express the authored change, report that limitation for the affected group. Disconnect controllers before disposal.

## Camera cohorts and lifetime

A cohort shares the reserved rendering-layer bit `0x80000000` across its admitted views. The consumer supplies the actual primary camera. A separate cohort must wait for the previous reservation to drain.

- Create the matching `CameraSet`, `PreparedCameraSet` or `RetainedStockCameraSet` through the client. A single-camera `client.Attach(camera)` has separate ownership.
- Add eligible cameras with `set.Attach(additionalCamera)`. Retain the disposable view handle. Prepared auxiliary views require an existing Base mono camera with a full fixed viewport. Retained-stock extra views also require existing Base mono cameras.
- For an authored offscreen view of one registered clone, use `PreparedCameraSet.AttachForRoot(additionalCamera, sceneClone)`. The mod owns the target, camera and culling mask.
- If ordinary and retained roots share views, the ordinary set can own a `GetOrCreateRetainedStockCompanion()`. All shared views must meet that companion's requirements.

Use host operations on the Unity thread outside rendering callbacks. Dispose dependent view handles and registrations before the camera set and client. Wait for `HasPendingCleanup` to clear at each ownership boundary. Keep failed cleanup retryable and retain the required targets, projections, clones and archives until then. Never dispose the borrowed provider, `NativeResources` or `BloomFogSource`.

## Ordinary preflight and build

For the ordinary route, `provider.CanSupport(conversion, out reason)` checks whole-result capabilities. Then an attachment from `client.Attach(camera)` can call `Register(root, conversion, exactShaderReportMap)`. See the [ordinary integration contract](../ShaderConversion.Unity/README.md#consumer-integration). Do not use that whole-result check to reject prepared groups that can qualify independently.

If you cache a capability failure, include `provider.CapabilityId` and the converter, Core, adapter and consumer identities in its key. Re-evaluate the affected failure when a relevant identity changes.

Prepare the [depth shader](../ShaderConversion.Unity/README.md#preview-depth-utility), then build from the source root with a local modded game installation. This command does not install anything.

```fish
dotnet build RuntimeMod/BeatShaderRuntime.csproj -c Release -p:BeatSaberDir="/path/to/Beat Saber"
```

Original project code is covered by the [MIT License](../LICENSE). Retain the [dependency licenses](../ShaderConversion/DEPENDENCY-LICENSES.txt) and [third-party notices](../ShaderConversion.Core/THIRD-PARTY-NOTICES.txt).
