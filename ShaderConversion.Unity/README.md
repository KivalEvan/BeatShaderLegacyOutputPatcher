# Unity runtime integration

`ShaderConversion.Unity` is the Unity adapter for Beat Shader Legacy Output Patcher (BSLOP). It supplies camera inputs and schedules draws for supported converted shaders.
The [converter](../ShaderConversion/README.md) works independently and reports the runtime requirements that remain after conversion.
Version 0.1.0 targets the Windows Beat Saber `1.47.0_38915` player, Unity `6000.3.19f1`, URP `17.3`, Direct3D11 and active RenderGraph.
MONO and two-eye Single Pass Instanced (SPI) views have distinct resource and eligibility checks.

Reference `ShaderConversion.Unity.dll`, `ShaderConversion.dll` and `ShaderConversion.Core.dll` from one build.
Keep the matching dependency DLLs available through your mod loader.
The adapter targets .NET Framework 4.7.2.
Compile your mod against the target player's Unity and URP assemblies and leave those assemblies in the game.
The shipped XML files provide API signatures and member guidance.
Experimental APIs may change.

- **Start** with [ordinary services](#consumer-integration) or [prepared groups](#prepared-compatibility-groups).
- **Manage draws** with [camera views](#camera-views-and-registration-composition), [retained render roles](#retained-render-roles) and [mapped fallback materials](#mapped-fallback-for-dependency-graphs).
- **Diagnose inputs** with [rejections](#rejections-and-evidence), [particle trails](#particle-trails-and-native-renderer-input-inheritance), [capture ordering](#capture-scheduling-and-native-inputs) and [fullscreen passes](#prepared-legacy-fullscreen-passes).
- **Explore advanced cases** in [experimental APIs](#experimental-apis), [original-content ownership](#experimental-original-content-load-only-ownership) and [specialized inputs](#specialized-inputs-and-renderer-ownership).

## Choose an integration

| Asset or host | Entry point |
| --- | --- |
| The converter reports no runtime work for the selected shaders | Follow the [conversion guide](../ShaderConversion/README.md) and load the converted result through your normal loader. |
| The selected materials need only the [ordinary camera services](#supported-services) | Use [ordinary registration](#consumer-integration) with a shared `LegacyShaderRuntimeHost`. For pooled stock materials, use its [stock camera input attachment](#stock-camera-inputs-for-pools). |
| The asset needs per-group selection, several camera views, or explicit partial handling | Use [prepared compatibility groups](#prepared-compatibility-groups). |
| An authored surface cannot run and approximating base color is acceptable | Supply an authenticated [optional fallback pack](#mapped-fallback-for-dependency-graphs) during preparation. |
| The integration owns an explicit diagnostic renderer or original-content loader | See [experimental APIs](#experimental-apis) for their distinct proofs and lifetimes. |

```mermaid
flowchart TD
    source["Original bundle bytes"] --> ordinary["Convert and inspect reports"]
    source --> prepared["Prepare archive and bindings"]
    ordinary --> native["Load and resolve Shaders"]
    prepared --> load["Load and resolve all addresses"]
    native --> attach["Register the ordinary root"]
    load --> plan["Plan groups and bind each clone"]
    attach --> check["Check each registered view"]
    plan -->|Register groups| check
    check --> release["Retire draws before releasing assets"]
```

All Unity operations, including loading, binding, registration, maintenance and cleanup, belong on the creating Unity main thread outside render callbacks.
Keep the consumer-owned clone, native assets and borrowed resources alive through deferred cleanup.
Keep an unregistered clone inactive or suppressed when its source shaders may be unsafe on URP.
A registered group can still be blocked.
Confirm output in each intended camera, including each eye for SPI.

- [Build the adapter](#build)
- [Embedded depth utility](#preview-depth-utility)
- [License and notices](#license-and-notices)

## Consumer integration

The ordinary runtime provides narrowly scoped camera and material services for converted reports.
The consumer loads assets, owns the camera and chooses where roots may render.
Create one `LegacyShaderRuntimeHost` for the integration and give each mod its own client.
Clients attached to the same camera share its runtime feature and rendering-layer bit.
The client name is a diagnostic label.

### Standalone bundles with the same Unity mount name

Two distinct prepared AssetBundles can have the same internal `CAB-…` name. Use
`StandaloneNativeBundleMount.ReadCabName(bytes)` or `PreparedCurrentUrpForwardBundle.ReadStandaloneCabName()`
to identify a recognized standalone name during preparation. These reads do not expand asset payloads.
Track the names that the consumer has pending or mounted. Reserve a free name before starting the Unity load
and release it after Unity unloads the archive. Reuse an existing exact owner when loading the same prepared asset.

If a different archive already owns the name, call `StandaloneNativeBundleMount.TryCreate(bytes, token)` on
the exact prepared bytes before starting Unity's load. Reserve its returned `CabName` before mounting its
`Bytes`. Keep the original preparation receipt for address lookup, shader reports and reuse, and the isolated
`Sha256` for diagnostics. The helper rewrites only a verified standalone layout with local typed resource paths.
Built-in Unity external references use the same recognized path families as the dependency resolver, including older path casing.
The helper leaves their stored paths, types and GUIDs unchanged. Other external references still reject isolation.
A rejected result returns a reason and supplies no bytes. Keep the incumbent bundle mounted and let the
consumer report the isolated failure. If the consumer validates a CRC, compute it for the exact bytes it mounts.

### Runtime registration

The example assumes a complete ordinary conversion of one Shader. Load the exact returned bytes and resolve your known asset addresses on the Unity main thread. The surrounding asset owner retains the mounted bundle and clone through setup and any deferred rollback.

```csharp
using System;
using System.Collections.Generic;
using ShaderConversion;
using ShaderConversion.Unity;
using UnityEngine;

// The integration creates one host for the session. Supply one free rendering-layer bit per draw camera.
var host = new LegacyShaderRuntimeHost(reservedRenderingLayerBits);

// The mod gets its own handle after normal bundle loading.
var client = host.CreateClient("Example mod");
var cameraUse = client.Attach(camera);
if (!result.Success || result.Shaders.Count != 1)
    throw new InvalidOperationException("This example requires one converted Shader.");
if (!cameraUse.CanSupport(result, out var reason))
    throw new NotSupportedException(reason);

var shaderReports = new Dictionary<Shader, ShaderConversionReport>
{
    [exactLoadedShader] = result.Shaders[0]
};
var registration = cameraUse.Register(consumerOwnedRoot, result, shaderReports);
// Wait for camera frames and inspect registration.IsReady and registration.Error.
```

Build the full native Shader/report map when there are multiple reports.
Use the loader's exact object association, for example a `ConvertedShaderAddressCatalog` and its derivative bytes.
For an explicitly accepted partial result, map every converted Shader and leave unchanged Shaders out of the map.
`CanSupport` checks the converted reports and their exact layouts.
`Register` checks the actual renderer, Material and Shader associations.
Partial readiness covers the converted scope.

`Register` checks its optional cancellation token before and after registration. Cancellation after setup
restores the changes it made. If that rollback fails, it throws `AggregateException` and the attachment keeps
ownership; dispose it and retry cleanup before unloading the bundle.

Keep each serviced root on a layer visible only to its attached camera. Other active cameras must exclude
that layer. The host does not change camera masks or GameObject layers. Collision checks use native
ForwardBase pass metadata, not shader names. Stock URP and text renderers with an all-bits mask do not
collide unless their shader has a ForwardBase pass. Each camera that schedules compatibility
draws needs a different supplied free rendering-layer bit and its own roots that obey the same
visibility rule. A shared camera keeps its draw bit until its last attachment closes. Existing renderer
bits are restored at cleanup.

Use the host and all its handles on the creating Unity main thread, outside rendering callbacks. Do not call
them again from hierarchy callbacks while registration or cleanup is running. Apply material overrides
before registration. A registration can wait for a camera frame; `Error` can be null while services are
waiting, and `IsReady` does not prove correct pixels or GPU completion. `AppliedMaterialCount`,
`BoundFrameCount`, and `LegacyPassRendererCount` are counts of owned copies or submitted work, not proof of
rendered output. The host exposes `ClientCount`, `CameraCount`, and `GetDiagnostics()`; its diagnostics are a
detached snapshot with no Unity object references and the same limit. Clients, camera attachments, and
registrations expose `IsDisposed` and `HasPendingCleanup`. A client also exposes its diagnostic `Name`, and a
camera attachment exposes its borrowed `Camera`.

### Retirement

Dispose a registration before destroying its root or unloading its bundle, then wait until
`registration.HasPendingCleanup` is false. Dispose the camera attachment and client when that mod is done;
they close only that client's registrations. The last attachment for a camera removes its runtime feature.
The central integration disposes the shared host after its clients are finished. Unity object destruction is
deferred, so keep bundles and roots alive until their handles report no pending cleanup. If disposal reports
a cleanup error, keep those assets alive and retry disposal after resolving the error. If a camera's renderer
changes, dispose its current attachment before attaching it again.

The following coroutine releases one exclusively owned root and bundle after registration.
Call it only after the consumer stops submitting draws and all other users release those assets.
The consumer must also satisfy its own GPU and resource lifetime requirements. The cleanup flag does not establish those requirements.
If `Dispose` throws, retain the assets and retry cleanup after resolving the error:

```csharp
static System.Collections.IEnumerator ReleaseOwnedAsset(
    LegacyShaderRuntimeHost.Registration registration,
    GameObject root, AssetBundle bundle)
{
    registration.Dispose();
    while (registration.HasPendingCleanup)
        yield return null;

    UnityEngine.Object.Destroy(root);
    while (root != null)
        yield return null;

    bundle.Unload(true);
}
```

After that mod finishes, dispose `cameraUse` and `client`. The central integration disposes `host` after all clients finish.
An attachment can own several registrations. Releasing one attachment does not release another attachment's registrations.
For a camera set or client, poll `HasPendingCleanup` on the main thread to pump deferred work.
If `IsDisposed` is still false, call `Dispose()` again. Keep the borrowed resources until
`IsDisposed` is true and `HasPendingCleanup` is false.

An optional `INativeShaderResources` provider is borrowed by the host and shared by its clients. The host and
handles never dispose it. Keep the provider and its resources alive until `host.Dispose()` succeeds and
`host.HasPendingCleanup` is false. That property only reports deferred Unity object destruction; it is not
a GPU-idle or asset-unload fence.

A root with no selected service material reports
`NoMarkerMaterialSelectedRuntimeNoService` and zero serviced frames. This does not mean requirements for
unused shaders in the bundle have run. Original narrow-rule materials without the marker remain the same
objects, and a no-service registration leaves their renderer masks unchanged.

For a single consumer and one camera, existing `LegacyShaderRuntime` calls remain supported:

```csharp
var runtime = new LegacyShaderRuntime(0x80000000u);
if (!runtime.CanSupport(result, out var reason))
    throw new NotSupportedException(reason);
var attachment = runtime.Attach(camera);
var registration = runtime.Register(consumerOwnedRoot, result, shaderReports);

registration.Dispose();
attachment.Dispose();
runtime.Dispose();
```

This runtime is not shared between mods. Use the host when independent consumers need to share one camera's
ordinary services. The host does not expose experimental shader-selection or multipass profiles, or the
preview-only APIs. Ordinary MONO and supported Single Pass Instanced rendering remain available.

### Stock camera inputs for pools

For pooled objects that use a stock URP pass with camera-scoped legacy buffers, use
`client.AttachStockCameraInputs(camera)` and call `RegisterStockCameraMaterials` on that attachment.
Use `StockCameraAttachment.CanPrepareReport` to classify exact conversion reports before Unity loads
the bundle. The check does not select a native Material, pass or render queue.
For explicit partial archive handling, use that classification in the `ConvertIndependentShaders`
callback. Return null for an accepted report or a service-free report. Accept verified `HasOutput`
without relabeling `IsPartial`, and address the result with
`ConvertedShaderAddressCatalog.CreateForConvertedSubset`. Supply the full map for the converted subset
and pass only its exact camera-input Materials to `RegisterStockCameraMaterials`. Unconverted slots
retain their original Shader and receive no input binding. This does not establish their appearance or
replace the consumer's native load checks, Material group policy, and partial outcome reporting.
This route shares the existing renderer feature without requiring a rendering-layer bit or admitting
custom draw lists. An ordinary attachment on the same camera still must reserve and validate its
draw layer. A rejected draw attachment does not interrupt stock inputs. Existing ordinary attachments
can also register stock materials.

Supply the genuine conversion, exact native Shader map,
distinct source Materials that need inputs, and the Unity layer mask used by that pool.
`BorrowStockCameraMaterial(source)` returns the same private Material copy for every template that
shares that source. Leave service-free and stock slots untouched. Publish those copies into the
consumer-owned templates before spawning. The runtime contributes the validated camera inputs to
the existing stock draw phases without registering, auditing or drawing the individual clones.
Applications must keep every use of the copies visible only to the attached camera. The material
registration does not attach dynamic cameras or change culling masks. Retire the pool's uses before
disposing the handle, and keep the source archive alive until deferred cleanup drains. The same route
can borrow `_CameraDepthTexture` for qualified transparent materials. It requests URP's resolved
pre-transparent camera depth only when a registered material needs it. The texture must be current,
non-aliased, and have two slices in SPI or one in mono. Leave it unbound on the Material and in any renderer
overrides, and keep the published Material in the transparent queue. Opaque depth users, custom passes,
and per-draw inputs still require a separate route. Use Unity property blocks for supported per-instance
values without mutating the shared copies.

Track the exact original assignments before native callbacks add children or replace materials.
Verify the surviving renderer and slot after such changes.
Effect-owned renderers and unsupported slots stay with their own owner.
Preserve the same visibility contract for cameras added later.
If another camera can see a pooled copy, restore the original pointer before that camera culls and retire the registration before reusing its archive.

## Supported services

The constant-buffer ABI is the exact byte layout that the compiled program reads.
The adapter accepts only these camera-lifetime profiles, with zero eye stride:

| Binding | Bytes | Fields |
| --- | ---: | --- |
| `_ShaderConversion_LegacyUnityPerCamera_128` | 128 | Time, delta time, projection, screen, Z, orthographic parameters |
| `_ShaderConversion_LegacyUnityPerCamera_144` | 144 | The 128-byte fields plus the native camera position |
| `_ShaderConversion_LegacyUnityPerFrame_368` | 368 | MONO view, inverse view, view-projection matrices, and an Int32 zero eye index |
| `_ShaderConversion_LegacyUnityPerFrameProjection_368` | 368 | The MONO frame fields plus `glstate_matrix_projection` at byte offset 80 |

Registration copies only materials whose native shader keyword space contains `ASSET_PIPELINE_COMPATIBILITY`.
The copies retain the shader, property values, textures, render queue, keywords, and authored render states.
The adapter enables the marker on those copies, not on shared source materials.

The camera payload follows `ScriptableRenderer.SetPerCameraShaderVariables` and `SetShaderTimeValues` in URP 17.3.
It samples current frame time and native camera data.
Target texture orientation controls projection sign and the GPU projection matrix.
XR target dimensions supply stereo screen parameters.
Reversed-Z follows the active graphics device.
The MONO matrix payload uses native view and GPU projection matrices, with column-major packing.
SPI programs use URP stereo view buffers instead of the MONO frame alias.
The projection-capable alias leaves the original frame profile unchanged. Both frame aliases are skipped for XR cameras.
URP keeps ownership of its engine constant buffers.

RenderGraph upload passes queue `SetBufferData` and alias bindings together before relevant draws.
These passes allow global state changes and cannot be culled.
Separate raster passes draw native renderer lists with URP instancing and per-object data.
Only registered renderers and their owned partition children enter the custom list through the reserved rendering-layer bit.
The adapter accepts only one native subshader and one pass for ForwardBase routing.
It retains the actual native LightMode spelling and does not override source render states.

`CameraDepthTexture` is supported for transparent materials at the pre-transparent sampling point.

Only registrations that need depth request its production.
The RenderGraph passes declare the borrowed camera depth texture with `UseTexture`.
MONO requires a resolved `Texture2D` resource.
SPI requires a resolved `Texture2DArray` resource with two eye slices.
Dummy depth, missing depth, and writable attachment aliases are rejected.

For preserved game globals, pass a consumer-owned `INativeShaderResources` to the `LegacyShaderRuntimeHost` or `LegacyShaderRuntime` constructor.
Its `CanSupport` method must make sure that every external field or texture has an exact source provider.
Its `ValidateFrame` method must reject missing or stale resources before each camera phase draws.
The consumer retains ownership of the provider and its resources.
The adapter does not dispose the provider or fill a native game buffer.
Keep Unity's native property resolution and all authored material and renderer overrides.
Do not bind a replacement constant buffer over a reported native group.

Native reflection and LPPV requirements use the adapter-owned renderer list, not the game-global provider.
The adapter requests native per-object data and checks each selected material slot before registration and each render phase.
If a Shader or material association changes, unregister the clone and register its new verified association.
Missing resources reject the draw with an error that explains recovery.
Active LPPV needs proof of the selected atlas and parameter freshness. The pinned public API does not expose this information.
CPU diagnostics do not claim GPU binding proof.
These routes do not support UnityPerDraw752 relocation, residual SH lighting, four-light selection, selected lights, or shadows.

## Rejections and evidence

Without a consumer-owned provider, the adapter rejects `NativeGlobalBuffer` and `NativeGlobalTexture`.
It does not supply guessed game globals.
It also rejects these unsupported paths:

- Multipass outside the explicit owned unlit opt-in, ForwardAdd, Deferred, ShadowCaster, or GrabPass substitution.
- Surface lighting, probe-volume buffers, reflection buffers, or other unimplemented services.
- Opaque camera-depth sampling without a proven equivalent prepass.
- Active depth priming, deferred renderer modes, and non-3D UniversalRenderer implementations.
- XR multipass, double-wide targets, and non-D3D11 devices.
- Conflicting layouts and altered field offsets or types in the supported camera profiles.

The native feature can also be installed normally on renderer data.
Call `feature.Bind(runtime, camera)` after creating the runtime.
An unbound feature does nothing.
`runtime.Attach(camera)` instead appends one temporary feature to the existing renderer list.
Its disposal removes only that feature and preserves existing feature order.
Reflection uses exact, version-pinned camera and renderer signatures.
The game assemblies do not expose a URP package version number.
Treat the pinned signatures as part of this adapter's target contract.

`GetDiagnostics()` returns primitive values, arrays, and dictionaries without Unity object references.
It includes executed frame counts, renderer-list submissions, errors, camera identity, attachment state, and depth resource information.
`LastNativeResourceFrame` records a normal return from the consumer's resource verifier.
It does not prove native buffer packing, GPU program selection, or rendered light values.
Each alias includes its byte size, bind count, last CPU payload components, and SHA-256 digest.
Payload digest work occurs only when the consumer requests diagnostics.
Counters prove service command submission, even when the renderer list is empty or culled.
They do not prove that the GPU selected the intended program or that the image is correct.

## Prepared compatibility groups

Preparation produces exact archive and object receipts.
A recipe is the decision for one unchanged prefab and policy, a binding owns one scene clone, and a cohort identifies the camera owner.
Plan and publish a complete renderer array together with any shared capture dependencies.
The consumer owns gameplay, asset selection and geometry producers.

### Prepare and bind a standalone archive

1.
On a worker, run `PreparedCurrentUrpForwardBundle.PrepareStandaloneAsset` with the original bytes, `BundleConversionOptions`, and a `PreparedShaderInputPolicy`.
Supply `null` for the optional pack arguments when unavailable.
`Strict` requires the declared inputs.
`UrpCompatible` allows the documented equivalents, defaults and omissions.
With the default `PreferNativeUrp` option, both standalone entry points can prepare a [private static mesh pass](../docs/RENDERING.md#static-mesh-scene-inputs) from the original scene programs.
Look for `RetainedStockCameraShaderRole.NativeScene` and check `InputResolutions` for opaque color and sampled depth requirements.
Keep the original material on the prefab and let the retained-stock camera set own the private pass.
On a host that reserves target alpha for bloom, call `UrpCompatible.WithBloomInCameraTargetAlpha()`.
That method requires the URP opaque-texture scene-color policy.
Treat `Update.HasOutput == false` as a failed preparation and surface `Update.Diagnostics`.
A complete result with no `Forward` receipt has no prepared forward roles.
Use the returned `Update.BundleBytes` and check any particle input findings.
2.
Obtain `Forward.CopyNativeBytes()` once when a forward receipt exists.
On the main thread, mount those exact bytes.
Check [internal mount names](#standalone-bundles-with-the-same-unity-mount-name) before starting the load.
From the mounted archive, resolve each `Forward.ShaderCatalog.Entries` address to its exact native `Shader` and retain the entry's same `Report` instance.
Resolve every `Forward.NativeObjectAddresses` entry by its address and expected class.
If `Forward.ParticleShapeTextureInputs` lists textures, resolve each original and private address as a `Texture2D`.
3.
Construct `LoadedCurrentUrpForwardBundle(forward, shaderReports, addressedObjects, particleTextureObjects)`.
For the texture map, key each entry by its exact asset address.
The three-argument overload is for bindings with no separately addressed particle textures.
Keep this loaded binding tied to the exact preparation.
For an already prepared dependency graph, load the exact `GraphContentPlan` and call `LoadedCurrentUrpForwardBundle.BindGraph(forward, lease)` instead.
Keep the lease through binding and view retirement.
4. If preparation returned a material fallback receipt, bind its separate companion as described under [mapped fallback](#mapped-fallback-for-dependency-graphs). Retain it through the same source lifetime.

For an asset with unsupported shaders, opt in to `PrepareStandaloneAssetWithLocalShaderRecovery`.
It first tries strict conversion.
Recovery requires at least one converted Shader, only unsupported-Shader failures, known original Shader layouts and verified local held Material pointers.
Explicit `AllowPartialConversion` on `PrepareStandaloneAsset` keeps its own validation policy.
Both partial results have `IsPartial == true` and `Success == false`.
Use the prepared forward owner and exact address list for isolation.
Hold affected descriptor occurrences as well as renderer groups.
A group that refers to a retained unconverted Shader reports `SourceMaterialHold`.
Independent groups remain eligible.

When a consumer cannot isolate groups, check each actual renderer slot and trail Material with `loaded.RequiresNativeGrabPassIsolation(material)` before drawing a whole prefab.
Keep a positive owner out of URP.
Cache that result only for unchanged source identities.
A negative result addresses this one GrabPass or unknown-layout hazard.
Whole-result service checks cover the converted reports only.

### Plan, bind and register clones

Prepare one recipe per unchanged source, resource provider, fallback policy and owned inactive planning copy.
Bind each actual clone with a separate inactive source projection that keeps its protected renderer layout and complete Material arrays or exact mapped slots through retirement.
The code assumes the consumer has created and retained those objects.

```csharp
using ShaderConversion.Unity;

var recipe = loaded.PrepareRootCompatibility(
    source, resources, loadedFallback, ownedInactivePlanningCopy);
var cohort = recipe.ChooseCohort(PreparedCompatibilityViewPolicy.SharedCameras);
var binding = recipe.Bind(ownedClone, cohort, inactiveSourceProjection);
binding.PrepareForRegistration();
```

If the consumer can offer exclusive camera ownership, pass `PreparedCompatibilityViewPolicy.ExclusiveCamera`.
Shared cohorts are still candidates.
Selection ranks coverage first and then the least changed strategy.
For staged color copies, call `binding.RetainCallerColorCopy(sourceMaterial, ownedCopy)` at creation, before recoloring and before `PrepareForRegistration`.
Retain complete arrays and exact geometry, skinning and capture dependencies.

For each admitted clone, record the authored `Renderer.forceRenderingOff` and `Renderer.renderingLayerMask` values before staging or suppressing the clone.
Use the binding's `RegistrationCohort` to select the registration owner, including for a composed binding.
Each registration receives the binding and complete authored suppression dictionary.
Retained-stock registration also takes the authored rendering-layer mask dictionary.
Supply an `acquired` callback to retain the registration if initialization or cancellation fails, and hold its borrowed assets through cleanup.
When `binding.HasOriginalGroups` is false, call `Client.RegisterNativeCompatibility(binding, authoredForceOff, acquired)` to own the mapped or blocked groups without a shader-service camera.

| `RegistrationCohort` | Create from a host client | Register on |
| --- | --- | --- |
| `OrdinaryCameraSet` | `CreateCameraSet(primaryCamera)` | `CameraSet.RegisterCompatibility` |
| `RetainedStockCameraSet` | `CreateRetainedStockCameraSet(primaryCamera)` | `RetainedStockCameraSet.RegisterCompatibility` |
| `PreparedCameraSet` | `CreatePreparedCameraSet(primaryCamera)` | `PreparedCameraSet.RegisterCompatibility` |
| `ExclusiveCamera` | `Attach(camera)` | `CameraAttachment.RegisterCompatibility` |

### Group outcomes and cleanup

The strategy preference is `Direct`, `UrpEquivalent`, `MeaningfulDefault`, `SafeOptionalDisable`, then `MappedUrp`.
Defaults and optional disables require their declared policy and valid inputs.
Mapped draw paths require exact Material receipts.
Read the registration's `GroupStates` for each group's `Outcome`, `Strategy`, `SourceStrategy`, `Ready`, `Pending`, `Reason` and `Dependency`.
`Working` uses the direct path.
`Degraded` reports a qualified alternative.
`Blocked` keeps the complete group suppressed.
Lost root or source ownership can stop the parent registration.

Call `MaintainOwnedSuppression` from the consumer's main-thread maintenance path.
`IsReady` can be true when at least one usable group is ready.
`OriginalShaderInputsReady` requires all groups on their working original paths and the applicable readiness checks.
Group flags reflect the last maintenance.
Use `IsReadyFor(camera)` and `ErrorFor(camera)` on camera-specific handles where available.
A private draw can render an owned source mesh while that renderer remains force-suppressed.
Verify appearance separately from readiness, submission and input acceptance.

Close dependent views and dispose registrations before retiring the root, source projection, planning copy, loaded binding, or bundle.
Retain each object until `HasPendingCleanup` clears.
Close camera sets and the client under the same rule, and retry failed cleanup before releasing their resources.
`AdmissionOnly` is the default validation policy.
`ContinuousDiagnostics` opts into repeated structural audit.

### Animation, dormant slots and exact ownership

If a consumer can activate a descendant after registration, pass the dormant transform
policy and an `IReadOnlyList<Transform>` of activation targets as the fifth and sixth
arguments. Use exact descendants of the planning copy. For an initially inactive
nested Animator, include the highest inactive child that must wake to run it. This
covers sibling meshes that wake with the Animator even when no curve names them.
For an active Animator, include the children whose local activity can change.

The recipe snapshots the target set once. Static meshes below those targets require
a live material path for their entire dependency group, including any mapped slots.
The same policy applies at binding. Unsupported groups stay held and unrelated groups
keep normal deferral. Reusing a recipe with a different target set is an error.
The caller still owns animation, hierarchy and activation.

Inactive TrailRenderers beneath an inactive owned descendant join the same
suppression-only deferral, including when their original Material uses a built-in or
otherwise unmapped Shader. The registration claims no conversion report for that
Shader and supplies no draw or inputs; it pins the original Material/Shader identity,
slots, transform policy, ancestry, activity and enable state. Activation or drift
latches rejection while suppression remains owned.

For a `MaterialReference` graph, pass the exact
`IReadOnlyList<(MeshRenderer Renderer, int Slot)>` on that same planning
copy as the seventh argument. Resolve each type 23, custom type 21 binding
relative to its Animator using `HierarchyPath` and `TargetPath`. Use the
binding's `Attribute` as the zero-based slot. The recipe holds the entire
affected draw group, including any shared capture dependencies, while
leaving independent groups eligible. The target set is fixed for the recipe.

Use `binding.IsActiveMaterialSlot(renderer, slot)` before making a color
copy and before every subsequent recolor. Unity may restore an imported
material into an animated slot. Never write caller colors into that material.
Rebind permits a changed reference only at those declared slots and still
checks the array shape. Scalar and vector property curves keep their
existing handling.

Include direct event targets such as a persistent UnityEvent calling
`GameObject.SetActive`. Collect the targets on the planning copy before creating
the recipe. A cache lookup must pass the same planning copy and target set,
including when a prefab moves from preview into gameplay.

If an undeclared activation invalidates a deferred group in the retained stock
camera set, its sources stay claimed and suppressed. A renderer group consisting
entirely of deferred meshes has no draws or capture inputs to withdraw. The
camera can continue rendering independent groups during that frame. Other
accepted isolation requests still abort the affected view before culling.
The host processes pending isolation after the outer render context closes and
camera and native scopes have drained. Callers still own disposal and cleanup
retries, including any GPU resources awaiting fences.

Call `InactiveCompatibilitySourceCache.Register` for an owned, explicitly inactive scene container used only to stage prefab copies.
Retain that container and keep it inactive until destruction.
The camera reservation check then excludes its cached renderers while preserving their authored masks for later instantiation.
Instantiate the children into the destination scene and use the usual ownership APIs for those live copies.

### Optional inputs and material ownership

For ordinary standalone camera sets, `PreparedShaderInputPolicy.UrpCompatible` can supply optional AudioLink to a proved sole color pass.
In the added MONO and SPI programs, an unexposed `_AudioTexture` may use direct integer loads or test whether its mip-zero width equals 128 without using the raw dimensions.
A private ordinary shader exposes only the certified input and preserves the original executable programs.
Without a producer, the owned zero-filled 1 × 1 texture keeps the availability test false.
Other dimension queries, resource uses and unrelated required inputs keep their own holds.
The runtime changes no global texture and reports this compatibility route as degraded, even when it borrows a compatible Float32 producer.

The retained stock stereo path can use the same optional AudioLink input.
The compiler may move the width test to another register or lane if all raw dimensions die unread.
The private material follows a valid global producer and uses a silent texture in its absence.
This counts as a meaningful default.
A fog coordinate may be omitted only when all compatible MONO and stereo programs prove it has no observable effect.

The URP preset also accepts the complete sparse four-point-light layout in an otherwise supported stereo pass with verified game light arrays.
The private camera buffer takes up to four visible URP point lights in culling order, bounded by the additional-light limits.
Unfilled lanes have zero intensity.
Point lights are omitted when additional lights are unavailable or light layers are enabled.
This is an approximate camera-wide choice, so it reports a URP equivalent.
The original per-draw plan remains on the report.
Strict and custom directional-only policies retain their existing requirements.

Use `RetainCameraMaterialCopy` at the actual creation boundary if the consumer first copies an addressed Material.
Keep the association alive until registration and deferred cleanup finish.
The ordinary AudioLink route can follow the copy's `_Color`, but it does not authorize arbitrary material or selector changes.
Consumers using the strict input policy do not get this route.

When that same ordinary pass has the proved legacy `_Glow` scalar as the only external member in its native `$Globals` group, the adapter can recover a value already stored on each addressed Material.
It adds a hidden Float to the private shader and sets the saved value at registration.
A missing, conflicting, or non-finite stored value leaves the hold intact.
The adapter does not substitute `_GlowInput`, set a shader global, or replace the native constant buffer.

On a host that explicitly uses `WithBloomInCameraTargetAlpha()`, a verified standalone coverage-only pass can keep its original RGB without sending coverage into bloom alpha.
A straight-alpha texture-transform pass writes RGB only and reports `PreserveTargetBloomAlpha`.
A qualified opaque cut-plane pass writes zero bloom alpha on surviving pixels, preserving the original discard, RGB and depth, and reports `ClearCoveredTargetBloomAlpha`.
The adapter prepares a private Shader for the exact Material owners, preserving the original Shader, programs and material inputs.
Both adaptations report degraded.
The ordinary policy keeps authored alpha.
Neither adaptation adds a draw or a per-frame policy check.

An optional **prepared receipt cache** can use `PreparedCacheRetention.TryCaptureStandalone` after the first successful prefab validation and binding.
Call it on a worker with the exact complete standalone conversion, catalog, forward and particle receipts.
On supported 64-bit Mono layouts it returns an estimate for retained managed data only.
On an unsupported layout or partial result it returns null, so the host can keep its existing policy.
Keep the cache key tied to the source and all preparation policies.
Count your own cache entry and key separately.

Arm the receipt with `TryArm` while holding the host cache lock.
Insert only if arming succeeds, and use `IsCurrent` on lookup.
The callback must remove that exact entry synchronously and must not call the storage producer.
The adapter retires the receipt before a tracked archive pack or memoized camera proof adds retained storage.
Dispose the watch when evicting, replacing or clearing the entry.
Retirement drops only the cache's ownership.
It does not dispose a live bundle, cancel the producer or change shader admission.
The estimate is not a bound on native Unity objects or process memory.

When preparing the native graph, the adapter can move large inline legacy
`Texture2D` and `Texture2DArray` images to a private resource stream to avoid
exhausting the native file reader's cache. This applies to the verified
version-2 texture layout with empty version-1 streaming metadata. The image
bytes remain unchanged. Treat these prepared images as GPU-only and use the
original bundle for CPU access.

#### Restoring an invalid direction on an owned prefab

For freshly loaded prefabs whose shared materials belong exclusively to the
consumer, call `loadedForward.RestoreZeroDirections(prefab)` on the Unity
owner thread before making copies, publishing the prefab or applying live
overrides. Skip this opt-in step when a provider owns the direction or other
consumers share the materials. The method edits the loaded shared materials,
including inactive descendants. It returns a count of distinct changes. Keep
this count with the asset's compatibility diagnostics. Zero means no change.

Conversion recognizes a single unambiguous vector input whose XYZ components
are normalized without a guard in every fragment variant of the sole drawing
pass. The input must have a nonzero shader default and no vertex binding.
On load, only an exactly zero XYZ receives that shader's finite direction.
W, nonzero vectors, renderer property blocks and bundle bytes are preserved.
The repair does not establish visual parity or resolve unrelated holds.
There is no registration, camera or per-frame callback for this operation.

### Camera views and registration composition

To share ordinary and retained roots on the same cameras, create one `CameraSet` before admitting either family.
Use `set.GetOrCreateRetainedStockCompanion()` for retained registrations and keep each binding's selected cohort.
The parent set owns the companion, attached views and shared reservation; dispose individual registrations before the parent.
Every attached view must support the retained camera contract. Conflicting material write domains reject the new group;
they do not make an already admitted mixed group surrender its inputs. Prepared and exclusive cohorts retain their separate APIs.

With an exclusive attachment, use `BindComposed` to admit qualifying held groups alongside the primary cohort and still register the result through `CameraAttachment.RegisterCompatibility`.
The companion can own an independent clock-only transparent trail or a proved premultiplied Billboard body and its exact active transparent trail, as one complete two-slot array.
The supplemental draw covers only layers the existing stock transparent pass excludes.
It keeps the primary stock tags and scene-color input intact, and reports approximate cross-layer sorting as degraded.
A selected soft body reads the resolved depth texture for that camera and frame, without replacing the native depth producer.
If the primary camera already owns its whole transparent stock pass, the particle group cannot use this companion.
Dispose the group registrations before the attachment and let its queued work retire as usual.

For a single root, `ChooseCohort` accounts for the groups an exclusive attachment can publish with its particle companion.
If your mod ranks a shared primary across several recipes itself, score the exclusive candidate through `ChooseComposableCohort(group, primary)` before calling `BindComposed`.
Scoring only the direct groups can choose a different camera owner and lose otherwise supported scene-color or mesh groups.

Camera sets support dynamic view membership through `Attach(Camera)` and disposal of the returned handle.
The primary view belongs to the set until set disposal.
Prepared extra views require existing Base mono cameras with full fixed viewports.
Retained-stock extra views also require existing Base mono cameras.
The routes retain their distinct view and input checks.

For a prepared static original-SPI Material with a qualified mono companion, an extra view can submit the original transparent pass through its existing direct-draw schedule.
The view retains the authored render queue and uses its own camera inputs.
A missing or unsupported mono companion holds the group in that view while its prepared primary role remains available.

For a manual URP render request, attach the exact mono Base camera with
`AttachForRoot(camera, root)` before submitting the request. A disabled Camera
on an active GameObject can issue prepared static direct or renderer-list
draws during that submission. The current URP frame and camera must both name
the same live 2D destination. The fixed viewport, non-XR, layer, renderer and
resource checks still apply. A disabled Camera outside a submission does not
establish readiness. Retire a scoped attachment when its source is removed or
reassigned. Wait for `IsCameraCleanupPending(camera)` to return false before
attaching a new source.

For a caller-owned pooled camera, attach the configured camera outside rendering and keep the handle across disable and re-enable.
Its inputs and targets are validated when it renders again.
Retire the handle when the camera leaves the pool or requires reattachment.
Retained-stock membership changes prepare or retire only the affected view.
Source changes still refresh the views that share those sources.

Ordinary and retained-stock camera sets share one automatically installed `LegacyCameraSetRendererFeature` per actual URP renderer, including sets from different hosts.
It dispatches only attached cameras, with ordinary passes enqueued before retained-stock passes and the retained queue captured afterward.
Each view keeps its own execution data, camera inputs and GPU retirement fences.
The host retains its renderer lease through asset switches; an idle dispatcher is removed from the renderer list and reused on the next attachment.
The final host lease releases it after its routes drain.
Explicit single-camera and experimental prepared-preview features retain their separate ownership contracts.

Prepared camera sets can admit an independently qualified complete named-capture array for the primary XR view.
Its native carriers are exposed only for an ordered, non-nested primary-camera cull and are suppressed at camera end and before other views cull, including cameras attached later.
Uncertain or nested ordering holds that capture group.
A readiness hold uses the same publication owner, so it can resume after a valid primary view returns.
Original source flags, complete arrays, private-copy dispatch, capture resource shape and retirement checks remain required.

An extra Base mono view can also borrow an admitted static capture group when the retained source contains a separately proved MONO vertex/fragment continuation.
Preparation authenticates that program pair, its camera aliases, exact Shader/Material owners and a Texture2D capture input.
The view submits each original submesh with an owned non-instanced Material; it does not publish another renderer array or change the source instancing flag.
The head remains the sole suppression owner.
Close the borrowed views before retiring it.

This mono route uses the actual camera's URP opaque image, after URP creates it.
In URP 17.3, `UniversalRenderer.RecordRenderGraph` records the `AfterRenderingSkybox` custom range before the opaque color copy, then the `BeforeRenderingTransparents` range.
The capture continuation therefore runs in the latter range; the existing opaque body schedule stays unchanged.
The image excludes transparent objects and earlier controlled effects.
The plan reports this as `Degraded/UrpEquivalent`, with no original GrabPass parity claim.

Null slots, unrelated companion slots, additional capture texel-size obligations, object-instancing inputs and unproved mono programs retain their holds.
The complete dependent group stays suppressed in that view and reports its reason through `ErrorFor(camera)`.
An eligible primary view can continue independently.
A ready registration or frame receipt does not establish GPU contents, exact program selection or appearance.

Prepared mono companions retain one authored primary SubShader.
Unity may expose additional native SubShaders.
A private, collision-checked identity tag names that primary; preparation records the complete mono payload hashes before and after the tag.
Removing only the tag recovers the prior mono payload byte for byte.
Binding requires the tag on native primary 0, its exact complete pass count, and no copy of the key on any additional native SubShader.
The existing pass projection separately checks an independent Material probe and the actual submission Material's active primary, along with the complete pass sequence.
A source Material override of the private key rejects admission.
Appending this witness changes no programs, state or fallback declaration and supplies no resource, instancing or camera permission.
Additional native SubShaders remain unselected; their provenance or equivalence is not inferred.

A separately replayed static original-SPI camera role can retain a named fallback declaration without a manual-primary receipt only when its exact owned one-pass family qualifies both the original and private native Shaders.
Each complete active pass sequence must uniquely identify primary SubShader 0; another native SubShader with that sequence rejects admission.
This metadata is prepared before compatibility candidates are cached.
The acquired binding still checks its independent original/private Material probes, pass names, enabled selectors and static SPI policy.
Mono clones retain this source authority and their separate mono execution receipt.
The fallback declaration grants no fallback execution, object-instancing producer or missing resource service.
No original Shader or Material is edited.

For an owned camera or hierarchy rebind, retain mapped publication with `RetainMappedPublication` before closing the old registration.
After cleanup, call `Rebind` for the same exact root and retained projection.
It accepts only the protected complete arrays and exact retired fallback slots.
Release the publication lease after replacement admission, or after renderer destruction.
Structural source changes require a new preparation and ownership decision.

When a prepared clone with mapped slots can wait for a camera, suppress its renderers and call `RetainPendingMappedPublication` before waiting.
The handle keeps those exact slots and native materials alive while a previous camera registration retires.
Keep the clone suppressed until its registration takes over.
Dispose the handle after registration, or after removing the mapped slots or destroying the clone on cancellation.
Follow the same sequence for the new binding returned by `Rebind`.
An unrelated renderer holding a mapped material still holds retirement.

Installed-material lifetime and admission are separate during this handoff. A changed source value keeps its lifetime until the old slots retire. Replacement registration validates the current source and holds the affected group if its mapping no longer qualifies.

Dispose the registration before retiring its borrowed root, projection, source or bundle.
Wait for `HasPendingCleanup` to become false.
Close view handles, camera sets and clients under the same rule.
Use the main thread outside rendering callbacks.
`AdmissionOnly` remains the default validation policy, and `ContinuousDiagnostics` remains an explicit structural-audit choice.

### Retained render roles

For an independently owned sprite, call
`RetainedStockCameraSet.RegisterOwnedSprite(renderer, loadedBundle)`
before suppressing the original. The sprite must be the only renderer on its
object. Children stay with their existing owners. Supply the addressed,
non-instanced material with its verified retained forward pass and a
per-renderer 2D `_MainTex`. A saved material image can differ from the live
sprite. Unity supplies the frame image and atlas coordinates to the private
camera renderer. It follows frame changes, tint, flips and sort point.
Use simple sprites without masks, split alpha, property overrides, batching,
lightmaps, shadows or a sorting group. An unsupported profile leaves the
caller responsible for the source. Check `IsReadyFor(camera)` and `Error`
on the returned registration. Dispose it before changing the slot or draw
mode and retain the bundle through camera cleanup.

For a complete static array with a verified URP opaque-texture capture, the
untagged companion may retain the original mesh without a Color stream. This
uses Unity's native vertex binding on an unbatched renderer without additional
streams. It makes no assumption about the numeric color. A missing mono
companion holds the group's auxiliary view. Check the view result separately
even when the primary camera draws successfully.

Standalone preparation can select a retained camera set when an unshadowed forward
material has its own verified mono companion. No second shader has to request the
set. For converted single-pass stereo inputs, the material proof accepts an authored
cubemap when the compiled texture dimension matches. A ShaderLab Vector may use
two or three floats in the original constant buffer. The original offsets and
widths still apply. The adapter requests the 128-byte camera time binding only
when the selected shader reads the verified `_Time` field. Check the outcome of
each group. Separate color submission can approximate sorting across layers.

For a retained stock capture, a sibling material in the same array may be a
prepared color copy. Admission verifies the exact copy, its live mapping and
the original shader's report. The capture slot still needs its own report.

A fallback can keep the opaque base of two untagged or `Always` program
passes when the base writes depth and the straight-alpha overlay only reads it.
Both passes must agree on culling, depth test and color mask. The pass
selection records the omitted overlay and the result stays degraded.

Retained Forward can draw an unlightmapped static mesh with absent UV channels
when the helper keeps the original mesh and vertex selection and the material
array covers every submesh. Unity handles the missing input on the original
geometry. The retained-current unshadowed Forward role keeps its independent
UrpEquivalent strategy and stays degraded; a missing UV channel adds no input
degradation reason only when the exact selected head and mono compiled stage
pairs prove every mapped component of that channel reaches no rasterizer or
consumed fragment semantic. Unproved channels keep the native-binding
degradation reason.
Generated geometry and skinned draws have separate input contracts. The
reflection check requires an axis-aligned probe unless the active URP settings
explicitly disable probe rotation. All selected cubemaps must still be ready.

A single ForwardBase pass with no light selectors can use the camera's URP
main light when its only legacy lighting input is a fragment read of
`_WorldSpaceLightPos0`. The retained stock path checks the same layout across
all mono and stereo variants before sharing the camera input with other draws.
The adapter uploads the current view's main light vector or URP's no-light
default to the private alias. These groups report `UrpEquivalent` and
`Degraded`. The original draw requirement remains in the conversion report.
Extra light fields, material overrides and variant disagreements are ineligible
for this rule.

The retained-stock camera cohort can bind the qualified sole-pass MONO Metallic family using the same paired view-projection and camera-position data as the existing native camera roles.
Preparation replays the original and appended programs, verifies the unchanged fragment code, and checks the material and renderer ownership before publication.
Each material slot still needs its own qualified role when a renderer mixes families.

For an eligible standalone single-pass Shader with both typed ordinary programs and authored `INSTANCING_ON` programs, preparation can replay the complete conversion and publish private non-object-instanced stereo and mono camera roles.
The original Shader and all compiled programs and selectors remain intact.
The private pass omits only the object-instanced selections it cannot supply.
It still needs the existing camera, Material and renderer ownership checks, and never authorizes an object-instanced draw.
This can qualify the Material for a separately owned trail without creating or validating visible trail geometry.

The resource-free timed surface route can use the existing native stereo camera and static renderer service.
Preparation replays the original and added program tables, checks the authored fallback witness, and verifies that every engine lighting selector within a stage has equivalent executable and binding bytes.
The qualified pass retains the authored `Props` group and uses the current Unity clock and the paired camera values.
The lighting selector labels do not supply lighting or shadows.
This route does not admit a fallback pass, an object-instanced draw, a mixed array requiring another owner, or an auxiliary mono view.
It does not rewrite shader programs.

If a renderer already needs the retained-stock cohort, that cohort can prepare the same timed pass as part of its complete Material array.
This does not make a timed surface select retained-stock by itself.
Preparation must prove the exact authored primary pass and its fallback declarations before omitting the fallback and unused external roots from the private Shader.
The original Shader, fallback references, and compiled programs remain intact.
The private copy still needs the existing Material, camera, and renderer checks.
Draws outside the stock layer domain retain the cohort's approximate cross-layer ordering and are reported as degraded.

For a qualified opaque `MeshRenderer`, `PreparedCameraSet` can publish private current-forward materials on the original renderer for the primary stereo view.
Publication supports a single slot with live property blocks or a complete bloom/fog array with one prepared material per submesh.
Unity applies renderer-wide and per-slot scalar and color/vector overrides with its normal precedence.
Auxiliary mono views need a separate prepared role.
Retirement restores the original material array and rendering layer.

The original-SPI forward adapter retains a generated cubemap HDR field when the selected stage declares its exact authored cube.
Unity supplies the decoder and the assigned or default cubemap through the native Material binding.
A compiled cube-size query keeps its original native resource.
When the selected bloom/fog fragment reads only the orthographic flag, the private camera buffer supplies that flag from the current camera.

For an active particle trail, use `GetFallbackMaterials(group, cohort)` after
`RequiresFallback` succeeds. A billboard needs both supported materials.
A renderer in `None` mode draws only the trail, so keep its first slot,
including a null slot. Preserve the two-slot array on both the inactive
projection and the live clone. A material shared by both slots may use the
same copy. Let Unity generate the geometry. Both drawing streams must
provide position, color and UVs in the supported stock layout. Opaque lit
programs and unsupported blend states stay held. The runtime checks the
registered trail groups before culling, including slot-specific property
blocks, and suppresses a group if its inputs change. Retire and rebind
before changing the trail mode, layout or material ownership. These
mappings count as degraded because they can lose authored shading.

### Mapped fallback for dependency graphs

A mapped single color pass can retain an authored strict depth comparison
(`CompareFunction.Less`). Equal-depth fragments must still fail. A companion
that writes depth before color cannot preserve that condition and remains
ineligible. The result still reports a mapped material.

`PreparedUrpMaterialFallbackBundle.Prepare` accepts a prepared standalone bundle or dependency graph with an explicit base-color policy and verified stock pack.
Use `BaseColorWithNeutralWhite` for ordinary color targets.
Use `BaseColorWithoutBloom` when the camera target stores bloom in alpha, as in Beat Saber.
It removes the mapped material's source-alpha contribution to that target and preserves the RGB equation, channel mask and destination-alpha blend factor.
Both routes use the same material, pass, color, texture and render-state rules and companion builder.
Unsupported material semantics remain individual failures.
A recipe approximates base color and leaves the original shader's runtime inputs unfulfilled.

To opt into mapped materials, read the stock pack once before the first
preparation. A consumer that needs a cache key or an early compatibility
check can call
`PreparedUrpMaterialFallbackBundle.IsSupportedStockPackSha256(sha256)`
with the lowercase SHA-256 of the bytes it will supply. This accepts the
base, cutout and particle color packs. Include the selected hash, material
policy and any separate premultiplied pack hash in the preparation cache key.
Preparation verifies the bytes again. If an optional pack is missing or
unrecognized, report the unavailable fallback and keep loading independent
groups. Named shader dependencies still require the base stock pack.

Standalone preparation selects `BaseColorWithoutBloom` for
`WithBloomInCameraTargetAlpha()`. Opaque depth-writing materials can use
Unlit with an authored tint, a recolorable Color or a verified local image.
Without a declared `_MainTex`, preparation checks how the selected D3D11
fragment programs sample and use an alternate texture. It can carry the
image and UV transform to the private material when the variants agree.
A separate policy handles multiple neutral inputs sharing one image with
identity transforms. Ambiguous images retain the neutral approximation.
The mapped state retains primary blend, culling and depth settings. It
does not restore lighting, screen effects, animation or auxiliary passes.

For a depth-writing cutout, supply the extended pack identified by
`PreparedUrpMaterialFallbackBundle.CutoutStockPackSha256` or the particle
color pack as `stockPack`. For a declared `_MainTex`, the adapter checks
cutout tags, keywords and the `_Cutoff` or `_Cutout` binding. For a supported
alternate image, the sampled alpha comparison identifies the bound scalar
by buffer and offset. The mapped `/unlit/cutout` program discards samples
below the native threshold before writing color or depth. The original
render queue is preserved. Dithering and dissolve effects can differ.

The particle color pack also includes the cutout program.
Supply it as `stockPack` to retain per-vertex RGBA for eligible straight-alpha Standard Unlit particles.
Check the lowercase SHA-256 with `IsSupportedStockPackSha256`.
For source-level selection rules and pack addresses, see the [fallback shader pack reference](FallbackShaders/README.md#compiled-packs).

Mapped material admission checks the source Shader, feature selectors, and the properties captured for the fallback recipe. Animating a source property used only by an omitted effect leaves the base-color mapping usable. Captured inputs stay fixed unless the consumer explicitly declares a live source tint.

For a material with authored `_Color` events, use
`loaded.CreateMaterialWithSourceColor(original, lastWrite)`. Omit `lastWrite`
before the first event. A late first instance needs the exact value last passed
to `original.SetColor`. A value obtained with `GetColor` can round again when
written. Keep one receipt per shared material and use its `Copy` in the
renderer slots. On each color change on the owning Unity thread:

```csharp
original.SetColor(colorId, value);
if (mapping.Tint == UrpMaterialFallbackTint.FollowSourceColor &&
    !mapping.TryUpdateSourceColor(value))
{
    // Report the rejected update. The previous admitted tint stays in effect.
}
```

Only opt in for the actual source material and a Color write to `_Color`.
A Vector or missing declaration keeps the immutable mapping. Dithered
opacity requires alpha 1. A depth fade admitted with a translucent tint must
stay below 1. A new registration checks the live source against the accepted
copy. Other captured properties, selectors and the original load-time color
receipt keep their existing checks. Do not forward writes to private fullscreen
draws or unrelated property blocks. Keep reporting the mapping as degraded.

Under `BaseColorWithoutBloom`, a two-pass RGB surface may use a single
additive front-face approximation. The first pass must draw opaque back
faces without depth writes. The second must draw additive front faces
with depth writes. Both must agree on depth and stencil tests. The only
additional pass allowed for this pair is a trailing shadow-caster UsePass.
The selection records the dropped passes. This loses back-face shading,
refraction and any inherited shadows, so report it as degraded.

For RGB-only targets, the mapped pass can ignore a separate standard alpha blend operation when the RGB operation is Add and both alpha factors are valid.
The mask still excludes alpha.
Under `BaseColorWithoutBloom`, an opaque depth writer with One/Zero RGB and One/One Max alpha keeps destination alpha through Zero/One Add.
The no-bloom policy excludes the source bloom contribution.
The ordinary policy still holds this Max case.
Non-Add RGB operations and unknown alpha operations remain unsupported.

A single mapped color pass can retain a common read-only stencil comparison with reference zero, full masks and Keep operations.
Its comparison is part of the prepared state key and is written into the private shader.
Separate face comparisons, stencil writes and auxiliary passes with non-default comparison remain held.

A simple SpriteRenderer can supply the effective `_MainTex` for a mapped premultiplied slot without a saved base texture.
The live texture must belong to its current sprite.
The renderer must have a single mapped slot, white tint, no mask, no flips, no atlas packing and no split alpha.
Other material overrides remain subject to the stock binding checks.
This approximation is distinct from the authored native Sprite route.

The mapped color pass preserves disabled depth testing on surfaces with depth writes off.
Mapped particle bodies may use the authenticated premultiplied stock program.
The Billboard API accepts native billboards and stretched particles in View, World, Local, Facing and Velocity alignment, plus single-slot mesh particles with disabled trails.
The captured alignment stays on the Unity renderer.
This rule is specific to the mapped base-color pass.
Mesh particles require one triangle submesh with positions and at least two UV0 components.
The active streams must supply position, optional normal, color and UV in order.
They may end with AnimFrame, UV2, or UV2 followed by AnimBlend.
The base-color pass uses the first UV and does not interpolate flipbook frames.
The source and clone must agree on geometry, alignment, streams and GPU selection.
The material stays non-instanced.
Unity supplies motion and geometry, while the approximation drops vertex color and other effect-specific shading.
Unity applies the renderer's single finite `_Color` override to the mapped body through its existing property block.
This tint can color the approximation even when the original effect had no `_Color` input.

An original premultiplied particle shader with proved plain and soft MONO pairs can keep its own vertex color, texture and RGB-only blend state through stereo conversion.
This is separate from the mapped color approximation.
`MonoToSpiPremultipliedParticleBindings` records the authored draw requirements.
The soft pair also requires the current camera's depth for the matching eye.
A conversion receipt does not supply this resource or authorize publication of a complete Billboard body-and-trail material array.

For graphs, the returned `Source` is the same prepared object.
Load its exact `GraphContentPlan`, bind it with `LoadedCurrentUrpForwardBundle.BindGraph`, and load the separate `CopyCompanionBytes` archive.
Share the actual companion bundle for equal `CompanionSha256`.
Construct `LoadedUrpMaterialFallbackBundle(recipe, loadedSource, companion)` and pass it to `PrepareRootCompatibility`.
Material and Shader getters use independent graph member identities.
External base textures retain their existing unsupported result; the local texture-class check uses the Material's member.

The loaded fallback borrows graph objects until all mapping associations and caller-owned native copies retire and `TryDispose` succeeds.
Dispose it before the loaded graph binding, then release the source lease.
Cancellation rejects admission and drawing while cleanup can still drain.
Keep the companion alive through that same retirement.
Standalone preparation still returns its separately addressed `Source`; load that source as before.
Native group admission, complete arrays and `Degraded` reporting remain separate from recipe preparation.

A fully mapped stock `MeshRenderer` keeps its original property blocks and Unity's renderer/slot precedence.
The fallback can use a finite `_Color` override when the source also declares `_Color` as a Color.
Overrides of other inputs declared by the compiled fallback hold that renderer group.
Properties outside the fallback's input inventory have no effect on its rendering.

For consumer color copies, use `PreviewMaterialColorCopy.Create(original, color, created)` to retain associations at the actual allocation boundary.
The callback runs before the color override.
Retain acquired handles even if a later operation throws.
Failure destroys the new Material, but the caller still owns those handles until retirement finishes.
The existing two-argument overload retains its behavior.

For a partial standalone result, mapped recipes require a catalog with local Material hold proof, plus the exact converted report for the source Shader.
A blended surface also needs a typed source Color or a local base image.
Keep the partial status on the conversion and report the groups that actually use these materials as degraded.

The depth utility belongs to the adapter. Compiled stock fallback packs are optional and supplied separately.
For named shader dependencies, use `OriginalDependencyConversionOptions.UseStockUrpFallbackApproximations` with the original stock pack.
Resolve each address from the matching `StockUrpNamedFallbackApproximation` descriptor and establish its native owner and inherited-pass requirements.
Mapping a converted Material is a separate opt-in.
Any unavailable pack or unsupported mapping leaves the dependent group on its normal admission path.

## Build

Prepare the [depth shader](#preview-depth-utility) first. Set `GameManagedDir` to `Beat Saber_Data/Managed` from the target installation. The normal project build resolves the converter and Core through project references.

```fish
dotnet build ShaderConversion.Unity/ShaderConversion.Unity.csproj -c Release \
  -p:GameManagedDir='/path/to/game/Beat Saber_Data/Managed'
```

For a local IDE build, copy `ShaderConversion.Unity.csproj.user.example` to `ShaderConversion.Unity.csproj.user` and set the managed-assembly path there.
If `GameManagedDir` is unset, the project can also derive it from `BeatSaberDir`.
For existing converter and Core DLLs, pass `-p:ShaderConversionReferenceDir=/path/to/backend-dlls` and `-p:BuildProjectReferences=false`.

Keep the normal project `obj/` location. If moving intermediate files, exclude the old `obj/**` and `bin/**` paths from source compilation to avoid compiling generated attributes twice.

## Preview depth utility

The Unity adapter embeds a private depth-copy shader at build time. It copies a selected depth array slice into an `R32_SFloat` atlas with point sampling at mip zero. The [source](Assets/PackRawDepthSlice.shader) is included. Prepare this dependency once before building the adapter or a project that references it.

1. Use a separate Unity `6000.3.19f1` project with Windows build support and the built-in `com.unity.modules.assetbundle` module enabled. Set the Windows graphics API list to Direct3D 11 only.
2. Copy the shader to `Assets/ShaderConversion/PackRawDepthSlice.shader` in that project. To reproduce the original asset identity, give its ShaderImporter metadata GUID `c7645240627769d38977077852138eca` before Unity imports it. Keep the source unchanged.
3. Save the following Editor script under `Assets/Editor`. Run **Tools → BSLOP → Build depth shader**. It builds a single shader for the Windows player.

```csharp
using System.IO;
using UnityEditor;
using UnityEngine;

public static class BuildDepthShader
{
    [MenuItem("Tools/BSLOP/Build depth shader")]
    public static void Build()
    {
        const string path = "Assets/ShaderConversion/PackRawDepthSlice.shader";
        const string directory = "Library/BSLOP";
        var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
        if (shader == null || shader.name != "Hidden/ShaderConversion/PackRawDepthSlice")
            throw new InvalidDataException("Unexpected depth shader.");

        Directory.CreateDirectory(directory);
        var item = new AssetBundleBuild
        {
            assetBundleName = "shaderconversion-raw-stereo-depth.bundle",
            assetNames = new[] { path },
            addressableNames = new[] { "assets/shaderconversion/packrawdepthslice.shader" }
        };
        var manifest = BuildPipeline.BuildAssetBundles(directory, new[] { item },
            BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode,
            BuildTarget.StandaloneWindows64);
        if (manifest == null)
            throw new InvalidDataException("Depth shader build failed.");
    }
}
```

4. Inspect the generated bundle. Its only address must resolve to `assets/shaderconversion/packrawdepthslice.shader` with the `PackRawDepthSlice` pass. Copy it to `ShaderConversion.Unity/Assets/PreviewRawStereoDepth.bundle` as required by the [project](ShaderConversion.Unity.csproj).
5. Compare its SHA-256 with `PayloadSha256` in [PreviewRawStereoDepth](Rendering/PreviewRawStereoDepth.cs). The adapter rejects a mismatch. Check the editor, shader, import settings and serialized contents before accepting any new digest. A deliberate rebuild with different bytes requires a reviewed digest change and a stereo depth check.

Keep both the source depth texture and the adapter's material alive until queued copies retire.

## License and notices

Original code, documentation and the self-contained fallback shader sources under `FallbackShaders/Sources/` use the [MIT License](../LICENSE).
Keep the [dependency licenses](../ShaderConversion/DEPENDENCY-LICENSES.txt) and [third-party notices](../ShaderConversion.Core/THIRD-PARTY-NOTICES.txt) with the distributed components.
The corresponding third-party terms continue to apply.

## Experimental APIs

These opt-in APIs add bounded diagnosis, draw or load-only ownership. The ordinary host admits the services documented above. Use the exact artifact, conversion report, native owners, camera and complete resource contract for any experimental route. Profile each feature with your intended target and views.

- [Native variant selection](#advanced-native-variant-selection), [associated camera features](#exact-features-for-one-camera-pass) and [tessellation](#typed-tessellation-metadata)
- [Controlled renderer preview](#controlled-preview-of-converted-shaders), [unlit and reflections](#unlit-color-passes-and-scene-reflections) and [mixed slots](#mixed-material-slots)
- [Owned multipass](#experimental-owned-multipass) and [original MONO-to-SPI](#experimental-original-mono-spi-profile)
- [Original-content load-only ownership](#experimental-original-content-load-only-ownership), [selected prefab projection](#selected-prefab-contentfile-projection) and [independent Material closures](#independent-material-closures-for-map-consumers)
- [Offscreen passes](#ordered-legacy-offscreen-passes), [fullscreen passes](#prepared-legacy-fullscreen-passes), [directional shadows](#explicit-retained-mono-directional-shadows), [directional additive lighting](#explicit-directional-additive-lighting) and [object instancing](#explicit-original-spi-object-instancing)
- [Current URP forward camera preview](#current-urp-forward-camera-preview)

### Advanced native variant selection

Prepared camera groups support ordered player-format vertex and fragment programs through `Original2021PlayerCameraArtifact`.
Preparation authenticates the source passes, stage links, data layouts and camera aliases before publishing material and shader owners.
Static draws preserve the mesh, submeshes and complete material arrays.
Each pass keeps its own material-buffer layout.
Mono views use private camera parameters.
Active object instancing, geometry and tessellation stages, and missing required inputs remain unsupported on this path.

For a player vertex shader that always reads the first eye, preparation checks the retained mono and stereo programs from the same pass, their keywords and bindings, and the canonical view-projection layouts.
The converted vertex may append an eye input or activate an unused final `SV_InstanceID` in its original register.
The latter requires proof that the original program never addressed that register.
Both routes preserve all user input declarations and reads.
A failed proof holds the affected material group.
Independent groups such as a separately registered trail can still render.

An authored `ForwardBase` can be followed by an additive `ForwardAdd` and, optionally, a final `ShadowCaster`.
Preparation verifies each source pass and keeps the base effect in both private camera copies.
The additional-light pass needs an exact routing record, additive blending and no depth or stencil writes.
The base must have a supported variant without legacy vertex lights or light probes.
The source retains all passes and programs.
Read `OmittedPasses` for `AdditionalLights` and, when present, `ShadowCasting`.
Count either omission as degraded, including on generated trails.
Check the actual material or trail registration after `IsCandidate(report)`, which only checks the report structure.

A player vertex program can carry an unused instance value if all compatible original fragment programs in that pass provably ignore it.
Preparation matches the stage records, replays the linked programs and checks the per-pass carrier counts before creating a private camera copy.
Active object instancing and unknown fragment consumers remain unsupported.

For player shaders with shared camera declarations, preparation renames the camera bank only in the private mono copy and verifies that reversing the change restores the original entries.
A retained single-pass stereo record can remain as storage when the selected instanced pair is independently authenticated.
The native camera contract accepts layout-checked `_Time` and stereo `_ProjectionParams` fields and dimension-matched authored 2D or cube textures.

An auxiliary URP Base camera with XR disabled and a fixed full viewport can reuse a complete static native array with one authenticated pass per slot.
The view preserves slot order and draws surplus slots on the last submesh, just like the primary registration.
A missing slot, an unsupported override or a mixed pass family prevents this route.
Check trail outcomes separately even when both hands register successfully.

Equivalent native camera variants have a separate preview-only path.
`PreviewNativeVariantSelectionArtifact` groups camera-stage candidates only when their complete executable, envelope and binding/channel metadata match.
An original MONO source may append the SPI and compatibility labels only after complete source-stage validation and exact regeneration by the supported intrinsic; original SPS sources keep their existing label replacement.
Both forms preserve Header, CodeHeader and local selectors.
It adds private Shader copies exposing those converted SPI records.
A complete equivalent union keeps its existing route; when distinct functions remain, exact live selectors must identify one compatible class in every stage.
The projection uses coherent stored source cohorts, retains exact original vertex/fragment links, and rejects ambiguous or unrepresented states.
Each partition also retains a feature value shared by all of its exact source states when an otherwise neutral equal-function class would reintroduce its opposite label.
Existing discriminator conditions already filter their alternatives; same-valued and absent labels keep their prior neutral behavior.
Missing feature values and conflicting partition conditions reject.
Every original object, complete program table, selector and non-camera pass stays intact.
`OriginalNativeVariantSelectionPreviewPlan` composes this derivative with an already verified graph plan; `ResolveNativeEquivalentVariants` requires exact original and private Shader getters plus the stored Material owner.
It guards effective selectors and every exposed copy property.
No shadow keyword is enabled and no strict-matching setting is changed.
Native strict missing-variant failures remain failures; managed equivalence does not establish native selection or pixel output.
Default production admission is unchanged.

When complete structural occurrence metadata is present, this path validates every original/added record, code identity and append association before deriving pass-scoped candidates.
This allows separate authored passes to share an original program without attributing every added copy to every pass.
Missing or unknown occurrence formats keep the existing strict fallback.
The source/added envelope, ABI, selector, linkage, input and ownership checks remain mandatory; occurrence metadata supplies no values or renderer capabilities.

Optional equivalent-variant discovery leaves a Shader unchanged when complete original/added occurrence and native-field proofs establish that its only reported `$Globals` group belongs to Meta passes and every ordinary camera record has no such bank or binding.
Meta fields remain baking inputs; they do not become a camera Material ABI.
Real camera groups, mixed camera/Meta groups and incomplete or inconsistent associations keep their existing strict readers.
This changes no ordinary preparation, program, source pass, input provider or native rendering admission.


Single-camera original-SPS feature families may use the same private class path after their existing complete-source input reader qualifies.
Selector labels become neutral only inside disjoint partitions guarded by labels invariant within every complete executable/layout class.
A label that distinguishes functions in another partition stays guarded there.
Correlated invariant labels without a complete represented joint domain keep exact matching.
Repeated occurrences are aliases only after complete record equality; separate added programs may share one exact original association only when their full original and added function, envelope and ABI proofs agree.
Original records and programs stay intact.
Recognized positional original-source reports bind expected added-stage coverage to the complete SubShader/pass/stage provenance; sharing an original blob across passes does not merge their added associations.
Within that pass and stage, each added occurrence identifies its original by the exact program, shader model and hardware tier.
Reused blobs in different tiers retain their separate records; distinct conflicting records within the same ownership key reject.
Other report shapes retain their existing association checks.
When keyword-only classes overlap solely through a complete native tier domain, optional projection retains the unchanged Shader only after the existing family and every positional original-SPS record/report pair qualify.
Every paired camera stage must retain the same native tier domain and its complete selector coverage; class ownership must be unique within each tier.
No function or ABI equivalence is inferred between tiers.
Missing tiers, peer stages, source associations and same-tier conflicts retain rejection.
Native Shader selection and the family’s material/input/lifetime guards remain authoritative.
Exact single-pass original-SPS class closures may retain the original Material's instancing capability flag under a lifetime snapshot only when the selected contracts have no object-instancing selectors or buffers.
The source family, immutable class receipt and reconstructed contracts must agree on both retention policy and the complete retained-source absence witness.
Receipt source validation replays that witness from the exact artifact/report before equivalent-class resolution; an unsupported or mismatched policy rejects.
This policy also covers a family whose currently selected source flag is false, so one family can serve its exact original owners without changing their flags.
The controlled copies still use non-instanced programs; no source flag or instance producer changes.
Selected depth textures and reflection probes retain the existing single-pass input checks and producers.
Opaque MONO, object-instancing and original source-viewport routes keep their existing paths; this extension gives none of them a provider.

A separate complete one-pass union can prove hardware tiers neutral when every retained original and added vertex candidate has one identical full function/envelope/ABI, and the same holds independently for every fragment candidate.
Each paired stage must retain the same bounded native tier domain and the complete selector domain within every tier.
`PreviewEquivalentCameraStage.TierNeutralMetadata` records that only the tier annotation was additionally excluded from equality hashing; `HardwareTiers` preserves each candidate’s exact original/added annotation.
Every raw record, tier, keyword, original object and program stays unchanged.
The private Shader retains all equivalent SPI candidates, allowing native selection among equal functions without selecting a tier or enabling a label.
Distinct functions, incomplete tier domains, non-tier ABI differences and unproved source associations keep their existing routes.
The ordinary source-family, owning-getter, Material, input, lifetime and strict-matching checks remain required.
Metadata qualification does not establish native selection or both-eye output.

Complete authored multipass camera families can separately authenticate existing ordinary or typed-global class receipts through `ProjectNativeAuthoredEquivalentVariantReceipts`.
The projection rechecks the complete original camera and deferred pass set, every original/added source association, the exact function/envelope/ABI class, exposed property schema and authored native input/owner policy.
An additional family selector must be constant within each complete original/added camera stage; every effective selector is still captured and lifetime-validated.
The projected receipts reuse the same private Shaders and retain the full authored property-block and controlled static-slot guards.
Normal or Tangent inheritance then proves the original/selected vertex ABI for every retained class candidate under that exact receipt and full selector snapshot.
It does not reselect an absent exact state, synthesize input values or drop a camera/deferred pass.
Unsupported projections keep exact matching; native strict-selection failures remain failures.
Metadata and ABI qualification still require target-player rendering verification.

The authored class route retains a separate native static renderer and Material-slot witness.
Its bindings remain separate for each slot and revalidate the exact MeshFilter, Mesh, submesh count, complete Material array and source Material before submission.
The existing native renderer property-block policy and engine-owned object prefix still apply, including the existing restriction on last-submesh overlays with property blocks.
This witness does not use the controlled static-property input provider or add a renderer, input value or variant capability.

For initial-capture continuations, `PreviewNativeVariantSelectionArtifact.CreateCapture` proves complete equal candidate classes from both original and added programs, envelopes and typed stage records.
Compose it with the audited capture artifact; `OriginalNativeVariantSelectionPreviewPlan` retains the capture pass map and every existing object.
Private class copies remove only proved equivalent selector labels.
Material/global selectors, non-equivalent features, capture inputs, ownership and native strict matching remain guarded; no missing feature gets a default.
Fresh source-program indices and hashes are required.

For reports with an authored native material group, the optional private class path follows ordinary source-family precedence.
If no earlier specialized family wins and the exact Sprite reader qualifies, it does not create a generic typed-global class receipt; the ordinary Sprite owner and selector resolver remains in use.
When the selected family is native Line or associated-camera, it keeps the ordinary owner and selector resolver.
Ordinary class receipts do not represent the Sprite input contract, generated Line ABI and texture-default policy, or the associated family's stored Material owners, keyword scopes and retained source capability policy.
This applies to complete equivalent unions and split classes; earlier specialized and typed families keep their existing routes.
An existing receipt with a different policy still rejects.
This adds no equivalent-variant Sprite or Line draw capability and changes no source Material flags, program tables or native variant requirements.

The adapter depends on the managed backend and Unity/URP APIs, not on PreviewMod, its gallery or test orchestration.
Game observation bridges in PreviewMod are internal diagnostics; a consuming mod supplies its own callback subscriptions and resource lifetimes.
The adapter's embedded utility shaders are runtime resources, not gallery fixtures.
Internal backend metadata access uses a compile-time friend boundary without exposing serialized parser types as public APIs.

### Exact features for one camera pass

`TryReadAssociatedCameraMaterialFeatureFamily` selects the default reader's unique primary camera pass from complete ordinary source/output program associations.
It preserves every observed feature dimension and checks complete executable hashes, envelope round trips, native bindings, selector scopes, model/tier and capability requirements.
It reconstructs the retained MONO view in a private clone and reuses the existing intrinsic converter to regenerate every envelope and native record; preparation and Material resolution perform this proof, while draw and release checks only revalidate the retained native state.
Old reports without original program indices and hashes must be regenerated; converted program and bundle payloads are unchanged.
Resolve with the exact stored/native Material getter or its checked `_Color` copy.
The source Material's instancing capability is preserved when the complete associated source proves that no object-instancing execution path exists; the owned static submission copy must keep instancing disabled.
Actual local/global keyword states and scope remain guarded until release; changes require re-registration.
This is selector selection only: it supplies no buffer, texture or global values and retains the default input, ownership, renderer and pass restrictions.
A selected no-fog cohort needs no fog fields when its stored programs declare none; a selected fog cohort still needs its actual fog provider.
Other camera passes, extra stages, capture and source instance-dependent variants need their existing explicit profiles.

The associated-camera family also has an explicit current-bloom input profile.
Original metadata locates each buffer word, texture and sampler; the Core proof checks the complete unchanged projected UV expression and every original fragment sample across all source cohorts.
It preserves the scalar eye correction's DP2 and ADD operations.
No shader/asset name, fixed source offset or executable hash selects this profile.
Stored unexposed values, native properties and renderer property blocks cannot be overwritten.

A host opting into diagnostic native inputs can implement the optional `ICurrentBloomFogSource` alongside `INativeShaderResources`.
Return the actual final same-`UniversalCameraData`, same-frame RenderGraph destination and producer arguments as a borrowed `CurrentBloomFogFrame`.
The producer must publish that Texture2D as `_BloomPrePassTexture`; its graph lifetime is declared by both input and draw passes.
CPU global getters, pixel-extent ratios, legacy persistent texture fields, mirror publications and temporary values do not satisfy this API.
The adapter checks resource identity/origin, two physical eyes with equal projection scales/skew, finite symmetric horizontal offsets with zero vertical offsets, stored-owner absence and unchanged publication through submission.
The old scalar receives the right horizontal offset only after those checks; asymmetric or vertical offsets remain unsupported.
Optional fog values are the producer's offset, attenuation, height start and height.
The host retains texture ownership and must invalidate stale observations.
Upload/submission validation retains the complete publication arguments and sampled texture descriptor.
Reusing the same sequence and RenderTexture while changing camera, frame, origin, ratio, eye offsets, fog values, extent, format or sampling/scaling flags rejects.
Numeric arguments compare their Float32 words.
This allocation-free snapshot adds no texture, global setter or scene search; object/descriptor consistency does not prove a native allocation generation, resource view or GPU contents.

`BeatSaberBloomFogSource` checks the HMRendering module ID. Beat Saber `1.47.0_38915` shares the pinned 1.46.0 module ID. The 1.45.3 ID is also recognized. A later installation needs a matching module.
It delegates hook subscriptions to the consuming mod.
Create it on Unity’s main thread and subscribe to its exact `ExecuteCallback`, `PublicationCallback` and `FogCallback` methods using the consuming mod’s callback mechanism.
Forward actual original arguments to `BeginPass` / `CompletePass` / `EndPass`, `BeginPublication` / `CompletePublication` / `EndPublication`, and `BeginFog` / `CompleteFog` / `EndFog`, respectively.
Each prefix returns opaque invocation state for the matching postfix and finalizer.
Complete methods require the real original-run flag; End methods require the original exception, which the bridge must preserve.
Always finalize invocations, including skipped and failed originals.
Capability discovery installs no producer hooks and does not establish a live publication.

Fog observations follow a per-invocation stack.
The pinned producer can recursively refresh fog when its exposure flag changes.
Nested successful originals qualify only when all four consumed Float32 words agree, including signed zero; prefix/postfix order alone cannot establish which differing nested write was final.
Values publish after matching finalization, and sequential top-level invocations retain last-publication behavior.
Context retirement releases every pending fog/light token; late retired callbacks cannot authorize or invalidate a newer publication.


The source resolves the actual graph destination only during ExecutePass, observes its temporary and final publications on the exact command buffer, and rejects changed pass/camera/renderer/fog ownership, incomplete or unordered observations, skipped originals, stale frames and changed/released RT descriptors.
Before completing ExecutePass it resolves the destination again while the graph registry is current and requires the same RT identity.
Context retirement and disposal clear borrowed references.
The consuming mod owns its hook subscriptions, producer and native graph resource lease; retain all three until consuming registrations drain, then remove hooks and dispose.
The provider does not lease, copy or destroy the game RT.
Managed identity, descriptor and liveness checks cannot detect every native allocation-generation/view/content change.
The independent consumer snapshot and compiled-read/binding qualification remain required.
Game bloom/fog never substitutes for Unity/BiRP lighting/fog, SH, reflection, shadow or fade requirements.
Ordinary scalar/vector mod globals with exact original `StaticMonoOriginalGameValue` metadata use Unity’s existing named global-value path, including native state when no mod writes them.
This preserves optional overrides and their source branches rather than forcing a colour or requiring a known writer.
The exact stored/native Material absence, metadata shape, property-block and same-draw value checks still apply.
Unexposed global textures retain Unity’s native absent state when no producer publishes them, allowing the unchanged shader to select its own fallback.
When AudioLink supplies `_AudioTexture`, the preview borrows that exact texture.
Declaration alone does not make a global texture mandatory.
Compiled dimensions, exact stored/native Material absence and same-draw texture identity remain guarded; required camera bloom/depth/capture publications retain their separate contracts.
No audio texture is generated or substituted.
The source profile, provider observation and native draw admission are separate qualifications.
Confirm the rendered result after both producer and registration qualify.

An exact named global texture/transform family can use an added private Shader exposing only its proved Texture2D names.
Every original object, executable, selector, property and render state remains unchanged.
The original Shader and stored/native Materials must still omit both texture and transform names.
Exact graph getters, native property metadata and source receipts own the private declaration.
The controlled Material copies properties on the source Shader before restoring the private Shader, restores its previously witnessed complete banks, then binds the actual current global texture, including native null, with exact readback.
Drawing also requires the complete typed constant-buffer binding, this refresh’s completed texture setter and this frame’s unchanged global words/texture identity.
Unity 6000.3 specifies that non-null [Material.SetConstantBuffer](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Material.SetConstantBuffer.html) overrides every variable in that bank, including any implicit native transform entry.
Every applicable source camera cohort must retain the same complete bank layout.
No generated transform value or substitute texture is supplied.
Refresh validates the previous owner before resetting setter/upload witnesses; incomplete preparation cannot submit.
Copies without the exact private declaration retain the original property-absence guard.
Graphs without the necessary named-global report descriptor skip this optional derivative before archive work; the descriptor grants no admission.


### Typed tessellation metadata

`TryReadTessellationMaterialFeatureFamily` reads an explicit selector-resolved VS/HS/DS/PS family.
Qualification uses the embedded serialization schema, exact ordered envelope/record selectors and native bindings, full envelope round trips, original/output program regeneration and complete control-point/patch/Domain links.
Resolve with the exact stored/native Material getter; `RequiresNativeAuthoredMaterialOwner` identifies that requirement for authored native groups.
Programs, pass states, selectors and instancing capability stay unchanged.
The selected static triangle renderer must retain every consumed mesh channel.
A missing declared channel is accepted only when the exact selected VS/HS/DS/PS chain proves that its vertex flow reaches no control-point component read by any Hull phase or Domain.
This is limited to the closed implicit-passthrough Hull profile; declarations, geometry and input values are unchanged.
Complete authored native Material groups, the canonical object prefix, current camera inputs and authored Texture2D resources are supported.
Declared standard UnityLighting SH coefficients can use the current-scene sampler described below after every original selected stage proves that it reads only those supplied coefficient lanes.
Every other lane remains denied by that read proof.
Each renderer/material slot owns its input snapshot independently; current scene illumination does not fulfill original whole-native lighting groups or padding.
Four-stage capture, other lighting and additional camera inputs without a qualified producer remain unsupported.
Malformed provenance throws; ordinary readers retain their extra-stage rejection.

The explicit tessellation family can supply `_ScreenParams.y` from the actual current RenderGraph color attachment after every selected original stage proves that the other `_ScreenParams` lanes are unread.
Its complete private vector describes actual attachment coordinates; X/Z/W do not replace packed-source width semantics.
The exact Float32x4 field is at byte 80 of the 128-byte `UnityPerCamera` group.
Upload and submission require the same live camera, frame, full fixed-size attachment, target and viewport; XR also requires the existing full native physical-eye viewports.
Backbuffers without an available texture, scaled/subrect attachments and other consumed screen lanes remain unsupported.
The adapter borrows the current texture and allocates no replacement.
Existing 128-byte and 144-byte Time/Projection camera layouts remain supported when their complete read masks qualify.
Conflicting Screen/Projection fields at the same address still reject; this is not a stage-specific camera-buffer service.
Original native Material groups, source selectors and per-renderer SH guards remain separate obligations.
This metadata proof does not qualify current native factors, workload or patch/eye delivery.

The first four-stage tessellation `CanSupport` check queries the actual Unity D3D11 device for `D3D11_OPTIONS3.VPAndRTArrayIndexFromAnyShaderFeedingRasterizer` using one owned 1×1 texture.
Use the creating Unity main thread outside rendering.
The query releases its acquired COM references; the texture stays owned until runtime disposal and observed deferred destruction in `PumpCleanup`.
Dispose and pump cleanup after a failed check too.
No native pointer lookup or texture allocation occurs in input/submission validation.
Windows x64, Direct3D11, native tessellation support, the retained texture and recorded device identity remain guarded.
Keep one stable Unity graphics-device lifetime; dispose and recreate this runtime after device recreation.
Same-adapter replacement is not detectable from managed identity strings and no reset recovery is supplied.

The same reader also qualifies a separate original-SPI VS/HS/DS/GS/PS camera family.
`UsesTessellationGeometryFeatureSelection` identifies this route.
It independently replays a retained MONO-derived Hull camera correction before any approved point-output topology repair, then checks the complete five-stage selected cohort with strict finite geometry emission.
Stage-local keyword domains stay distinct.
The GS must be the sole layer-producing rasterizer stage, with no viewport-index semantic, textures, source-control service, object instancing, scene SH or screen-height input.
Resolve requires the exact Shader getter and stored Material owner; authored typed Material groups remain Unity-owned.
Current time, projection, paired camera/VP arrays and the canonical object prefix use the existing providers.
Registration uses owned direct static `DrawMesh` and the controlled paired attachment witness at recording, upload and submission.
This path requires native tessellation and geometry support, and does not query Domain-stage OPTIONS3 because the GS produces the layer.
Source reports and general runtime admission remain unchanged.
Shadow inputs and tessellation workload need separate qualification; reading metadata does not prove native execution.

`D3D11OriginalTessellationSource.ValidateNativeBufferReadCoverage` is a read-only Core proof for unchanged original VS/HS/DS/PS bytes and an exact original stage plan.
A non-null `ConstantBufferSlot.ReadableMasks` constrains every reachable read in that buffer; unconstrained buffers retain their separate native obligations.
The proof validates every Hull phase and Domain input without emitting executable bytes.
It neither supplies values nor grants runtime admission.
The ordinary tessellation converter still requires opaque native buffers.

The capability result does not prove actual patch topology, index/control-point/physical-eye association, Domain layer delivery or original pixel parity.
Source factor bounds also do not certify current native Material/property-block values.
Those remain separate target execution and owning-input evidence; no factor limits or substitute values are imposed by this profile.

### Controlled preview of converted shaders

`PreviewMonoShaderRuntime` is a separate, explicit development-preview owner for complete original asset clones.
It selects converted viewer programs through exact report and embedded shader metadata and can render in single-view or structurally supported two-eye SPI mode.
Default `LegacyShaderRuntime.CanSupport` and production graph admission remain unchanged.

The explicit diagnostic route also accepts SpriteRenderers whose selected compiled programs prove the supported native per-draw layout and Sprite inputs.
It submits the original renderer with private material copies, retaining Unity's generated geometry, Sprite color, flip and transform.
A consumed per-renderer texture must match the actual Sprite texture or alpha-split texture.
A matching effective native texture override is retained; when it is absent and the source Material texture is empty, the adapter explicitly binds the current Sprite resource.
This current-component provider does not assert automatic native binding for an unmarked custom shader.
A sole untagged primary pass also qualifies; native pass projection, input and ownership checks remain required.
Unknown consumed property-block or buffer overrides reject.
Original materials, textures and property blocks remain unchanged.
Profile changes require registration again.

For Sprite shaders with retained lighting variants, `TryReadNativeSpriteMaterialFeatureFamily` can select a canonical native `NORMAL.xyz` contract when the exact current Material cohort has both `LIGHTPROBE_SH` and `VERTEXLIGHT_ON` disabled and consumes no lighting buffer.
Resolve through the exact stored/native Material owner or its checked `_Color` copy.
Keyword scope and effective state remain guarded through upload and submission.
This selector-only family grants no generic Material/global input fallback.
Other Materials using the Shader keep their existing route; a Material shared across Sprite and other renderer kinds requires a separate per-renderer contract and remains unsupported here.
Native Sprite geometry supplies the input; no normals or lighting values are created.
Original input words and individual generated Sprite pixels require separate native evidence.
Additional consumed Shader texture defaults retain null bindings only with an exact source declaration, matching current native property type/dimension/effective default and a null native Material slot.
Source/copy bindings and effective property blocks remain guarded; an unresolved authored texture is not replaced.
Sprite discovery validates serialized field bounds before treating valid Int32/Bool32 material scalars as a non-match for its private-buffer profile.
Such reports continue through the existing ordinary reader and typed native-material fallback; malformed fields and exact member/report identity errors still reject.

An original-SPI scalar native-group family can also use the Sprite owner when its exact selected cohort has lighting disabled, no lighting buffer, a canonical object prefix and supported native Sprite channels.
The complete `$Globals` group remains on the refreshed Material; Int32 controls and unexposed fog words are not reconstructed.
The exact stored Material getter, property declarations and selector state remain guarded.
Sprite texture ownership and property-block restrictions are unchanged, and `$Globals` or object-prefix constant-buffer overrides reject.
This composition does not grant other typed families Sprite support or establish native GPU delivery by metadata alone.

`PreviewNonParticipatingShaderInputs.OwnsSourceNullSprite` checks an exact source-proven no-geometry Sprite occurrence and revalidates its borrowed source/clone state.
It supplies no input or draw.
A selected Sprite profile may retain such occurrences without a draw only when the same registration owns their handoff; every live Sprite sharing the Material still requires its exact original-slot draw.
The handoff continues to guard source absence and owner lifetime before native culling.

For retained `UnityPerDrawSprite` layouts, the same Sprite family selects one exact non-instanced cohort before comparing field offsets.
It recognizes the target native 32-byte group with color at byte0, flip at byte16 and external-alpha flag at byte24.
Unity retains the complete group through the original SpriteRenderer draw; the adapter does not upload reconstructed values.
`WithNativeSpriteGraphMaterialOwners` attaches an immutable archive/report receipt for external Material owners.
Resolve with the exact member, signed Material identity and owning getter.
A standalone local owner uses the existing local proof; nonlocal owners require the graph receipt.
Effective constant-buffer overrides still reject.
An optional absent split-alpha texture may retain the declared Shader default only with its exact Material owner, matching native declaration/default and null source/copy bindings.
No texture or alpha flag is created.
If a split-alpha resource later appears, register again.
Compilation and CPU ownership checks do not establish native alpha-split delivery.

`TryReadGraphTrailAuthoredMaterialFeatureFamily` is a separate selected route for standalone one-slot TrailRenderers whose exact graph Material points to a shared Shader.
It proves typed member/ordinal/Material/Shader relationships and original/selected compiled Color/Flip reads.
Hidden Color/Flip declarations qualify only as ordinary authored Material properties; PerRendererData fields and original instanced banks gain no provider.
Resolve through the exact graph object getter and optional checked `_Color` copy, then use the existing explicit native-input-inheritance registration.
Actual source Material getters feed the existing private bank writer.
Both whole-renderer and slot0 consumed property/constant-buffer overrides reject; each packed bank must also have no explicit constant-buffer override on the original or checked tint Material.
Selector, owner and source Shader drift reject through submission.
Source programs, alternative cohorts, defaults, property blocks and TrailRenderer history/settings stay unchanged.
This metadata qualification does not prove native generated geometry, numeric bank words or rendered delivery.

#### Non-drawing renderers and native lines

`PreviewNoGeometryRendererRegistration` handles a narrower case: an original serialized GameObject contains exactly its Transform and MeshRenderer, with no geometry producer, static batch or additional stream.
The caller must independently prove that source shape and exact original Material/Shader getters, then retain exact Instantiate provenance for selected clones.
Create the handle before exposing the clone, on the Unity main thread outside rendering.
It preserves component, slot and activity state and owns reversible `forceRenderingOff` suppression.
Producer or identity changes latch rejection before camera culling.
Retire or destroy the clone before disposing the handle.
This supplies no font rendering and cannot exempt a real text or particle consumer.
Native renderer absence alone is insufficient source proof.

The explicit native LineRenderer diagnostic selects the effective Material/global feature cohort before collecting required inputs.
`TryReadNativeLineMaterialFeatureFamily` provides a separate typed-MONO route with exact selected VS/PS program signatures and component-flow proof.
A declared input may lack a line attribute only when every selected link proves it unobservable.
Native homogeneous position, generated color and UV0 retain their original producers; normals, tangents and UV values are not fabricated.
The canonical native object prefix, current camera inputs, source points/curves/alignment/texture mode/lighting flags, property blocks and lifetime remain guarded.
Unsupported retained cohorts still reject when selected.
Missing consumed textures and selected camera depth keep their separate resource checks.

For that explicit family, `UsesNativeLineFeatureSelection` identifies the selected-owner route.
Call `ResolveNativeLineFeatures` with the original Material or its checked tint witness, the source-prefab Material PathID and the exact report-member owning getter.
This allows an unchanged engine-owned texture default only when that particular stored Material has a unique explicit null texture PPtr and the current native Shader has the matching documented default, type and dimension.
Other Materials sharing the Shader may have real assignments.
Missing or conflicting saved entries, unknown defaults and changed owners still reject.
Keep the owning content and witnesses alive until registration release; the getter and original/copy bindings remain checked through refresh.
No texture or default pixels are created.

#### Read reports and bind exact native owners

Native material lookup shares repeated Shader property names only when their types, flags other than `HideInInspector`, bit-exact defaults, range limits and texture metadata agree.
It retains every declaration and Material value, caches the validated lookup for that Shader owner, and requires registration again if the source Shader changes.
Conflicting metadata and unknown queried types reject.
The serialized native-material family reader applies the same rendering-metadata comparison before folding repeated names into its property-type lookup; all source declarations stay intact.
The preview reads the exact converted object through `PreviewMonoShaderContract.Read(artifactBytes, report)`.
For shared procedural compatibility payloads, the reader validates every explicit `CompatibilityOccurrence` against the complete metadata record, original source record, pass/stage identity, physical table coverage and producer/consumer links.
Legacy positional reports keep their existing association contract.
This validation supplies no native source inputs or procedural draw admission.
Use the verified consumer or shared artifact containing that report's serialized member and signed Shader PathID.
Establish the loaded native `Shader` identity through the loader's exact object getter; names, hashes and load order do not establish this association.
Omit unchanged shaders from the mapping, including unchanged shaders in partial outputs.
The metadata reader accepts the existing 2019.3 schema, exact `2018.1.6f1`, and exact `2021.3.16f1` player schemas.
The 2021 reader uses the frozen converter's validated player-program and parameter-blob associations.
It retains common and variant buffer extents separately; reading those descriptors does not fulfill their original
native composition or time-provider requirements. Unsupported structured/native source layouts still reject.
Each must supply exactly one supported converted viewer pass in its first authored subshader. Additional authored subshaders stay retained and unserviced.

```csharp
var preview = new PreviewMonoShaderRuntime(enableDiagnosticNativeInputs: true);
var contract = PreviewMonoShaderContract.Read(verifiedArtifactBytes, convertedReport);
if (!preview.CanSupport(contract, out var reason))
    throw new NotSupportedException(reason);
var attachment = preview.Attach(camera);
var registration = preview.Register(consumerOwnedRoot,
    new Dictionary<Shader, PreviewMonoShaderContract> { [exactLoadedShader] = contract });

// Restore authored forceRenderingOff before Register. Wait for IsReady/Error.
// Dispose before destroying the root or releasing its loaded content.
registration.Dispose();
attachment.Dispose();
preview.Dispose();
// On subsequent main-thread frames, call preview.PumpCleanup().
// Keep borrowed content alive until registration.IsReleased and ownership drains.
```

This route preserves authored mesh objects, renderer transforms, material properties and textures.
Each serviced renderer/material pair has private native-named constant buffers and a material copy.
The opt-in native particle path below delegates the exact matrix-only `UnityPerDraw` prefix to Unity instead of replacing it.
For separate static mesh draws, typed original instance banks are retained without binding only when every
declaring SPI record requires `INSTANCING_ON` and both stages have converted non-instanced records.
The owned material copy disables object instancing for those individual draws; the source material remains untouched.
Local or global activation of the instanced variant rejects before submission. This does not supply original
instance data, preserve an original batched dispatch, or qualify instanced execution; those requirements remain deferred.
A single structural camera role may also retain an instancing-enabled source Material when replay proves its original instance bank and the private pass contains only non-instanced pairs.
Selection requires the effective object-instancing keyword to stay off and the stored Material and any authorized color copy to retain the same capability.
The private draw uses the typed material group and static renderer checks. A change in capability or keyword state requires a fresh selection.

Current camera matrices, projection, time and camera parameters are sampled during execution.
`_LightColor0` and `_WorldSpaceLightPos0` use the current camera's URP main directional light constants, including URP's no-light defaults when there is no main light.
They are engine inputs rather than required source-material properties; explicit authored material properties with these names still use their source getters.
This does not recover the asset's original scene lights, additional-light passes or shadows.
The explicit diagnostic-input flag permits reported controlled ambient SH, reflection cubes and LPPV inputs, plus zeroed remaining native fields.
The preserved `UnityStereoEyeIndex` buffer permits only a non-array Int32 scalar at byte zero of its 16-byte layout.
Its diagnostic value is an all-zero integer word; converted SPI programs obtain the active eye from their instance/rasterizer input.
This does not enable other integer, Boolean, array or instancing inputs.
It does not recover original lights, probes, capture textures or game resource state. Missing authored fields and unknown native texture providers still reject.
Keywords required by every stored converted viewer program are enabled only on the owned material copy.
`_ShadowMapTexture` needs no binding when every declaring SPI program requires `SHADOWS_SCREEN` and that keyword is disabled both locally and globally.
The retained shadow variant remains unserviced; enabling it rejects before submission rather than substituting shadow data.

#### Camera viewport and depth ownership

The development preview retains its opaque-queue rejection when only a report-wide depth requirement is available.
For an otherwise legacy-supported Shader used by an opaque MeshRenderer Material, it may select the existing exact associated-camera
family instead, but only when every current Material using that Shader passes `RequireDepthFreeAssociatedCameraSelection`.
This checks the actual effective local/global selectors and retained original Material owner; the selected programs must
consume no camera depth. Source queues and keywords are unchanged, transparent-only legacy routing stays unchanged,
and selector/owner changes reject through the existing registration guards. The depth-free proof is rechecked before
upload and submission. A selected depth-consuming cohort still rejects this promotion; no opaque prepass or depth
replacement is supplied. Runtime diagnostics record effective feature states, with promotion Material IDs, queues and camera-pass indices.

`PreviewSharedViewport0Artifact.Create` is an experimental, separate derivative for one flat static-first-eye vertex/fragment camera pass.
It replays the complete original-SPI source/cohort verifier and regenerates each qualified vertex before the converter adds `SV_ViewportArrayIndex`; physical-eye render-target-layer routing remains intact.
Every original object, source obligation, selector, property and fragment program remains unchanged.
The immutable receipt identifies the exact source report/member/PathID, private Shader and complete selected program cohort.
`OriginalSharedViewport0PreviewPlan` adds those private objects to the normal controlled content lease.
Associate with `WithSharedViewport0` using exact owning getters and optional checked tint witnesses; only the adapter-owned Material receives the private Shader.

This route requires the existing direct static `DrawMesh` ownership and current-frame paired array camera.
Recording, upload and submission independently check full identical native eye viewports, target geometry/layers0/1, the exact current XR render-target identifier/descriptors and exact uploaded projections.
Attachment roles are qualified from recorded RenderGraph metadata and actual full-size array allocations, or the exact URP XR target wrappers.
Color/depth wrappers may share identity only when both formats and roles qualify.
Dynamic-resolution capability flags are retained; applicable hardware scaling and the actual RTHandle/viewport geometry must describe the full allocation at unit scale.
Global factors for unrelated unscaled targets do not block this route.
Submission rechecks the same allocations/descriptors, explicitly sets full viewport0 and disables scissor clipping.
The normal native depth/projection convention and vertex-stage RT-array-index capability remain required.
It supplies no external native-array provider or native plugin and grants no general runtime admission.
Unsupported original viewport semantics, object instancing, geometry/tessellation, capture or other private Shader compositions retain rejection.
Native rendering still requires target-runtime verification.

The controlled preview accepts a two-view Single Pass Instanced camera with distinct current native views and matching active two-slice `Texture2DArray` color/depth attachments.
For camera-capture inputs it also checks the actual full eye viewports and array slices 0/1, then packs current eye color into a side-by-side 2D texture.
When a selected shader consumes camera depth, the service samples the real matching non-MSAA camera-depth copy and packs XR slices into point-sampled `R32_SFloat`; unavailable or mismatched resources reject without a substitute.
Packed capture/depth copies reject scaled or partial layouts when actual dimensions, slices or viewport mapping fail validation; a dynamic-resolution capability flag alone does not reject a layout.

The controlled original-VS opaque-depth path retains the recorded camera-depth and main-light shadow-atlas formats.
During upload and submission, both borrowed allocations must still be created and retain those exact depth/stencil formats, dimensions, slices and sample counts.
The depth receipt also retains its recording renderer and requires the camera's full viewport through execution.
Resource shape alone cannot establish a live allocation or collector ownership; the existing camera, queue, renderer, Material, Light and retirement checks remain required.

A separate controlled static-mesh route can borrow current two-slice array depth without packing when `D3D11CameraDepthArrayContract.Validate` proves the original paired VS/PS sample, projected full-eye UV, physical eye layer, camera transforms and raw-depth linearization.
It requires a resolved, sampleable current-camera resource with matching dimensions, full eye viewports and slices 0/1; authored texture/property overrides reject.
It supplies no capture resource, particle/skinned draw service or default original-source admission.
FPFC rejects this route until a real single-slice array producer is qualified.
Managed proof and resource-shape checks have passed; native GPU delivery remains unverified.
The underlying projected-depth proof retains every source lane of a pure DP3 node, so unrelated RGB luminance arithmetic does not reject an otherwise qualified depth flow.
It changes no shader instructions; the separate DP2 opt-in and all coordinate, eye, view-Z and attenuation predicates remain enforced.

The projected-depth proof also retains component-wise SQRT, ROUND_NI, LT, IADD, ITOF and MOVC dependencies, including explicit ABS and typed integer negation, without evaluating or simplifying them.
Paired vector fields retain their exact one-to-four component masks and two 16-byte source elements; undeclared padding remains unreadable.
This includes float3 camera-position banks already serviced by the current per-eye view owner.
AND, ISHL and UTOF source operands and MOVC predicates require unmodified bits; IADD and ITOF retain typed integer negation.
No instruction, coordinate, array address, producer or native admission is changed.

Authored-UV camera-depth shaders use a separate resource proof when their original SPS vertex program has no view-Z matrix.
The reader preserves the existing UV arithmetic and proves the exact retained source/output hashes, source selectors, 2D-to-array resource and sampler binding, and physical eye reaching every depth sample.
This does not require or create the soft-particle attenuation formula.
The same current-camera depth owner, two-slice resource, Material override, frame and submission guards remain required.
The existing projected-depth proof is unchanged; this diagnostic does not recover historical source depth or provide a single-slice FPFC producer.

Capture shaders have a separate array-depth proof.
`D3D11CaptureDepthArrayContract` follows the physical eye from the exact vertex program through the linked flat fragment input to every ordinary depth sample.
Exact source-program indices, source/output DXBC hashes and stored selectors bind the proof to the converted report.
After refreshing the Material, the service binds the current resolved depth array.
When the compiled family declares `_CameraDepthTexture_TexelSize`, the service requires its exact Float32x4 layout and derives its value from that same resource before uploading the camera group.
An absent field is accepted only when every selected original and added VS/PS omits it, with exact program hashes and Shader identity; no field or uniform is appended.
`CaptureArrayDepthHasTexelSizeField` reports that immutable distinction.
Resource identity, dimensions, origin, frame and camera remain checked through submission.
A dormant consumer can register without uploading; zero upload and capture-bind counts do not qualify this delivery path.

The explicit legacy-particle diagnostic can use the same current array only after a separate compiled stage/link, typed input and stored/native Material-owner proof.
Its native particle submission retains the original geometry and simulation.
Private scheduling derivatives add a hidden typed depth property only under an exact receipt; existing source objects and programs are preserved.
Full Material refresh occurs under the source Shader before restoring the private Shader, so the private declaration retains its texture table.
Projection, allocation, viewport, UV origin, exact resource identity and current frame are checked through submission.
Exact GPU input words, individual depth attenuation and physical-headset behavior remain unverified.
A controlled static legacy-depth candidate still needs its own exact owner and unambiguous property-block inputs; it has no positive draw qualification.
Original-MONO depth producer requirements are not aliases for this service.

A single-view preview requires matching 2D attachments, reads view zero and duplicates it into the unused second shader entry.
Diagnostics distinguish `SingleViewControlledPreview` from a two-eye camera; a single-view `fpfc` run is no stereo witness.
Draw receipts do not prove GPU program selection or native buffer delivery.
Original-appearance comparison is outside this controlled-preview acceptance.
An unread metadata field is exempt from provider obligations only when exact selected compiled byte ranges prove that no executable reads it; relative or ambiguous reads retain the provider obligation.
Explicit diagnostic preview leaves authored absent UV0/UV1/UV2 channels to native mesh binding and reports them separately. It does not add streams or provide replacement coordinate values; native delivery still needs the render check.
Static mesh bindings use the owning `MeshRenderer.localToWorldMatrix` and `worldToLocalMatrix`, including the renderer's finite values for authored zero scale.
Both matrices are checked again before submission; no inverse is reconstructed for this route.
Other inverse-dependent routes, native particle layouts, and camera matrices retain their invertibility checks.

#### Retained programs and selected inputs

Native registration first accepts the exact stored pass layout.
If pass counts cannot identify the primary subshader, registration can instead use a unique ordered mapping of its complete active LightMode sequence to the exact source Shader.
The player may omit ordinary editor-only passes (`Meta`, or the matching scene selection/picking roles); zero omissions are also permitted when the complete sequence uniquely identifies the primary among all authored and appended subshaders.
Draws use the mapped native index; capture metadata retains its source-to-derivative indices.
Missing rendering passes, ambiguous mappings and an active fallback still reject.
The registered native layout and sequence-based selection are checked again before submission.

Exact original SPS reports with the supported 1088-byte `UnityStereoGlobals` layout can use the explicit diagnostic preview in single-view or validated two-eye SPI mode.
Current V/VP/camera arrays use the active native views.
The exact Float32 `unity_StereoMatrixP[2]` matrix array at byte0 uses each current RenderGraph GPU projection, including that target's flip and current jitter.
The exact Float32 `unity_StereoMatrixInvV[2]` matrix array at byte256 uses the inverse of each validated current RenderGraph view.
Both require the complete original 1088-byte layout and absent authored aliases, with no capture requirement; the separate 1056-byte converted material-camera bank retains its own address contract.
Authored aliases, other offsets/types/counts and unknown view fields reject; packed screen inputs use the matching current eye slices, with the single-view path duplicating its view into the unused second shader entry.
If the selected shader reads `_CameraDepthTexture`, both input and draw passes borrow the real matching current depth copy through declared RenderGraph dependencies.
XR depth slices are packed into a side-by-side point-sampled `R32_SFloat` texture.
Missing, mismatched or writable-attachment depth rejects without a substitute.
`LIGHTMAP_ON` textures remain unbound only when every declaring viewer program requires that inactive keyword; local or global activation rejects before drawing.
Original packed stereo resources, lighting and source providers remain unfulfilled.

`TryReadOriginalSpsNativeGlobalsFamily` can retain an unchanged original-SPS `$Globals` group when an authored Float/Range property feeds an Int32 shader field, or a live Float32 scalar/vector has no authored getter.
Optional discovery declines fully exposed inputs and generated texture transforms before trying the stricter reader.
An unexposed field retains native resolution; it receives no guessed value.
It verifies the complete original/converted declarations, exact report register and typed packing across every selectable non-instanced cohort, and a scalar/vector group without adapted eye or current-camera fields.
Resolution requires the exact stored/native Material association, including the checked tint witness when used.
Unity owns the entire refreshed material group; the adapter does not guess integer encoding or reconstruct its padding.
Property bits, selectors, ownership and absence of explicit constant-buffer overrides are checked before submission.
Camera buffers retain their independent qualification, and GPU payload delivery remains unverified.
Other native profiles and the positive-zero restriction for private Int32 reconstruction are unchanged.

The Original-2021 reader accepts report-bound SM4 and SM5 vertex/fragment pairs without upgrading either model.
Feature discovery compares actual parsed buffer declarations and stage selector domains.
When mutually exclusive `$Globals` extents cannot form one union, it validates each supported selected cohort independently; a conflict inside a selected cohort still rejects.
Procedural-instancing cohorts keep their original producer requirements, and default reading retains its existing rejection contract.
This selects stored programs and parameter associations; it does not create missing source providers.

A single authored `LightMode=Vertex` camera pass can use the Original-2021 family when its complete executable and input proofs qualify.
Core proves the original and added SM4 bloom coordinates from physical instance parity and the exact fragment sample.
The adapter compares every original/added record, source plan, buffer, selector and stage link.
It retains the stored programs and render state.
Zero eligible passes report their stored roles separately from ambiguous camera scheduling.

Resolve this profile through `ResolveOriginal2021Features` with the exact stored Material/Shader getter.
The existing `ICurrentBloomFogSource` supplies the same-camera/frame bloom texture, ratio, eye offsets and required fog scalars.
Stored values, exposed native inputs and source constant-buffer overrides reject.
The existing controlled MeshRenderer slot and property-block guards remain required.
The private draw supplies `unity_WorldTransformParams.w` from its exact owning matrix determinant, including parent and wrapper scale.
Source and added code must prove that xyz and padding are unread.
Singular or nonfinite matrices, owner changes, and buffer or selector drift reject before submission.
The owned bloom texture binding has a separate witness after the single current-publication setter and exact native readback.
A failed immediate readback retains the original error prefix and appends expected/observed native object identities, Material/Shader property state and camera/frame/publication context.
Those failure-only observations do not supply a texture or establish native setter semantics.
Later refreshes validate that copy, Shader and texture before copying source properties.
Submission also requires the same camera, frame and publication.
Source/tint-original presence and other unexposed copy inputs still reject.
This profile grants no native-static, skinned, particle, capture or equivalent-variant route.
Native producer publication, buffer delivery and both-eye rendering require target-player qualification.

For an explicitly selected `PreviewVertexBloomPropertyReceipt`, the same qualified Vertex profile can use a private Shader with one hidden Texture2D bloom property.
`PreviewVertexBloomPropertyArtifact.Create` requires the exact converted source, original report instances and every stored Material's absence proof.
It preserves all existing objects and adds only a private Shader; reversing its property and private names must recover the complete source Shader.
`OriginalVertexBloomPropertyPreviewPlan` retains that addition through the existing typed graph loader.
`WithVertexBloomProperty` binds the receipt to the original Material/Shader, the added Shader and their exact owning-member getters.
Keep those borrowed objects, getters and archives alive through deferred registration release.
Unassociated callers keep the existing Material setter route.
Other private derivatives on the same selected Shader remain unsupported.

The controlled copy alone uses the private Shader.
Each refresh checks the previous binding, copies source properties while the source Shader is assigned, and restores the exact private Shader in `finally`.
Source queue, pass state, selectors, constant-buffer ownership and property-block guards remain in force.
The empty serialized property default supplies no input: a non-null initial native texture rejects, and no draw is submitted until the existing setter retains the exact current-camera borrowed RT.
Setter/readback, native owner or lifetime failures remain failures.
This property-only adaptation creates no texture, changes no game global and grants no production admission; actual target-player declaration, binding and both-eye delivery still require qualification.

A typed ordinary camera family can retain an undeclared named Texture2D and its declared Float32vec4 `_ST` input through the existing current-global service.
The complete original/added program and record proof, exact resource/field pair and every stored Material's saved-input absence are required.
Native owners, Shader properties, source/tint/copy constant-buffer bindings, the controlled static slot and property blocks remain guarded.
The texture may remain natively absent; this does not select ShaderLab default pixels or derive transform values.
Current texture identity and vector words are checked again before submission.
Captures, camera depth and bloom keep their separate producer contracts.
Original passes, shadow requirements and dependencies remain intact; target-player ownership and stereo delivery still need qualification.

Report-bound original `2021.3.16f1` SPI layouts have a separate explicit diagnostic route.
It preserves their 1088-byte `UnityStereoGlobals` addresses and reads current V/VP/camera values at bytes 128/384/1024 for the active single view or each validated native eye.
Only proved inactive `INSTANCING_ON` banks remain unbound; other native fields and resources still reject.
Assigned textures retain their authored resources.
A null native Material texture slot retains Unity’s declared Shader default when the serialized property type and dimension agree with the compiled input and current native Shader getters.
For 2D defaults, `white`, `black`, `gray`, `bump` and `red` retain their documented meanings; empty or unrecognized names use Unity’s gray fallback.
The stored and native defaults must have the same effective meaning.
Other supported texture dimensions retain an exact matching native default token.
See [Unity’s ShaderLab default rules](https://docs.unity3d.com/6000.3/Documentation/Manual/SL-Properties.html).
The adapter keeps the live null source/copy binding so Unity supplies its own default resource and dimensions.
A stored-null owner proof is not a prerequisite: another Material’s texture assignment cannot prevent this Material from using its native Shader default.
Stored owner/null metadata is still reported when available.
Serialized texture references are unchanged; unresolved authored references can still produce asset diagnostics.
Type/dimension/default disagreement, effective property-block and native resource-lifetime checks remain guarded.
Native default pixels and GPU delivery require separate evidence.

`TryReadOriginal2021MaterialFeatureFamily` handles player-format reports whose default layout union requires actually read conditional lighting inputs.
It resolves the current Material/global keyword cohort before combining layouts, while retaining the complete validated original/converted program associations and depth proofs.
Stored alternatives remain intact.
Native keyword scopes and selected stage links must agree; active instancing and vertex-light execution remain unsupported.
Resolution uses the selected exact stored/native Material owner, including an existing checked tint witness.
Selection is rechecked independently of input providers, so this family cannot gain generic global values or textures merely by selecting a cohort.
Already supported default viewers retain their existing path.

The existing default and feature readers can also inspect the recognized stage-scoped player storage shapes.
A runtime-stage shape without pass compiler-platform metadata additionally requires exactly one root compiler platform, D3D11; no missing pass field is synthesized.
This eligibility uses the complete embedded schema, not an Editor version range.
It requires complete typed original-source descriptors and no nonempty `RenderPipeline` subshader tag.
The same full reader then validates every original/added program and parameter association, preserved header, common/variant layout, binding, selector and compiled source proof before returning a contract.
An explicit unobserved instance-carrier descriptor additionally requires the existing paired executable proof against every actual same-pass fragment in its complete model/bucket/selector cohort, after all parameter metadata and mutual source links are validated.
The regenerated result must match the added vertex bytes exactly; partial peers or conflicting derivative descriptors reject.
Ordinary and static-first-eye reproduction remain separate.
The older pass-scoped shape keeps its verified `2021.3.16f1` restriction.
Original SPI records may share program/parameter indices across passes or repeat within one owner.
The reader authenticates the complete ordered source/addition/descriptor occurrence sequence separately for each subshader, pass, stage and tier bucket; every addition must retain its source record metadata, parameter association and exact compiled proof.
Missing, extra, reordered or conflicting occurrences reject; aliases are neither deduplicated nor selected by a first match.
Original SPS alternatives remain preserved and unscheduled; capture and native-trail APIs keep their separate source restrictions.
This exploratory metadata compatibility supplies no new input provider, native owner or rendering admission.
Target-player selection, source inputs and both-eye delivery still require native qualification.

Selected Original-2021 inputs and the explicit four-stage tessellation family can use real current-scene SH illumination on a registered MeshRenderer.
`Off` uses `RenderSettings.ambientProbe`; classic `BlendProbes` always samples the renderer's probe anchor or bounds through `LightProbes.GetInterpolatedProbe`, including Unity's native fallback when no probes exist.
An empty active-scene `LightmapSettings.lightProbes` getter does not rule out usable probes from another loaded scene.
The installed SRP `SHCoefficients` helper packs the seven standard Float32x4 coefficients at their preserved source addresses.
Material slot, renderer, camera, frame, probe set, sample ownership and consumed coefficient words are checked before submission.
Custom-provided probes, proxy volumes, adaptive probe volumes, property-block overrides and other renderer kinds need separate providers.
This does not reconstruct historical lighting or prove GPU payload delivery.

#### Capture scheduling and native inputs

Ordinary contracts submit one converted viewer pass per material. Explicit material and capture families retain their ordered camera passes; shadow, dependency and other unscheduled pass requirements stay unfulfilled.
Within a capture or private native-role phase, adjacent ordinary draws share one ordered render callback.
Each capture-bearing draw and private native role remains isolated, and ordinary native particles keep their final batch.
Capture copy timing, per-draw inputs and submission checks stay unchanged; each actual callback retains complete runtime authorization.
This grouping does not cache live validation across callbacks.
`ReadCameraCapture` reads one capture/draw pair.
`ReadCameraCapturePasses` and `ReadCameraCaptureFamily` support one to eight complete alternating programless captures and ordinary camera passes.
Authored fallback declarations and other subshaders remain preserved without scheduling.
A single initial capture can also precede one non-instanced camera continuation and other ordinary noncamera passes.
Original-source families retain the unique-continuation requirement.
Converted initial-capture families may qualify up to eight ordered ordinary continuations, each with its complete stage and feature proof; other passes and fallback remain preserved without scheduling.
Families validate stored feature cohorts and resolve the actual Material selectors before registration; procedural and active-instanced variants remain unavailable.
Cohort limits bound actual stored combinations, selector storage and comparison work, allowing sparse domains with more than16 feature names without discarding selectors.

An unnamed initial capture may have a consumer in only some feature cohorts.
The reader revalidates the complete bounded stored domain and requires an exact ordinary capture consumer somewhere in that family.
It then retains only the selected cohort's input contract.
The capture operation and its renderer/slot order remain required even when that selected cohort does not sample it.
Resolution runs at registration; an effective selector or source-instancing change rejects the existing registration and requires resolution again.
Frame callbacks retain the existing owner, selector and capture-resource checks without repeating archive reads.

An ordinary `LightMode=ALWAYS` continuation is eligible only through an audited capture plan, its exact explicitly selected source pass, and one matching `PassRouting` requirement for that subshader/pass/mode.
The service submits the mapped derivative pass explicitly.
The default reader can also select a sole ordinary primary `Always` pass after one matching source `PassRouting` requirement, complete original/added structural occurrences and byte-exact regeneration of all V/F records, envelopes and programs.
Capture, UsePass, extra stages and multipass schedules gain no admission.
Existing typed inputs, exact native Material/Shader owners, active-primary selection and fallback restrictions still apply.
No pass tags, state, programs or source values are changed to make either route eligible.

For a pool whose native renderer has children of its own, `RegisterPrewarmedRendererCapture` registers the exact inactive `MeshRenderer` or `SkinnedMeshRenderer` without registering its descendants.
Call it once during pool setup, after camera handoff, with the resolved pass families for the renderer's complete final Material array.
A partial array or a registration without an actual draw rejects before publication.
The consumed-property guard still reads the real renderer's property blocks.
Do not copy or clear those blocks to bypass a rejection.
Keep the renderer, mesh, Materials and source bundle alive until ordered retirement finishes.
This is a controlled transparent named-capture route using URP's opaque image.
It does not implement per-object GrabPass timing or the contributions of earlier host transparents.
The existing `RegisterPrewarmedCapture` still requires a single-renderer subtree.

A flat original-SPI report can also use the controlled capture service when it proves one named programless initial capture and one non-instanced camera continuation.
The reader verifies every added program against its preserved original record, native bindings and typed source links.
The derivative removes only the audited capture record, maps the ordinary pass to its native index and preserves all other objects, programs and fallback data.
Named first-use capture lifetime stays within the controlled camera sequence, including captures with no local sampler.
These plans explicitly require a single-view FPFC camera; original pixels, source viewports and host-global capture publication remain unfulfilled.

An original two-eye array capture has a separate source proof, `D3D11OriginalCaptureArrayContract`.
It follows the actual vertex layer and flat integer carrier to every ordinary array sample without changing XY arithmetic or treating physical eye indices as logical object instances.
The vertex program stays straight-line; fragment IF/ELSE paths and unconditional early returns qualify only after each path's samples and outputs pass independently.
Loops and switches remain unsupported.
Its unnamed capture remains per renderer/slot.
The consumer requires matching full-view resolved array allocations, identical format/origin and physical slice0-to0/1-to1 copies; single-view and incompatible layouts reject.
This route does not turn the existing two-dimensional producer into an array alias.

`PreviewCameraCaptureArtifact.Create` accepts the existing UnityFS6 and UnityFS7 writer conventions and makes an owned preview derivative by removing only audited programless capture records.
Its default overload leaves all property metadata unchanged.
The explicit `exposeNativeMaterialInputs` overload also appends absent, typed texture properties needed for native Material bindings.
Every addition requires the original compiled dimension, absence from the original property table and every matching stored local Material owner, and no immutable texture override.
Existing property records, ordinary passes, program payloads, other objects, materials and geometry remain unchanged.
`AppendedMaterialInputs` reports each addition and its source pass.
Dependency graphs thread the same opt-in through `OriginalCameraCapturePreviewPlan`; the complete-consumer contract of `OriginalSharedDependencyPreviewPlan` is unchanged.
The native GrabPass scanner still inspects every delivered artifact.

The service uses real current camera color inside the controlled opaque/transparent draw order.
Named captures run at first use per camera frame for each matching source name and consumed texture dimension; horizontal Texture2D and full-eye Texture2DArray consumers with the same name use distinct targets.
Compatible named consumers retain their first-use sharing across registrations and camera phases.
Unnamed captures run per original renderer, material slot and capture record.
It requests an intermediate 2D target and copies/resolves through declared RenderGraph dependencies with explicit UV-origin handling.
Two-eye SPI validates both actual eye viewports and slices 0/1, then packs them side by side.
Dynamic or partial layouts require matching attachment extents, slices and copy orientation.
Ordinary transient handles live only in the camera frame.
Native role lists use separately owned persistent texture identities imported into each frame graph, bound before list creation and retained until all private Material users release.
The graph updates their contents in the declared capture/depth order; target allocation changes require retirement and re-registration.

Complete static and skinned material arrays can use this service, including independently validated native companion slots.
Static meshes receive draw-only property blocks.
Native skinned draws retain their original meshes, bones, weights and renderer blocks; each capture slot/pass owns a separate Material copy that retains its resource bindings through queued execution.
The exact consumed native object-matrix prefix may use 160 bytes, or the same proved addresses in a 176-byte bank.
Ordinary176 requires a cached certificate for the exact selected original/added programs, with unique buffer bindings and fixed reads confined to the supplied field lanes; padding and dynamic addressing reject.
Capture176 retains its existing separate proof.
Other private numeric inputs use authored Material values or current native globals only with stored-absence proof tied to the exact native local Material owner through an owning-object getter.
External or unresolved owners cannot borrow another Material’s absence proof.
Missing global resources remain recorded as native absence; no historical lighting or probe data is invented.
Current depth must be the actual frame-owned resource.
Source assets, source Materials and global textures are not changed.

For consumer note tinting, `PreviewMaterialColorCopy.Create` returns an owned copy and a witness for its exact original Material.
Pass the witness to the capture family’s `Resolve` overload with the same owning-object getter.
Only `_Color` may differ; relevant values and selectors are rechecked until release.
The requested tint is passed unchanged to one native `SetColor`.
For a uniquely declared Color/Vector `_Color`, its immediate `GetColor` result becomes the immutable applied-state witness; later reads must match that result bit for bit.
Other native property types retain the requested-value comparison.
This preserves native setter/readback representation without an epsilon or changing the consumer tint.
A same-Shader Material cannot establish this provenance, and the consumer owns the copy’s destruction after registration release.

A declared `unity_NHxRoughness` capture input can borrow the unique existing engine-generated `UnityNHxRoughness` Texture2D observed in this player: 256×64, one mip, R16_UNorm/R16, Bilinear, Clamp, native hideFlags125.
Its identity and native properties are checked through submission; a valid original authored override is retained.
Missing, ambiguous or incompatible resources reject.
Synthetic private texture properties reject non-null source Material assignments and incompatible native property types/dimensions.
Capture counters, dimensions/origins, resource IDs and appended-property audits report CPU scheduling and binding checks; they do not establish GPU program selection, historical BIRP pixels, original providers, fallback execution or host-transparent interleave.
Hardware VR rendering requires its own check.

#### Native constant buffers and selectors

`ReadNativeFloatGlobalsDiagnostic` retains the complete native `$Globals` group for an FPFC static material with reported unexposed Float32 values.
It checks non-overlapping scalar/vector fields, exact report associations, stored local owners, absent overrides and unchanged native property types.
Unity resolves the current material/global values; the preview supplies no replacement buffer or guessed default.
Arrays, matrices, integer groups and instanced/particle/skinned ownership remain unsupported by this route.
Original producers and GPU delivery remain unqualified.

`ReadNativeMaterialGlobalsFamily` resolves compatible vertex/fragment keyword cohorts and derives the native material layout from typed metadata.
Eligibility uses the reported `$Globals` descriptor rather than its diagnostic category.
Each ordinary camera pass retains its own layout and complete selector cohorts, in authored pass order; the family guards their combined keyword domain without enabling missing variants.
It accepts non-overlapping Float32 scalars/vectors and report-proved Int32/Bool32 scalars at their declared offsets.
The complete native `$Globals` buffer stays on the refreshed owned Material; field order, padding and total buffer size do not select a shader family.
Stored local owners, absent unexposed overrides and native property types remain checked.
Arrays, matrices, particles, skinned rendering and XR require their existing separate services.
The float-only reader remains available with its original contract.

`ReadGraphNativeMaterialGlobalsFamily` separately qualifies scalar/vector groups whose exact Material owners are in other retained graph members.
Both artifact hashes, the report object, every incoming stored Material and its typed Shader PPtr ordinal must agree.
All owners must lack saved overrides for reconstructed inputs, and the Shader's immutable texture table must remain empty.
Resolve with `ResolveGraphNativeMaterialGlobals`, the exact prefab-derived Material member/PathID, and the complete graph getter.
The selected native Material and Shader getters, checked tint witness, feature state and unoverridden native group are revalidated until release.
No values are copied into private buffers.
The local reader and external-array/provider contracts retain their existing restrictions; this ownership proof alone grants no rendering admission.

`TryReadOriginalSpiScalarNativeGlobalsFamily` separately retains the complete native scalar/vector `$Globals` group when an unchanged genuine-SPI camera program consumes an Int32 control declared as a Float or Range property.
It requires append-point source indices and original/output DXBC hashes for every stage, complete source/added records, native bindings, typed layouts, physical-eye proofs and the complete selector-derived linked interfaces.
One ordinary camera pass is selected; every retained ForwardAdd pass requires its own complete source/added stage coverage and remains unscheduled.
Resolve with `ResolveOriginalSpiScalarNativeGlobals`, the exact local Material PathID and its owning getter.
The existing native TypedGlobals delivery keeps the whole group on the refreshed owned Material, without integer casts, private buffer uploads or a positive-zero assumption.
Unexposed Float32 scalars/vectors retain current native Material/global resolution; no value, default or historical producer is inferred.
This route supplies no current fog/bloom texture, eye-offset publication or named-global camera service.
Controlled static renderer ownership, property types, selectors, tint witnesses, constant-buffer overrides and renderer property-block restrictions remain checked.
The original Float32/array SPI reader and default reader are unchanged; original producer values, complete group bits/padding and native GPU delivery remain unqualified.

A complete authored native Material group needs no external-value descriptor when every field belongs to an exact Shader property or its generated texture transform.
Scalar Int32 fields backed by Range properties retain their original native storage; the preview does not convert or upload those values.
Unexposed fields and arrays still need their exact typed report and runtime owner.

`TryResolveNativeStoredMaterialFields` composes the existing complete native `$Globals` family with an exact saved scalar/vector field omitted from Shader Properties.
Supply the current family pass set, its exact serialized/native Material owner getter, and any checked tint-copy witness.
The API verifies source-to-derivative capture pass lineage and the saved bank's type and unique ownership; it reads no saved numeric value into a replacement property.
Reapply the owning native SubShader identity receipt to the returned pass set before registration.
Missing saved fields keep the existing global-absence guard.

`HasNativeAuthoredMaterialGroupReport` is eligibility metadata only.
`ReadNativeAuthoredMaterialGroupsFamily` then proves complete original/added program indices and DXBC hashes, selectors, unchanged buffer declarations/bindings, and exposed float scalar/vector properties or their existing texture transforms.
It retains qualifying complete buffers under their original names.
Resolve with the exact owner getter or checked tint-copy/getter overload; other camera, texture, global and private-buffer providers keep their existing checks.
No buffer is renamed or reconstructed.
A material-only `MonoToSpi` family with zero named groups is admitted only when every variant is the proved static-matrix vertex pair or an unchanged material-only fragment and every retained buffer is engine-owned (`UnityPerDraw` or diagnostic). An empty group list alone is not native-authored authority.

Use `ReadNativeAuthoredMaterialFeatureFamily` for a single-pass family whose complete typed feature catalog includes depth and no-depth cohorts.
It retains each authored Material buffer and the original object prefix.
At least one no-depth cohort must qualify; resolving a selected depth cohort still rejects.
Resolution observes the effective Material and global keywords and guards them until release.
This explicit reader does not change the strict reader or provide a missing depth resource.

`TryReadCurrentSpiMonoDepthFeatureFamily` is a separate route for generated SPI programs with complete original MONO program provenance and proved current camera/depth inputs.
It checks every stored feature cohort and requires exact serialized/native Material ownership.
Resolve with the owning-object getter; current camera fields cannot replace exposed or saved authored inputs.
Array depth still requires the actual camera, physical eye, frame, projection/Z convention, viewport, resolve and submission lifetime.
Active array-depth selection rejects in FPFC.
A valid unsupported profile returns false so the consumer can retain its previous route; malformed or conflicting provenance fails.
Original runtime requirements and default readers remain unchanged.

For a qualified None-mode trail, pass its resolved set to `WithCurrentSpiMonoDepthNativeScheduling`.
Scheduling planning proves the complete source feature catalog; submission retains the actual selected cohort and its exact source/private Shader receipt.
An unused hidden depth declaration may remain in a soft-particle-off cohort.
It does not supply a depth resource or authorize a different selection.
Missing or changed receipt provenance rejects.

When registering these selected Material pass sets, omit a Shader-wide default only after proving that every current renderer Material using that Shader, including inactive slots, has its exact selected pass set with the same captured Shader/report identity.
Keep any still-needed default; incompatible overlapping routes remain unsupported.
The preview performs this complete coverage check immediately before registration.
It does not relax the runtime coexistence guard.

The direct native group routes require complete controlled static renderer ownership.
Each exact original non-null Material slot retains its source owner and selects its original submesh.
Slots beyond the submesh count repeat the unchanged last submesh with their own Material only while the renderer has no property blocks; selection, registration and each runtime validation reject an added block.
One-to-one slots retain their existing whole/per-slot block precedence checks.
Source flags, Material/Shader getters, complete original arrays, mesh identity, submesh count and explicit constant-buffer overrides remain guarded.
No missing value is read or supplied.
Actual native group words and target delivery require separate runtime evidence.

A fully controlled static renderer with a single native camera pass can have fewer assigned Materials than submeshes.
Draw only the assigned slots in order.
Never fill the unassigned submeshes by repeating a Material.
This requires an unchanged mesh and slot array, an exact native mesh receipt and ownership of every assigned slot.

A selected typed `$Globals` group can combine one original native descriptor with additional authored fields declared by the paired stage.
The descriptor must describe every external input with the exact type, layout and ownership.
The paired stage can add proven Material properties such as the transform of an authored texture.
A single-pass typed owner can use the existing native skinned slot path when the original object matrices, complete slot array, source Material and copy are verified.

Typed stage declarations may use different extents of one constant buffer when all shared fields have identical types and addresses and the merged field ranges do not overlap. The binding uses the maximum declared extent. Deferred instance banks and conflicting fields still reject.

The material-family readers share keyword pairing. Selectors declared by both stages must agree; selectors declared by only one stage remain independent. Every selected original-source pair retains its compiled link checks, and unavailable combinations reject before registration.


#### Complete renderer arrays and native ownership

Authored alternate subshaders and appended native fallbacks remain preserved without scheduling. Registration must identify the primary unambiguously using the pass-layout checks described above; active alternate selection still rejects.
Fully serviced MeshRenderers temporarily use `forceRenderingOff` for stock-draw suppression.
Mixed single-submesh opaque renderers retain their unchanged material objects on the stock renderer.
Mixed transparent/multiple-submesh MeshRenderers and unsupported renderer profiles reject before applying state.
MeshRenderer holders without a stored mesh remain untouched and are reported as unserviced; no trail geometry or missing script behavior is invented.
In a prepared shared-current root, a suppression-only meshless static source may have either no `MeshFilter` component or exactly its original `MeshFilter` whose `sharedMesh` is null.
Registration owns `forceRenderingOff` suppression and validates the exact renderer, component membership, Material/Shader identity and null mesh before culling; it supplies no mesh, draw or shader input.
A later non-null `sharedMesh`, changed `MeshFilter` or added geometry rejects while suppression stays owned and requires re-registration.
Original meshes with zero vertices and zero indices also remain untouched and are reported separately. A later mesh replacement or added geometry requires re-registration before the preview can qualify its vertex channels.
Absent Color uses the original mesh's native binding, following Unity's source-era white-default contract; no stream is added.
Diagnostics identify those draws and leave target color delivery unproven. Other consumed vertex channels remain required.
With `enableDiagnosticNativeInputs: true`, originally absent TexCoord1 or TexCoord2 may also remain absent during mesh submission.
This explicit diagnostic delegates binding to Unity without supplying a value or modifying the mesh or shader metadata;
it does not establish a native default or original appearance equivalence. The default owner still rejects that missing channel.
`MissingTexCoord1NativeBindings` and `MissingTexCoord2NativeBindings` identify each affected draw and keep native channel delivery unverified.
`Register(..., enableNativeParticleViewer: true)` additionally accepts the bounded native billboard emitter profile:
view alignment, default sorting, one fully converted body slot with trails disabled or exactly two fully converted body/trail slots with trails enabled, and no consumed property-block overrides, batching, LOD groups, custom sorting, lightmaps, shadows or probes.
Trails retain their authored enabled or disabled state, which must remain unchanged while registered. A disabled trail module produces only native body geometry; the preview does not enable it.
Clear `NativeParticleRenderingLayerMask` from the caller-owned clone before registration; the owner rejects collisions with other scene renderers whose shader passes match the particle RendererList's exact LightMode tags and GameObject-layer filter.
Inactive renderers are included.
Isolated untagged lists recheck the reservation before recording and submission, without changing unowned renderers.
The existing ForwardBase list retains its unrestricted GameObject-layer filter, once-per-frame/generation reservation check, and no temporary GameObject layer requirement.
Each material must retain only ForwardBase/ForwardAdd passes, expose the exact 176-byte matrix-only `UnityPerDraw` layout at bytes 0/64,
and consume channels present in the native body/trail vertex streams. Other particle profiles still reject.
Renderer and both material-slot property blocks remain attached and untouched.
Read-only scratch copies reject overrides of metadata-derived consumed fields, textures, constant buffers and named render-state properties, including `_AlphaMode`, `_SRC` and `_DST` when declared.
A nonempty per-material block replaces the whole renderer block; an empty per-slot copy conservatively checks the renderer block because Unity exposes no per-slot presence query.
Unrelated block entries remain native; diagnostics record block presence, checked block sources and any matched guarded input.
A ForwardBase RendererList retains native simulation, generated body/trail geometry, culling, sorting and per-draw matrices without assuming subset indices or baking geometry.
It temporarily assigns the private material copies and rendering-layer bit, leaves `forceRenderingOff` unchanged, and restores each still-owned slot on disposal while preserving foreign replacements.
ForwardAdd remains preserved and explicitly unserviced; this opt-in does not complete lighting/pass requirements or claim particle appearance parity.

`RegisterWithNativeSkinnedSlots` explicitly permits complete SkinnedMeshRenderers with converted viewer contracts
and exact service-free converted companion reports. Companions must have preexisting SPI vertex conversions,
no runtime requirements or buffer plans, and one supported unmarked stock URP pass.
The owner suppresses stock draws once and submits each original material slot and submesh with native `DrawRenderer`.
Original material arrays, shared meshes, skin weights, bones and blend shapes remain resident; no geometry is baked.
Property blocks, batching, LOD/sorting groups, lightmaps, custom sorting and material instancing remain unsupported.
The normal overloads still reject skinned geometry. `NativeSkinnedSlots` records exact slot associations and queued
submissions; those receipts alone do not verify native deformation or GPU delivery while stock rendering is suppressed.

The registration overloads with `enableDiagnosticNativeSkinnedPerDraw` add a separate engine-owned skinned prefix.
Use `CanUseNativeSkinnedPerDraw` to inspect the exact contract before opting in. Existing overloads retain their private matrix bindings.
This diagnostic accepts only `UnityPerDraw` with 160 bytes and Float32 fields at proved native addresses.
`unity_ObjectToWorld` occupies bytes 0–63. Optional `unity_WorldToObject` occupies bytes 64–127.
Optional `unity_WorldTransformParams` occupies bytes 144–159. Arrays, other fields and matrix aliases in other buffers reject.
Native `DrawRenderer` supplies this group. The adapter does not create or bind a private replacement for it.
All other camera and material buffers keep their existing owners. Static meshes and the 176-byte particle profile stay unchanged.
Original meshes, skin weights, bones, blend shapes and material slots remain attached. No root-frame matrix or posed geometry is reconstructed.
`NativeSkinnedPerDrawDiagnostic` identifies this route. Actual engine matrices remain unobserved until target-player validation.
The field addresses match the pinned [URP UnityInput.hlsl](https://github.com/Unity-Technologies/Graphics/blob/6000.3/staging/Packages/com.unity.render-pipelines.universal/ShaderLibrary/UnityInput.hlsl).
This source layout does not prove engine buffer delivery, rendering or production admission.


`RegisterWithNativeCompanionSlots` also permits exact service-free native companions beside controlled viewer slots on complete MeshRenderers.
Every original non-null slot must have a viewer contract or qualifying native report, with enough slots for all submeshes and no material instancing.
Static slots use the original mesh, current finite invertible matrix and original native companion material through `DrawMesh`; the complete source material array remains attached and stock draws are suppressed once.
The renderer guards and refresh checks reject batching, LOD/sorting groups, lightmaps, additional streams, custom sorting and changed native Shader/instancing identity. Property blocks use the controlled static-input rules below; native companions cannot borrow an input provider from a converted slot.
`NativeStaticCompanionSlots` records the original slots, submeshes and input routes. Native delivery still requires the target-player check.
This new explicit API retains the existing skinned route; default `Register` and `RegisterWithNativeSkinnedSlots` do not permit static native companions.

Controlled static MeshRenderer slots can read exact declared Float/Range scalars and Vector/Color float4 values from a nonempty per-slot property block into their own typed input buffers.
The native blocks remain attached and untouched.
Values and slot ownership are rechecked before submission.
Arrays with multiple elements, coercions, consumed render-state overrides and explicit constant buffers remain unsupported.
A scalar setter and a one-element array setter have identical native readback; this route accepts only a single payload matching the typed getter words.
Color input uses the stored vector words to avoid a second color-space conversion.

Unity exposes the same empty readback for an absent per-slot block and an explicitly empty one, although their rendering precedence differs.
A consumed whole-renderer override therefore remains rejected when slot presence is ambiguous.
Unrelated block entries are allowed only when all consumed inputs are absent.

The static-companion route can defer a nonempty MeshRenderer whose sole slot failure is an original null Material, beneath an inactive descendant of an active registration root.
Root or outside staging inactivity does not qualify.
Supported dormant renderers keep their existing route.
The registration owns the deferred renderer and suppresses its stock draws without changing slots, submeshes, geometry or native Animators.
It checks the original mesh, material and Shader identities, ancestry and suppression before controlled submission.
Activating that subtree requires unregistering and re-registering; active null slots remain unsupported and stay suppressed while owned.
Disposal restores the original `forceRenderingOff` value.
`DeferredInactiveNullRenderers` reports the renderer kind, root and inactive descendants observed at registration.
This proves current owned inactivity, without proving its source-authored origin or rendering support for the dormant subtree.

For an original Material whose serialized `m_Shader` is exactly `(0,0)`, the explicit `PreviewDormantSourceNullShaderHandoff` can instead own its complete dormant MeshRenderer or ParticleSystemRenderer.
The caller must establish the serialized pointer, exact original Material and opaque native Shader identities, and authored disabled-renderer or inactive-descendant state.
Staging inactivity, a Shader name or a missing conversion report does not establish this proof.
`Create` requires an active complete clone and changes no state.
Pass the same handoff to `LegacyShaderRuntime.RegisterPreviewMappedWithDormantSourceNullShaders` and `PreviewMonoShaderRuntime.RegisterWithDormantSourceNullShaders`, then call `RequireRegistration` before exposing the clone.
Retain the borrowed root, Materials, Shaders and geometry until both registrations are released; use these APIs on the creating Unity main thread outside rendering.

These overloads exclude only the exact complete dormant renderer owners from pass selection and own their `forceRenderingOff` suppression.
They associate no conversion report with the opaque Shader and supply no draw or runtime inputs for it.
Other renderers sharing a converted Shader keep their normal requirements.
Activation or changes to the pinned ownership, slots, Shader profile, geometry or particle profile latch a rejection while suppression remains owned.
Restoring the old state does not resume that registration; dispose and register a fresh supported clone.
Disposal restores suppression only while still owned.
Ordinary registration overloads and active missing-Shader cases retain their strict behavior.
`DeferredInactiveNullRenderers` identifies these entries as `DormantSourceNullShader` and reports the pinned identities and any latched rejection.

`PreviewNativeNoGeometryParticleHandoff` partitions exact source-certified None-mode, disabled-trails renderers whose native activation retained one original body slot.
Create it with the loader's exact clone/source getters and current activation-certificate checks, then use the explicit `RegisterPreviewMappedWithNoGeometryParticles` overload.
Complete `RequireRegistration` against the actual controlled registration before exposing the clone.
It supplies no draw or input and changes no Material, source array, module or simulation state.
Drawable consumers sharing the same Material or Shader keep their legacy marker-copy route.
Ordinary legacy/mapped overloads remain unchanged.
Retain source and clone objects until both registrations release; existing runtime before-Cull guards still reject geometry, slot, Shader, capability or ancestry drift.

`PreviewNativeLegacyTrailHandoff` handles complete None-mode emitters whose active trail already uses a supported, service-free native narrow Shader.
Establish the exact source Shader/report associations, call `Create` with the selected emitters, pass the handoff to `RegisterWithNativeLegacyTrails`, then call `RequireRegistration`.
Retain the borrowed root and source objects until the registration is disposed.
The runtime excludes dormant body0 only on those emitters; it retains both source Materials, native trail drawing, streams, modules and instancing settings.
Other renderers sharing the body Shader keep their normal requirements.
Use these APIs on the creating Unity main thread outside rendering, after attaching the target camera.

The handoff validates its exact ownership and source profile before native culling.
Drift latches a registration error and suppresses the affected emitter; restoring the old profile does not resume drawing.
Disposal restores only suppression still owned by the registration.
This ownership route supplies no capture-trail inputs.
`GetDiagnostics` reports identities, validation counts and failures; counts alone do not prove GPU delivery.

#### Particle trails and native renderer input inheritance

`RegisterWithNativeParticleTrails` separately opts into exploratory capture-trail delivery with `enableNativeCaptureTrails: true`, diagnostic native inputs and native particle delivery enabled.
It borrows the complete active clone and exact original Material pass profiles until release.
Structurally supported None-mode emitters retain their complete body0/trail1 Material array, source shaders, native simulation, modules, stream lists and instancing settings.
Each capture pass owns a private Material and submits the original generated trail submesh1 through `DrawRenderer` in the existing controlled capture order.
The same pre-cull ownership checks latch rejection on drift; unregister before releasing borrowed source objects.
Existing registration overloads retain their previous behavior.

For this explicit capture-trail route only, the adapter may omit a missing stream requirement when every selected compiled vertex/fragment link proves that the input reaches only fragment-unused varying components.
The analysis tracks component reads, writes and semantic packing; rasterizer outputs remain observable.
Unsupported instructions, ambiguous addressing or incomplete links provide no exemption.
Original declared channels and executable programs remain intact, and no input values or streams are invented.
Live tangent or other consumed inputs still require their own producer; custom sorting remains unsupported.

`RegisterWithGeneratedTrailLighting` is a separate opt-in adaptation for capture trails that consume a tangent missing from their original stream list.
The adapter snapshots the original native trails for the attached camera into an owned mesh.
It retains the generated positions, triangles, UVs and colors, derives normals from the triangles when native lighting generation is disabled, and derives tangents from the geometry, normals and UV0.
Empty snapshots draw nothing; incompatible topology, missing UV0 or non-finite generated lighting data reject.
This reconstructs a lighting basis for the current surface, rather than recovering an author's missing tangent data.
The camera-facing snapshot is shared by the current SPI eyes; native per-eye expansion and original lighting parity remain unqualified.

This route leaves the source emitter, simulation, modules, streams, Material arrays and GPU settings unchanged.
It owns and releases its snapshot meshes with the registration.
It also permits and pins the original renderer sorting order; controlled draws sort by sorting-layer value, order, material queue and distance, with stable renderer/slot/pass ties.
Sorting groups, renderer priority and unsupported particle sort modes retain their guards.
Existing registration APIs do not enable generated trail lighting.

For a service-free static companion slot, `ServiceFreeStaticShaderProof.Read` snapshots the converted archive and replays the complete narrow Shader conversion.
Every original and added program, selector and parameter record must reproduce the exact supplied Shader; original object-instancing selectors, flags, resources or instance inputs reject.
Bind this proof with `PreviewNativeStaticCompanionProfile.Bind` through the exact loaded member/Shader getter, then use `RegisterWithVerifiedNativeCompanionSlots`.
Keep the content lease, getter, report, Shader and Materials alive through release.
The registration retains and rechecks the original Material capability flag and Shader identity before queued draws.
It supplies no instance data or new input provider.
Existing unverified companion overloads retain their strict flag requirement.

On the receipt-associated native None/trail scheduling route, an enabled Material instancing capability can remain unchanged when the complete stored shader proves it has no object-instancing programs.
The proof checks all original and added selector records, executable coverage, instancing flags, source instance-ID consumption and instance/procedural obligations.
It supplies no instance data and does not admit an active body shader.
The owned Material copy retains non-instanced selection; changes to the original capability require fresh registration.
Other routes keep their existing instancing requirements.

With explicit diagnostic inputs, an unsupported single-slot converted `LineRenderer` can be deferred while a descendant below the active registration root is inactive.
Root staging inactivity alone does not qualify it.
The component, materials, Shader, geometry and inputs remain unchanged; the registration owns only stock-draw suppression and supplies no line draw.
Original ancestry, activity, enabled state, Material/Shader identities and suppression are checked before native culling.
Drift latches rejection, and retirement restores only owned suppression.
Activation requires unregistering and establishing the live generated-line contract.
Already-supported inactive lines keep their existing route; active lines retain all existing input and resource checks.
`DormantLineRenderers` diagnostics distinguish this deferral from qualified live input delivery.

With native particle diagnostics explicitly enabled, the same ownership mechanism can defer an inactive View Billboard emitter with enabled trails and exactly `[null, converted trail Material]` slots.
Its body and trail getters must match those original slots, and the existing particle profile must pass.
It retains the actual ParticleSystem component, native Billboard mode, modules, both stream lists, GPU-instancing setting, layer mask and source materials.
Only `forceRenderingOff` changes.
Component/material/Shader identity, ancestry, profile, streams, GPU/layer state and suppression are checked before submission; activation rejects while suppression remains owned.
`DeferredTrailContracts` records retained typed metadata, with no binding, generated geometry or dormant draw claimed.
Active null billboard bodies still reject; no body Material is created and the emitter is never switched to None mode.

With native particle diagnostics explicitly enabled, an inactive descendant single-Mesh body with disabled trails can also defer when its selected capture contract fails the existing additional-channel producer guard.
Already-supported inactive bodies and inherited-input certificate routes keep their existing live behavior.
Admission requires the current active root, inactive owned ancestry, complete original one- or two-slot array, exact body0, original single triangle Mesh and the existing mesh-camera profile.
A literal null unused trail stays null; its instantiating getter is not read.
The registration pins activity, enabled state, Material/Shader identities, keywords, queues, capabilities, Mesh identity/counts, camera profile, simulation space, mode and both stream lists.
Only stock-draw suppression is owned.
Drift or activation latches rejection before native culling; retirement restores only still-owned suppression.
No dormant capture, binding, input value or draw is supplied.
Activation requires a fresh live input-producer contract.

For source-certified native geometry, prepare selected contracts with `PreviewNativeVertexInputInheritance.Apply` and dispose its preparation cache before registering.
The certificate compares original and selected SPI input signatures, declarations, executable input operands and serialized channel maps.
`RegisterWithNativeParticleScheduling(..., inheritOriginalNativeVertexInputs: true)` enables this separate diagnostic capability; scheduling may be null when only inherited native geometry is needed.
The renderer retains its complete original input recipe.
Authored missing/default attribute behavior stays with Unity, and no numeric UV, normal or tangent value is asserted.
A native Billboard/Stretch body with disabled trails may also retain that recipe for an exact capture contract: its certificate binds the original capture and ordinary-pass hashes, source-to-derivative pass map and selected input ABI.
Existing capture scheduling, original renderer/material/stream ownership and diagnostic profile checks still apply.
This supplies no missing UV/default value and does not qualify general capture geometry.
Baked meshes, generated trail-lighting meshes, capture trails through this body route and unsupported object-instancing routes keep their exclusions.
The explicit role route can separately certify an audited source/capture-derivative ABI pair while retaining the original native stream recipe.

`RegisterWithNativeParticleRoles` accepts exact serialized body/trail slot receipts and private per-pass tags from `OriginalNativeSchedulingPreviewPlan`.
Resolve the current Material cohort, attach its source/clone getter witness, and keep original simulation, streams, Mesh selection, sorting and capabilities intact.
Each native RendererList role uses its own qualified Material and pass.
A current-depth declaration role authenticates the complete stored Material owner set through the exact source artifact and owning-object getter before associating native identities or checked tint copies.
This role proof does not extend the ordinary stored-owner input profiles.
Record-time preparation fixes texture and constant-buffer identities before the list is created; execution updates existing buffers and validates source/resource identity.
Unsupported object instancing or consumed producers still reject.
No-geometry None-mode owners with disabled trails remain state-only owners.
Population and queued submissions are diagnostics, not proof of pixels.

#### Nullable material slots

`RegisterWithNativeNullableStaticSlots` retains a MeshRenderer's complete original nullable material array through Unity's existing stock color lists.
Every non-null slot needs a certified private noncapture camera carrier and exact source getter; null slots and overlay selection stay with Unity.
The pinned renderer's tag reservation preserves filters, layers, sorting and per-object data, validates foreign consumers, and restores only its owned tag state.
Prepare persistent inputs before stock list recording.
Capture, transient depth/bloom/screen-target inputs and unsupported extra attachments remain excluded.
Use the creating main thread outside rendering, retain borrowed owners through deferred release, and distinguish prepared-input readiness from observed drawing.

`PreviewMaterialArtifactSnapshot.TryReadNativeNullableStaticMaterialGroupsFamily` also permits a separately certified complete typed `$Globals` group for this noncapture path.
It verifies every original/added program occurrence, the unchanged complete Material and native object-prefix layouts/bindings, all stored feature cohorts, and exact local Material/Shader getters.
Compiled Int32 fields stay Int32; saved uniforms omitted from `Properties` stay on the native Material copy.
The certificate is distinct from authored-only groups and applies only to the whole nullable renderer with every non-null slot and original literal null preserved.
No field values, defaults, producers, capture service or instancing capability are supplied.
Keep borrowed source owners and getters alive through deferred release.
CPU qualification does not establish native word delivery or both-eye rendering.

The same reader can describe complete original-SPS camera families with genuinely absent `$Globals` cohorts.
Native nullable registration accepts multiple passes only when the exact selected source and added fragment programs prove all but at most one pass unconditionally discard, with no early-depth or stencil-writing side effects.
The existing unchanged native vertex-input proof remains required for every pass.
All authored passes, states, programs, selectors and material slots remain intact; each camera pass receives a distinct private stock-list tag.
One existing pass must supply every selected input using its already qualified buffer layouts and providers, so the carrier is refreshed and uploaded once per slot.
Unsupported overlapping inputs or multiple contributing passes remain rejected; this is not general ordered multipass support.
Diagnostics report the complete camera-pass indices/tags separately from the input-carrier pass.
Native rendering and actual matching-pass execution still require target-player verification.

Use `PreviewMonoShaderContract.ReadOriginalSpsMaterialRequirements(bytes, report)` to inspect complete original-SPS camera-pass material requirements independently of nullable renderer admission.
It authenticates every original/added physical program and all feature cohorts across one to eight ordinary primary camera passes.
The returned immutable description retains artifact/Shader identities, authored pass order, local Material owner IDs and each cohort's exact feature state.
A nullable `MaterialGlobalsByteSize` distinguishes proved absence from a populated native group; it does not request an empty substitute buffer.
Populated groups keep the existing typed/authored and original-SPS proofs.
Absence requires no `$Globals` declaration, binding or reported group in every selected original and added vertex/fragment record, with the existing source identity and linking checks intact.

This reader creates no native objects and returns no drawing or binding certificate.
A consumer must still supply live owner/getter and selector evidence, pass enablement, camera/object inputs, complete array/slot ownership and a schedule covering every described pass.
Native nullable use additionally requires the bounded selected-pass and existing-input-carrier proof described above; the requirements description alone does not grant it.
The description retains no artifact bytes or mutable report references, and changing an input after the call cannot change its captured identities or cohort facts.

For one initial named capture and its sole ordinary continuation, use the separate `TryReadNativeNullableStaticCaptureFamily` and proof-bearing `PreviewNativeParticleRoleRequest` overload.
The scheduling plan verifies the complete actual local Renderer/Material/Shader array, literal nulls, all non-null role receipts and the exact original-to-capture-derivative Shader hashes.
Cross-member Material-array ownership is outside this archive-only projection; it is rejected without guessing external ordinals.
Resolve every slot through its exact native owning getter, apply the original vertex-input certificate and source-array witness, then register with `RegisterWithNativeNullableStaticCaptureSlots`.
The noncapture reader and registration remain strict.

When the same named capture is also consumed by static renderers with no null slots, prepare the full consumer closure with `PreviewNativeParticleRoleRequest.ForCompleteStaticCaptureArray` and register through `RegisterWithNativeStaticCaptureArrays`.
Each affected renderer retains every original array slot; ordinary slots need the existing bounded complete native Material-group and selected camera-pass proofs, and capture slots need the separate exact capture-family proof.
The verified graph caller discovers every renderer using the selected authored capture name.
For an opaque capture, it also includes every source array containing an opaque Material, so the source prefix reaches the native opaque list before capture.
Complete noncapture arrays require a positively proved capture elsewhere in that registration; they cannot establish capture ownership themselves.
Unsupported renderer, queue, slot or input owners reject the complete selection.
All original programs, Material/Shader pointers, complete arrays and source values remain preserved.
Runtime validates the actual effective queues, common sorting scope, native boundary/error/layer lists, source getters and current frame/eye resources before culling and submission.
Every registered array is excluded from the earlier controlled copy/draw dispatcher, so one stock-boundary owner supplies first use for the shared named resource.
The old nullable constructors and both nullable registration APIs still require their original topology and reject complete-array requests.

Complete-array ownership is exploratory.
It uses the same fixed resolved camera layout, private camera-tag reservation, complete native array/overlay behavior and camera-scoped stock filter restoration.
It supplies no values, object-instancing service, external texture provider or relaxed program/input proof.
Source owners remain borrowed until deferred release.
Retirement restores a carrier only if its exact reference remains in its original slot; moved/swapped carriers and foreign/null replacements are preserved.
An unsupported complete closure remains blocked rather than partially preparing only its nullable member; unrelated source renderers keep their existing route.
Offline preparation and managed structural checks do not qualify native list execution, pixels or original appearance.

Synchronous compatibility-child retirement shares one thread-local snapshot of live renderer Material references for its material-escape checks instead of rescanning all loaded renderers for every child.
Single-registration retirement outside a batch keeps the live scan.
Both routes still require each native capture carrier and each published private skinned Material to remain owned by its exact renderer; another live renderer holding that material blocks retirement.

The capture registration derives one effective queue boundary from the original live Materials.
Transparent capture requires all controlled noncapture slots to precede it.
Opaque capture requires every controlled opaque slot on its complete native array, excludes noncapture slots at the boundary, and retains later transparent slots on the existing transparent path.
Every capture shares the named resource, dimension, boundary and sorting scope.
The selected pinned stock opaque or transparent pass keeps the complete arrays, original tags plus the reserved carrier tags, filters, native sorting, per-object data and rendering implementation.
Its camera-scoped filter lease partitions the original queue interval into adjacent lower and upper intervals.
Native lists prove that the source boundary has no foreign/default stock draw, the full stock error list is empty, and no native consumer in another sorting layer crosses the partition.
Same-camera Renderer and Canvas sorting/group state and custom pass/depth-copy interposition are checked without resetting them.
An unsupported camera domain rejects; other cameras retain the original complete filter.

Opaque capture additionally requires Forward rendering without depth priming, rendering-layer MRT or GPU occlusion submissions, and the actual camera sorting flags must retain render-queue ordering.
Its upper continuation follows the lower opaque list before skybox; the transparent continuation keeps its existing after-transparent position.
Unsupported custom-pass or depth/motion-copy interposition rejects.

The prepared URP opaque-texture route has a separate transparent-layer supplement.
It uses the existing camera cull to submit private tagged carriers only on layers excluded by the ordinary transparent list.
It waits for the same-frame native input upload and reuses the existing color, depth and scene-color attachments.
It does not widen the stock filter, admit an untagged pass, or submit the stock error list for those layers.
No original first-use capture or current-stock partition uses this route.
Order within the supplemental list is native.
Its order relative to the ordinary transparent list is approximate and is reported in the nullable supplemental diagnostics.

An authenticated standalone MONO-to-SPI family with one untagged camera pass, no fallback or dependencies, only the known matrix binding, and unchanged material-only fragments can prove absence of executable shadow demand during preparation.
The same proof covers the qualified texture-transform family through its sole texture-transform draw obligation and the unlit Debris family through its tag-guarded opaque discard pass and material/per-object-only values.
The native-authored camera guard accepts this only when every slot of the exact renderer array carries the proof.
Light activity, original cast/receive flags, and the draw's owner remain unchanged.
Any other shader, slot, fallback, dependency or lighting/resource obligation keeps its existing shadow requirements.

A force-off native-authored source can separately prove that its named fallback `ShadowCaster` cannot reach the controlled draw.
The certificate requires one complete static array, one authored pass at subshader/pass 0 with no `ShadowCaster` tag or name, no shadow/lightmap feature selector or resource, and no shadow member in the pass's camera, draw or material buffers.
It is accepted only while every slot of the exact renderer array is force-off; the guard rechecks suppression before cull and during frame validation.
This certifies shadowless execution only, so the selected groups use `SafeOptionalDisable` and remain degraded.
No fallback caster, lightmap or shadow receiver is supplied, and every other fallback-only case stays held.

A single-role structural material camera artifact can prove no executable shadow demand without an authenticated standalone MONO-to-SPI family.
The proof requires one execution pass with no omitted pass, no URP main-light binding, source pass index 0 and `FORWARDBASE`, no authored-primary selection, empty source fallback and dependency lists, no `ShadowCaster` source pass, and no shadow/lightmap name among selected buffer plans, report requirements scoped to pass 0 or every pass, or prepared prototype buffers, fields, textures and keywords.
Every prepared prototype must also remain shadow-free with matching `FORWARDBASE`.
The native-authored camera guard accepts only complete renderer arrays whose contracts carry the proof; other structural artifacts keep their existing shadow requirements.

The Original-2021 player camera route has its own fallback-only force-off certificate.
It requires declared source fallback/dependencies, one sole matching authored-subshader selection with one subshader and one type-0 pass at pass 0, empty authored pass name, texture name and `LightMode`, stored `progVertex`/`progFragment` stages, one untagged non-`ShadowCaster` source pass at type 0, no shadow/lightmap selector, and no shadow/lightmap report requirement or prepared-prototype buffer, field, texture or keyword.
The prepared contracts must also keep an empty `LightMode`.
Like the authored force-off certificate, it proves only shadowless force-off execution, leaves every fallback and original source intact, requires every slot of the exact renderer array to stay suppressed, and selects `SafeOptionalDisable` degraded groups rather than admitting a caster, lightmap or shadow receiver.

Persistent frame/eye capture textures are bound before native list recording.
The first populated native capture list copies the actual intermediate color after the lower stock draw.
An explicit texture/color dependency barrier precedes the original stock upper draw, with no Material/Shader override or global named-texture publication.
Source publication, arrays, ancestry, texture shape and exact filter/tag ownership are rechecked through submission.
Camera end, suspension and release restore only still-owned state; textures retain the existing deferred Material-user lifetime.
This remains exploratory: managed qualification and queued native lists do not prove target pixels, original appearance or both-eye delivery.

Only this qualified nullable native path may retain original `Triangles` and `Quads` submeshes.
Newly admitted Quads require complete four-index primitive counts and consistent native index/vertex descriptor ranges without reading or allocating a GPU buffer.
Existing triangle admission stays unchanged.
The owner snapshots every submesh descriptor, complete source/carrier Material array, Mesh identity and input schema, and revalidates them before culling and submission.
Source/added programs, native Material/Shader ownership, selectors and property/constant-buffer precedence keep their existing guards.
Unity’s stock list owns the unchanged geometry and null-slot behavior; no indices or streams are generated.
Ordinary DrawMesh, other renderer roles and missing-input bridges remain triangle-only.
Actual native topology, carrier delivery and both-eye appearance require target-player verification.

Native LineRenderer draws keep their original points, curves, colors, alignment and lighting settings.
Native TrailRenderer draws have a separate owner that preserves emission settings and dynamic position history without baking it.
Use `TryReadNativeTrailMaterialFeatureFamily` and its exact stored-Material getter to resolve the effective one-camera cohort before registration; unsupported lighting/resource cohorts still reject.
Both routes preserve complete slots, property blocks and resource ownership, and recheck their source state through submission.
The trail route accepts the canonical paired camera-position array at byte offset 1024 in UnityStereoViewBuffer1056 alongside its existing view-projection array.
Its declared Texture2D and Cube inputs retain exact native dimensions and authored resources; a null assignment requires the matching serialized/native Shader default contract.
No cubemap or missing texture is generated.

Explicit native particle diagnostics can also defer an authored-inactive None-mode emitter with a converted body Material and a genuinely null trail getter, or an authored-inactive View Billboard emitter with a proved converted captured body and ordinary converted trail.
Both require an inactive owned descendant below the active registration root; staging inactivity does not qualify them.
Original components, activity, modules, slots and streams remain intact.
The registration owns stock-draw suppression and supplies no dormant capture, input or geometry.
Captured-body owners are validated before native culling, with counts and latched rejection reported in `DeferredInactiveNullRenderers`.
Active combined body/trail capture keeps its existing rejection.

`ReadMaterialCameraPassFamily` inspects complete converted 2019.3 camera-pass metadata without native loading.
It checks every stored feature cohort separately and retains the source pass order.
Fixed keywords present in every stored record retain the existing required-viewer policy. Varying feature keywords use native effective selection.
Use `Resolve` for each exact original Material after the caller establishes its native Shader identity from the report.
`RegisterWithMaterialCameraPasses` accepts these material profiles with ordinary single-pass contracts and exact service-free companions.
The caller must retain the source artifact, root, meshes and Materials until registration release.
Relevant effective keyword changes reject before upload and submission. Re-register to select another profile.
Default registration APIs remain single-pass. The explicit material-family API also permits structurally supported native particle camera passes when `enableNativeParticleViewer` is enabled.

This route requires explicit diagnostic inputs and an attached single-view or supported two-eye SPI camera. Consumed original viewport arrays remain a separate FPFC-only diagnostic.
Each Material/pass pair owns separate constant buffers. Slots, submeshes and authored camera-pass order remain intact.
Native particle families submit each selected body pass through `DrawRenderer` with its own material copy.
The active and non-null source materials, GPU-instancing setting, streams, simulation and mesh remain attached.
Native playback may omit a trailing null material slot while trails are disabled; that equivalent representation is accepted without forcing the source array shape.
A changed body, non-null slot or enabled trail still rejects.
The supported source profile is a single triangle-submesh mesh emitter or native Billboard/Stretch body with disabled trails and no batching, LOD, custom sorting, lightmaps, shadows or probes.
Noncapture camera bodies also retain Unity-owned VerticalBillboard and HorizontalBillboard geometry through the same DrawRenderer contract.
The original mode, alignment, GPU setting, stream recipe and complete Material slots stay unchanged and are rechecked through submission.
Unknown packed streams still need their exact input-inheritance certificate, and effective consumed property-block overrides retain their existing rejection.
Capture-body inheritance keeps its separate Billboard/Stretch limit.
Its compiled contracts must supply the exact native 160- or 176-byte per-draw prefix and supported current-camera inputs; no asset name or particle-count admission rule is used.
Registration and queued passes do not prove generated geometry.
Normal static isolation leaves the Cherry Grove emitters stopped.
A separate state-only native diagnostic emitted one particle on each of its five mesh emitters, retained the active configuration and GPU settings, and kept both selected passes submitting after native null-slot omission.
This does not independently qualify all cloud bodies, each pass contribution, each vertex channel or original scene playback.
Native Integer properties use `Material.GetInteger` and the exact Int32 word.
Float-backed Int32 properties accept positive zero only. Nonzero and negative zero reject because their original encoding is unproved.
Qualified private native function classes and whole-family equivalence retain these same scalar Int32 providers after material-family validation.
Their selector-neutral contract read does not require a fabricated feature state or an unreadness claim.
Default reads and other unsupported Int32 layouts still require the existing executable-unread proof; native property type, exact positive-zero, owner and lifetime checks remain mandatory.
`PreviewMaterialArtifactSnapshot.ReadInputDisposition` shares the ordered metadata reader decision between owner discovery and runtime preparation.
The exact report, private artifact snapshot, XR mode and complete graph scope form its context.
A successful cached decision is `QualifiedButUnfulfilled`: Material/cohort resolution, native ownership, current input providers and registration remain live requirements.
The selected reader's native buffer retention still follows `RetainsNativeMaterialBuffer` after resolution.
The separate `RequiresNativeTextureTexelSizeDefaultOwners` query skips ordinary fields only for the existing qualified StarNest/current-depth families, or reuses an already read ordinary contract.
Other families explicitly retain the old ordinary-reader owner query until they have sufficient separate owner proof; family selection alone never implies that no owner is required.
Unsupported or inconsistent evidence keeps the selected reader's exception rather than falling through.
Background owner discovery can explicitly defer absent required graph scope as `MissingRequiredGraphScope`; that result proves no inputs and is never cached.
No live Unity values or failures are cached.
Reports and graph metadata must remain unchanged while their snapshot is retained.
Legacy and programless-primary gates, family eligibility, feature cohorts and reader order remain unchanged.

Two separate readers support bounded native material-group diagnostics in FPFC.
`ReadNativeStarNestMaterialFamily` qualifies two complete typed layouts: the 2018.1.6f1 ForwardBase240 cohort (304 original programs, six authored passes and the generated `_MainTex_ST` field), and the 2019.3.2f1 ForwardBase224 cohort (320 original programs, five authored passes and no `_MainTex` property or transform).
Both use the same 19 native/material fields, all 32 effective feature combinations and stored local Material ownership.
Additional authored properties may remain only when absent from every selected compiled input declaration, including generated texture transform, texel-size and HDR aliases.
The reader pins the complete serialized property/type snapshot for native validation; consumed group layouts and native ownership checks remain exact.
It schedules pass0 only and retains the whole native `$Globals` group on the refreshed owned Material copy.
It supplies no cast for the Range-backed `_Volsteps`/`_Iterations` fields and no alias from `_PostSaturation` to the unexposed `_PostSat` input.
`ReadNativeCubemapHdrDiagnostic` qualifies the complete 2018.1 Globals80 and 2018.3 Globals96 single-pass cohorts and every stored owner's local Cube assignment and absent `_Tex_HDR` override.
It retains that same live Cubemap identity on the owned copy and supplies no HDR coefficients.

Both routes use distinct exact profile identities and recheck the profile at construction, upload and submission.
They cannot combine with native particle, skinned or Cherry material-group probes.
Normal `Read`, ordinary two-to-eight-pass families, integer upload guards and default registration remain unchanged.
XR rejects these diagnostics.
The native copy leaves the complete group to Unity; original integer/decoder words, external providers, resource-view association, padding and GPU delivery remain unqualified until measured in the target player.

For standalone bundles, `WithIndependentStockCompanions()` also considers these cubemap layouts and the native 2018.1 panoramic layout.
Use the returned bundle and its exact addressed materials when registering a static mesh.
Stock projection reuses only the diagnostic reader’s proof of native material layout and ownership.
Stereo replay and camera buffer validation remain mandatory.
The original report keeps its decoder requirement.
A missing or changed texture, a renderer property block or a generated mesh invalidates this path.
The runtime keeps the authored texture and material controls together and leaves HDR decoding to Unity.
This does not establish bitwise agreement with the original player.

Qualified original-SPS native groups may retain an implicit generated Cube HDR input after an exact ownership certificate.
The field must be an undeclared Float32x4 in the unchanged `$Globals` layout, with its declared and compiled Cube parent in the same original source stage.
Every stored local Material must retain a local Cubemap assignment and no saved decoder override.
When the player reports the implicit field through `HasProperty`, the owning getter must also resolve those exact local Cubemap PathIDs.
Native validation distinguishes the implicit field from an enumerated Shader property, matches the complete parent property metadata, and rechecks Shader, original Material and source/copy Cube identities through submission.
The whole native group stays on Unity's refreshed copy; no decoder words, defaults or global values are read or supplied.
Missing proof keeps the existing rejection.
Other exposed/unexposed inputs and all existing source, selector, renderer and buffer-override guards remain unchanged.

Unexposed compiled inputs require stored metadata that proves no authored value exists.
The owned pass copies then use exact named `Shader.GetGlobalFloat`, `GetGlobalInteger`, `GetGlobalVector`, `GetGlobalMatrix` or `GetGlobalTexture` inputs.
The upload refreshes current values, and submission rejects changed selectors or global inputs.
A missing texture remains absent. No capture producer, replacement pixels or semantic alias is supplied.
Generated texture size uses the exact authored Texture and its current dimensions when assigned.
A null assignment can instead retain its exact stored/native 2D shader default when the generated Float32x4 property is available and no authored override exists.
The adapter reads the current native `Material.GetVector` words, pins them at registration, and checks them during upload and submission.
The source and pass-copy texture assignments remain null.
It does not infer dimensions or substitute a white/black/normal texture; original default pixels and GPU words remain unmeasured.
`RegisterWithNativeMeshParticleProbe` is a separate diagnostic API; ordinary registration keeps its existing particle-family guards.
The FPFC consumer probe was exercised on two specific Cherry inputs. Its test coverage is limited to those exact converted members. The route preserves the one-particle native mesh body, base0/Outline2 order, streams and full material array, with a reversible `enableGPUInstancing=false` override on the owned clone.
Missing UV3 follows the existing explicit absent-UV diagnostic policy: native binding supplies any value; no channel data is fabricated.
For the proved `shade` base0 profiles in those members, the complete 1392-byte `$Globals` group remains on the native Material copy, including `_MainTex_TexelSize` at byte96.
No default texture or size word is created.
All native group/default values and GPU delivery remain unqualified; other profiles retain the non-null texel-size guard.
The separately reported viewport0 diagnostic retains the proved VS output from physical instance0.
It applies only when the selected linked stage programs require original viewport routing; requirements from unscheduled passes do not select this diagnostic.
It uses the actual current default viewport on a fixed-size single 2D attachment. Scaled targets and dynamic resolution reject.
Original source viewport origins, extents, depth and the two-entry provider remain unfulfilled.
Procedural resources, consumed VertexID and XR remain unsupported.
Original producers, full buffer bits and native delivery remain unfulfilled and separately reported.


Keep serviced geometry visible only to the attached camera. The runtime rejects other active cameras that can see it and does not edit camera masks or clone layers.
Direct mesh ordering uses authored queues, bounds-center distance, renderer identity and original slots; native particles retain RendererList sorting and culling; exact native sorting, occlusion and interleaving parity are not claimed.
Controlled opaque submissions run after the host opaque and skybox passes, so authored opaque-queue materials with blending and `ZWrite Off` remain visible against the room background.
Controlled transparent submissions run just before the host transparent pass.
Authored material queues, blending and depth states remain unchanged; this preview ordering does not change production routing.

For complete consumer assets, `OriginalSharedDependencyPreviewPlan.Create` verifies the full graph and derives a separate shared dependency projection.
It retains all consumer bytes, members and streams, plus every consumer external target, required shared Shader and recursive shared pointer target.
Retained IDs, payloads and embedded type records stay exact. Its lineage reports distinguish the full shared artifact from the projected bytes actually loaded;
unreferenced shared objects are omitted. Shared external tables, resource streams, reference types and selected script/type dependencies remain unsupported.
Pass this explicit plan to `BeginControlledPreviewLoad`; load-only qualification leases remain load-only.
`OriginalGraphPreviewPlan` retains the separate complete-shared-resource contract. Neither plan changes production admission or proves dependency-pass execution.
A graph with no shared members retains its verified empty shared artifact unchanged.
Only an empty shared-member receipt permits the exact zero-block, zero-data directory; consumer and nonempty-member requirements remain strict.
The lease creates no native namespace or mount for that empty shared archive.
Both private staged snapshots remain owned until normal cache cleanup and release.
Projected preview leases close only their issued virtual content and verified stream cache keys after content unload and before archive unmount.
`OriginalContentLoader.CaptureLeases()` exposes immutable retained-ownership snapshots with bounded load and cleanup errors;
cleanup failures retain ownership until the caller resolves the cause and explicitly retries. Other load contracts retain their existing cleanup defaults.

For prepared graph camera services, call `PreparedCurrentUrpForwardBundle.PrepareGraph(graph, sourcePlan, inputPolicy)` and load its `GraphContentPlan` through the matching `BeginControlledPreviewLoad` overload.
This plan preserves the complete original inventory and verifies the actual final archives against the declared private Shader additions. Material and Shader identities include their serialized member; path IDs alone are not graph identities.
After the lease loads, call `LoadedCurrentUrpForwardBundle.BindGraph(prepared, lease)`, then use the existing `PrepareRootCompatibility`, binding and camera-set registration APIs.

For a consumer that preloads multiple assets by address, call
`OriginalContentAssetCatalog.Prepare` with its exact graph plan and the requested
`(address, kind)` pairs. The catalog resolves GameObjects, materials, and textures
from the container. Inspect each `Entry.Status`, then call `TryGetAsset` with the
same plan's live lease during preload. Prepare the catalog from the capture-load
derivative if that is what you load. Address resolution is independent of shader
admission. Keep the lease alive until its asset users retire.

If native animation can wake a hidden renderer, call
`catalog.VisitActivationBindings(lease, visit)` once during preload.
The visitor receives a retained `AnimationClip` as a Unity object and an unsigned
hash of a GameObject activity path. Restrict each match to an enabled Animator
whose controller uses that clip. Hash slash-separated paths relative to that
Animator using `unchecked((uint)Animator.StringToHash(path))`. Skip missing and
ambiguous matches. Supply the resulting transforms from the planning instance to
`PrepareRootCompatibility`. The caller still drives animation. A key neither
activates the object nor authorizes a draw. Rebuild the plan when ownership,
the controller or the hierarchy changes.

#### Prepared graph and capture closure

`OriginalSelectedPrefabPreviewPlan.CreateCaptureQualifiedAssets` takes a catalog
prepared from the complete source plan. It retains the requested asset closures
together and reports `CaptureHeld` on each address that reaches an unsupported
capture shader. Both catalog entry points report `ProjectionHeld` for a prefab
whose missing Material reports all trace to deliberately excluded font shaders.
This requires an exact local TextMesh, Font, default Material and sibling
MeshRenderer. A shared shader with a conversion report remains eligible.
Unknown or mixed missing reports still fail the closure check. An excluded
font is preserved in the original bundle and does not gain runtime support.
Choose a qualifying prefab as the source plan's primary asset.
The resulting prepared graph and capture-load derivative preserve the typed
addresses for preload through `TryGetAsset`. Run the native safety scans before
loading the derivative. During release, the lease detaches its fetched prefab
cameras from their original render targets before native unload. Retire
caller-created camera instances before releasing the lease.

For a consumer that can tolerate a missing surface, call
`OriginalSelectedPrefabPreviewPlan.CreateCaptureIsolatedAssets(source, graph, catalog, out var rendererHolds)`
at preparation time. A nonempty `rendererHolds` list means **degraded**. Log
each entry once with the map and retain it with the result. Use the strict
method above if the consumer needs every renderer, a separate camera address
or a vertex carrier.

This opt-in path first tries the full prefab. On a capture failure it can
remove an independently owned, single-material MeshRenderer from the private
copy when another mesh remains. It preserves the GameObject, hierarchy,
MeshFilter and other components. A live reference to the renderer, another
path to the unsupported capture, or a script dependency can still hold the
prefab. The source bundle stays unchanged. The same native scans, runtime
binding and retirement steps apply. Check visibility at the authored event
before treating a successful preparation as a usable result.

Retire every root and view and drain deferred cleanup before disposing the loaded binding, then release the caller-owned lease and keep pumping its loader until cleanup completes.
Cancellation closes new object acquisition; existing binding/root borrows retain native objects through ordered retirement. The binding must use the exact prepared plan and live lease.
An unsuccessful extra-camera attachment can also retain cleanup ownership.
Before retrying that same camera, call `PreparedCameraSet.IsCameraCleanupPending(camera)` outside rendering callbacks and wait while it returns true.
Retry admission after the relevant camera/renderer settings change; an unrelated runtime or source error is not permission to replace a registration.
Qualified named-capture roles also use this append-only publication.
Their original Shader, programless capture record, Materials and programs remain unchanged; the private continuation owns its separately proved camera aliases.
Capture Materials currently require local Shader ownership.
Nonlocal capture owners and unsupported property-changing compositions remain owner-specific holds.
Publishing a private Shader does not fulfill the retained original requirements or certify the whole graph.

When the prepared graph still contains audited programless capture records, create a separate `OriginalPreparedGraphCaptureLoadPlan.Create(prepared.GraphContentPlan, cancellationToken)`.
Keep the predecessor unchanged.
Run the normal physical GrabPass scan on both returned archives, then use the matching `BeginControlledPreviewLoad` overload.
After that exact lease loads, call `LoadedCurrentUrpForwardBundle.BindGraph(prepared, captureLoadPlan, lease)`.
The derivative owns the same release and per-root borrow barriers; retire every user before disposing the binding and releasing its lease.

`CaptureShaders` records each changed carrier's member, PathID, source and loaded payload hashes, and capture/ordinary pass mapping.
Original reports describe source lineage for those carriers.
The loaded binding's `CaptureLoadPlan`, `NativeLoadSha256` and `NativeSharedLoadSha256` identify the actual loaded bytes.
Only audited capture declarations are removed; ordinary programs, Material owners, private roles, dependencies and streams retain their existing contracts.
This receipt supplies no rendering permission, input service, instancing or mono-camera capability.
Unsupported or unrelated native capture records must still be rejected by the caller's safety scan.

For an original-SPI report, preparation first tries the direct camera role, then the existing current-URP adapter for one authenticated primary `ForwardBase` pass.
Both failures remain available when neither qualifies.
The URP role preserves other authored passes and original instancing variants; it does not admit their execution.
Its mono-camera companion and scene-color dependencies require separate qualification.
For a qualified original-SPI named capture, the camera alias retains the original 1088-byte field offsets and unchanged DXBC.
Only static compatibility records and their binding names change in the private role.
Source selection, stored Material groups and complete renderer arrays remain independently checked.
Retained URP scene-color copies can own packed 2D and paired-array surfaces in the same view; camera/resource orientation, Material users and GPU fences still govern their use and release.
A paired-array capture supplies no mono-camera producer.
The default selected-prefab projection still rejects capture services without an explicit qualification.

A named original-SPI capture on a static mesh can also retain one trailing
`ShadowCaster` with separate, texture-free vertex and fragment programs.
The camera schedules only the first ordinary pass. The private derivative
must preserve the shadow pass byte for byte and select the same two native
pass tags in order. This does not grant shadow rendering or mono-camera
support. The pixel program may use the same bounded loop analysis as a
fullscreen pass, provided its sampled array layer still traces to the eye.
Check each group's outcome for unavailable companion cameras. A particle renderer using the same material
has a separate geometry path.

With `PreparedShaderInputPolicy.UrpCompatible`, a renderer group with one
particle body and one named stereo scene-color pass can keep Unity's live
simulation and draw order. This path uses the original billboard streams or
the original triangle meshes and their position and normal channels. It
requires a complete single material slot, disabled trails and a verified
two-eye camera program. Depth sampling, geometry stages, extra reflection
or probe inputs and unsupported stream layouts need other paths. No texture
constant can stand in for the scene image.

The registration owns the private material. For an ordinary mesh pass it
temporarily turns off procedural GPU instancing on that renderer. Keep the
source meshes, slot and stream layout intact until retirement restores the
slot and instancing setting. Retire and register again after structural
changes. A missing companion camera variant remains visible as a degraded
group in `GroupStates`.

With `UrpCompatible`, a single untagged or `SRPDefaultUnlit` static camera
pass can use a verified original stereo program even if a different keyword
combination fails the camera-depth eye check. The original shader must have
one pass and no omissions. Preparation records the unsupported combinations
and their reasons. A selection that needs one of them still fails. Corrupt
data, an invalid keyword domain or no usable combination still rejects the
family. Strict preparation and checks that require every state stay strict.

Keep the selected local and global keywords stable for a partially supported
family. Retire the registration and register again to change them. A change
detected before submission quarantines the affected shared binding. Read
`GroupStates` again after a change. Independent bindings remain eligible.

Native URP scene-color resources track the submitted bindings that receive
each sampler layout. A previously bound material keeps that reference while
hidden. Dispose the registration when its consumer no longer needs it.

### Unlit color passes and scene reflections

Under `UrpCompatible`, a static stereo shader may keep its original ordered
color passes when its only other pass is a final executable `ShadowCaster`.
Every primary must be an ordinary untagged or `SRPDefaultUnlit` vertex and
fragment pass. This option excludes dependencies and a named fallback.
The renderer must belong to an eligible managed group. The original shader
and the caster remain in the source. A private execution copy omits the
caster and reports a degraded group with `SafeOptionalDisable`. Inspect
`GroupStates` and its omission records before relying on shadow casting.
When URP selects no main light, the direction-only path can remove the
artificial directional tint for a proven complementary color multiplier.
Other uses keep the normal lighting input.

With `CurrentIndirectSpecularPolicy.UrpEnvironmentFallback`, a single static
color pass sampling only `unity_SpecCube0` with its HDR decode vector can
use a private texture binding on an owned MeshRenderer slot. Leave both
the source texture and its decode to the runtime. Supply no conflicting
material or property block overrides. The runtime borrows Unity's default
cubemap or one full-weight scene probe under `BlendProbes` and checks the
live texture together with its decode. A mixed probe selection, an unusable
texture or a change before submission suspends the affected binding. Check
its group status and retire and re-register after correcting the input.
Unrelated groups can continue. Strict preparation stays unchanged.

For a retained-stock named Texture2D capture using the live URP scene-color copy, preparation can also prove the legacy packed grab-coordinate path.
Every selected vertex/fragment pair must trace the projected Y and W to the exact camera packing field and to the captured texture alone.
At upload, the retained view compensates the proved packing field's Y scale and bias only when the active target flips the projection.
It does not flip the texture, modify raster position or eye X, or add a render pass.
A fragment that already adjusts orientation, an unnamed capture, an original-SPI path without the new proof, and a single-view camera retain their previous behavior.

The retained-stock path also accepts a proved initial unnamed Texture2D capture followed by one qualified continuation.
A consumed capture texel-size field still requires the complete camera-alias proof.
This path uses URP opaque scene color.
A generated MeshRenderer can use the same path with its caller-owned `RetainedStockMeshProducer`.
Bracket writes with `BeginUpdate` and `CompleteUpdate`, and drain registrations before replacing the source mesh through the initialization boundary.

An enabled source instancing flag can be retained for an exact original-SPI named paired-array capture.
Dispatch authenticates its source/private camera proof and every selected same-tier vertex/fragment pair, then seals the selected programs and Material feature snapshot.
The original flag remains unchanged; the owned static draw copy stays non-instanced.
This role supports the existing controlled-color and URP opaque-array producers, with their independent frame/resource checks.
Retained-stock dispatch keeps its separate URP Texture2D/publication restriction.
Source-disabled and enabled capture roles both use the source-authenticated original-SPI vertex-input proof, preserving their authored requirement words and existing physical-eye ABI.
This supplies no object-instance producer, mono capture context or prepared-camera-set scheduling support.

For converted direct-material reports handled by existing Legacy services, use the explicit `CanSupportPreviewReports` and `RegisterPreviewMapped` bundle or graph overloads.
These retain the complete real conversion provenance and check reference-identical selected reports.
Unselected converted dependencies and unchanged shaders are not claimed serviced, and retained dependency/fallback execution remains unfulfilled.

For the exact declared Float32 `$Globals` fog-coordinate ratio and singular eye-offset fields, the 2018/2019 preview reader can prove that every added SPI vertex/fragment link sends their reads only to fragment-unused varyings.
The proof follows component dependencies through bounded linear arithmetic, uses semantic identity to link stages, and rejects observable rasterizer outputs, branching, ambiguous indexing and unsupported instructions.
When a source material has no property for a proved field, the preview leaves that field unserviced and lists it in `UnservicedUnconsumedVaryingFields`; it supplies no native value and does not alias the singular eye offset to the game’s plural producer.
The shader instructions, metadata, properties and material identity remain unchanged.
This does not qualify the original native provider or any other pass.

This reader delegates vertex dependency propagation to the shared Core `ValidateUnobservableVertexField` proof.
The separate `ValidateUnreadFragmentField` proof checks that the exact candidate byte range is unread by every selected fragment program, including supported bounded constant-buffer row loops.
Declared buffer size alone does not establish a read.
Unsupported program or indexing shapes decline the proof; existing reader acceptance and errors remain unchanged.
Both proofs are required before omitting a fog field.
Consumed directional-light arrays still need their own qualified provider.
Geometry exclusion, field selection and other native input obligations remain separate.
Use separate renderer cohorts for Legacy and MONO owners; one renderer cannot have competing material-array or suppression owners.

### Mixed material slots

A supported mixed renderer separates its material slots into two native MeshRenderers during registration.
The original renderer keeps every non-routed slot. One owned child receives only converted, single-pass ForwardBase slots.
Each array retains its original relative order and repeated materials. The adapter does not insert null materials or disable shader passes.
Unchanged slots retain their original material objects and stock rendering behavior. This does not make unsupported legacy shaders compatible with URP.

This route accepts an unchanged triangle mesh with one submesh, or a readable mesh with exactly one triangle submesh per material slot.
For one submesh, Unity applies every extra material to that same geometry and the child borrows the exact `MeshFilter.sharedMesh` object.
For one-to-one slots, the adapter creates two owned mesh copies with the original vertex/index streams and ordered subsets of the original submesh descriptors. The source renderer uses the retained subset and the child uses the converted subset. Original mesh data stays unchanged.
Keep the CPU mesh data authoritative and immutable for the registration lifetime. Unregister before vertex/index writes, including GPU writes; metadata checks cannot detect every in-place stream change. Raw CPU stream equality is checked once when the copies are created, without GPU readback or per-frame byte hashing.
Its local position is zero, its local rotation is identity, and its local scale is one under the source transform.
Only the child receives the reserved routing bit. The original renderer must not contain that bit.

The supported mixed profile permits only material-marker, camera-alias, and single-pass ForwardBase requirements.
Native lighting, reflection, probe, depth, and other resource requirements on a mixed renderer remain rejected before mutation.
There is no per-object resource association left at an old material index.
The MONO-to-SPI and original Unity 2021 SPI native-binding guards remain unchanged.

These profiles also reject before mutation:

- Unreadable multi-submesh meshes, unequal material/submesh counts, non-triangle meshes, mesh LODs, skinned renderers, and static objects or static shadow casters.
- Static batching, enabled dynamic batching, material instancing, and enabled GPU Resident Drawer.
- LOD groups, sorting groups, custom sorting priorities, lightmaps, additional vertex streams, and Enlighten vertex streams.
- Renderer property blocks, null material slots, and `ShadowsOnly` mode.
- A runtime that also contains the isolated owned multipass scheduler.

The adapter preserves the native RendererList submission path. It does not submit these slots through `DrawRenderer` or `DrawMesh`.
Native culling, queue sorting, XR state, and per-object transform data remain in that path.
The new renderer identity does not establish exact legacy sorting parity for tied draw candidates.
Disposal restores owned material and mesh assignments independently and destroys only the adapter's copies. A consumer replacement is preserved and reported as an ownership conflict.

The target camera's `beginCameraRendering` callback synchronizes the child before native culling.
It copies the source layer, visibility, suppression, bounds, and applicable renderer properties without changing the source properties.
The original source renderer remains enabled or disabled as the consumer set it.
The adapter validates all partitions before enabling any child, then validates again before recording and executing compatibility work.
A failed camera phase immediately disables all owned partition children and cannot earn successful service-frame credit.

Do not change a registered material array, material or Shader identity, borrowed mesh, or owned child. Unregister first.
Visibility, transforms, and material queues can change before camera preparation, but changes after preparation reject the compatibility draw.
The clone must remain visible only to the attached camera. The adapter does not change other cameras or renderer features.

Disposal restores the complete original material array when its owned partition is intact.
If the consumer replaces that array, cleanup records an ownership conflict instead of overwriting the replacement.
It still restores references to owned material copies before destroying those copies.
The child becomes inactive immediately, with no materials, no mesh reference, and no rendering-layer bits.
Unity destroys the child later. A hierarchy enumeration can still find its inactive components until that destruction point.
Wait until the next frame before comparing renderer counts or registering the same hierarchy again.

`GetDiagnostics()` exposes partition counts, active partition counts, converted and retained slot counts, and source-to-child slot mappings.
Each mapping includes native renderer, material, Shader, and borrowed mesh instance IDs, plus original and partition slot indices.
Validation and renderer-list submission frames describe readiness. `RendererListSlotCandidates` is not an actual draw count or proof of GPU program selection.
`MixedMaterialOwnershipConflicts` retains cleanup conflict messages after the registration is removed.

### Native material changes and prewarmed capture

Preview-only Animator material changes use a separate API. For a source-proven transition, call
`PreviewMonoShaderRegistration.ValidateStaticMaterialReplacement` for each changed single-slot
`MeshRenderer` and its previously registered material, on the creating thread and outside rendering. First
prove the new material and unchanged source/clone mesh. Then retire the old registration and register the
current pass and input owners before another draw. This check does not admit or schedule the replacement.
The preview host observes swaps after Animator evaluation and keeps native playback.

For a pooled renderer with a qualified **named scene-color capture**, use
`PreviewMonoShaderRuntime.RegisterPrewarmedCapture(renderer, materialPasses)` on the Unity main thread
before the renderer becomes active. This is a separate opt-in route on a runtime attached to the
consumer's camera and configured with `PreviewSceneColorSource.UrpOpaqueTexture`. It accepts one
mesh or skinned renderer and its exact, complete transparent Material pass families. It uses URP's
image before transparent rendering, so it does not reproduce capture order that depends on earlier
transparent draws or opaque recipients. Report that approximation separately from direct support.

Complete admission still runs at registration. An inactive renderer cannot draw, so its repeated
structural checks wait until it becomes active again. Camera and input checks are unchanged. Keep
the renderer and its full Material slots alive until ordered retirement. If the source has a supported
`_Color` input, `PreviewMaterialColorCopy.CreateWithLiveTint(source)` makes a caller-owned Material
copy that can receive `SetLiveTint(color)` without replacing the registered slot. Resolve the capture
family against that copy and the exact stored Material input. On admission failure, restore the
original array and let separate groups continue. Added pool entries require their own admission
while inactive. Dispose the registration before releasing its Material or source bundle.

### Consumer prerequisites for original native draws

Original shader-data and viewport obligations need a separate native integration.
`INativeShaderResources` verifies named inputs on the Unity main thread; it supplies neither native shader identity nor control of an actual D3D11 draw.
The ordinary adapter still rejects unfulfilled original requirements.
There is currently no public provider API that enables these draws.

A consumer that owns native shader creation and submission has documented building blocks: [D3D11 shader creation](https://learn.microsoft.com/en-us/windows/win32/api/d3d11/nf-d3d11-id3d11device-createvertexshader) associates compiled bytes with a typed shader interface, and Unity's [native rendering example](https://github.com/Unity-Technologies/NativeRenderingPlugin/blob/master/PluginSource/source/RenderAPI_D3D11.cpp) creates, binds and draws its own objects. [Plugin events](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/GL.IssuePluginEvent.html) schedule native code on Unity's render thread.
This supports investigating a consumer-owned renderer; it does not establish the object lifetime or active context of Unity's separate compiler/draw callbacks.

Before such an integration can service a converted draw, the consumer must establish:

- **Program identity:** bind the exact artifact/report, pass, selected keyword/tier cohort, stage bytes and class linkage to the actual native object. Keep the creation provenance and a typed owned reference continuously alive. Names, byte observations followed by pointer equality, and an unretained address do not establish this association.
- **Device and context:** establish the same live device generation for every shader, resource and context. [`GetDevice`](https://learn.microsoft.com/en-us/windows/win32/api/d3d11/nf-d3d11-id3d11devicechild-getdevice) and [`GetType`](https://learn.microsoft.com/en-us/windows/win32/api/d3d11/nf-d3d11-id3d11devicecontext-gettype) can check typed interfaces, but cannot identify which context records another callback's draw. Device replacement invalidates registrations. Immediate-context access alone does not qualify deferred/native graphics-job execution.
- **Scheduling:** own the exact bind, draw and restoration interval on that context, with an explicit thread and command-list lifetime. Exclude interleaved or nested unowned draws. A failed check must prevent the consumer-owned draw; a notification about an already queued Unity draw is not a cancellation facility.
- **Inputs and dispatch:** provide every reported original constant-buffer view, accessible byte, resource/sampler view, producer epoch, vertex/index input and instance/base association. Preserve full viewport/depth/scissor/sample mapping and the complete linked stage pipeline. Metadata sizes, current-camera defaults and a successful offline `Plan.ContainsDraw` check do not supply these native facts.
- **Lifetime and restoration:** retain borrowed resources and submitted command data until their actual consumption ends. Save and restore every changed binding/state, including the viewport count and all six viewport fields; release only owned references. Cancellation, unregistration and device loss must invalidate future draws while draining existing ownership.

The installed Unity 6000.3.13 compiler-access header does not define the type, lifetime or ownership of a pre-populated `outputBinaryShader` value for the 6000.3.19 player.
Do not call COM methods through that opaque value without an authoritative contract.
Typed stage getters can acquire their own references, but do not recover the missing bytecode-to-object provenance.
Consumer-owned creation avoids that particular gap only for the objects and draws the consumer actually owns; it does not recover absent legacy input producers.

The existing preview supplies neither that complete producer nor that execution contract. Native admission stays disabled until those prerequisites and target-runtime positive/failure/restoration checks are satisfied.

### Experimental owned multipass

The default constructor still rejects `PassScheduling`. An explicit opt-in adds a bounded non-XR route:

```csharp
var runtime = new LegacyShaderRuntime(reservedRenderingLayerBit,
    nativeResources: null, enableOwnedUnlitMultipass: true);
```

This route submits both original passes for each qualifying object. It uses the original mesh and owned material copies, not replacement shaders or rebuilt geometry.
It suppresses stock draws only on its scheduled renderers through `forceRenderingOff`.
Disposal restores that owned suppression, material slots, and reserved layer bits.
Do not change a scheduled renderer's mesh, material identity, or suppression flag before unregistering it.

The supported shader profile has one subshader with two untagged vertex/fragment passes.
Its only services are the material marker and `_ShaderConversion_LegacyUnityPerFrame_368`.
The profile permits original material properties and object transforms, but no native lighting, probes, or geometry stages.
Names never select this route. Native pass metadata and the caller's serialized shader identity mapping must agree with the report.

The caller must provide an isolated base Game camera with a 2D RenderTexture.
The camera must have XR and occlusion culling disabled, default transparency sorting, and no other active renderer features.
Only registered geometry can enter its visible layers. All transparent geometry must use this scheduler.
Other active cameras must exclude the scheduled renderer layers. The adapter does not modify other cameras or disable renderer features.

Each scheduled object must have one MeshRenderer, one material slot, and one original submesh.
Static batching, LOD groups, sorting groups, custom sorting priorities, and renderer property blocks are unsupported.
Renderer-specific additional vertex streams and Enlighten vertex streams must be absent. `ShadowsOnly` renderers are rejected.
The scheduler tests original renderer bounds against the camera's `cullingMatrix` before submitting draws.
Per-layer cull distances must all be zero, and spherical layer culling must be disabled.
The scheduler preserves ascending render-queue order, then sorts transparent bounds centers back-to-front.
It resolves equal distances by renderer instance ID and submits pass 0 followed by pass 1 for each object.
This is an explicit owned schedule, not proof of exact BiRP sorting parity.

The camera and ownership guards run before recording and before drawing.
A failed guard prevents service readiness and reports the cause through `Error` and `GetDiagnostics()`.
Restore the required camera configuration, or unregister before changing object identities.
`OwnedMultipassDrawSubmissions` counts queued draw commands. It does not prove native suppression, GPU program selection, or correct pixels.
Managed checks cover the report and guard logic. Native Unity rendering and VR integration remain unverified.

### Experimental original-MONO SPI profile

This profile permits a bounded native qualification attempt. It is not general admission and does not change preview behavior.
Existing constructors and `PreviewShaderCompatibility.Prepare` still reject `MonoToSpiNativeBinding` and `Native2021` requirements.
The backend retains those requirements and partial-output status. The new `ShaderConversionReport.MonoToSpi` descriptor adds immutable facts, not converted asset bytes.
Only the validated backend rule creates it. Older reports without the descriptor cannot opt in.
Reports without the new `VertexInputs` facts also cannot opt in. An unqualified input contract does not reject backend conversion.

```csharp
var runtime = new LegacyShaderRuntime(reservedBit,
    MonoToSpiRuntimeProfile.ExperimentalOriginalMono2019_3Sm4ForwardBaseSpi);
if (!runtime.CanSupport(result, out var reason))
    throw new NotSupportedException(reason);
var attachment = runtime.Attach(camera);
var registration = runtime.Register(clone, result,
    new Dictionary<Shader, ShaderConversionReport> { [nativeShader] = result.Shaders[0] });
// Later, on the creating thread and outside all rendering callbacks:
registration.Dispose();
attachment.Dispose();
runtime.Dispose();
```

`nativeShader` must be the clone's actual Shader with a consumer-established report association.
The mapping is required even for complete output. Names, hashes, load order and matching report shapes do not establish identity.
The runtime accepts one converted report and one registration. It cannot share other service profiles.

The initial contract requires original-MONO Unity 2019.3 metadata and matched SM4 selectors.
The static vertex program uses native `UnityPerDraw` at cb0 with 176 bytes.
It uses native `UnityStereoViewBuffer` at cb1 with 1056 bytes and two VP matrices at byte 512.
The unchanged fragment program uses only material resources and has no discard.
The single authored ForwardBase pass at 0/0 must have fixed opaque raster state, without blending, alpha-to-coverage, stencil effects or lighting.
SM5, 160-byte per-draw buffers, alternate registers, aliases, other requirements and multipass remain closed.

Every added VS feature variant must have the qualified original input ABI, not just the currently selected material variant:
float `POSITION0.xyz` at v0 and `TEXCOORD0.xy` at v2, each with signature mask xyzw and exact declaration/read masks xyz and xy.
The original ISGN UsedMask must equal the consumed mask calculated by Core's existing executable-read validation.
An original float `COLOR0` at v1 with zero UsedMask, no declaration and no actual reads is allowed but does not require a mesh COLOR channel.
Consumed COLOR, other semantics, component types, registers or masks remain unqualified, even when the mesh supplies them.
The copied original `m_Channels` must contain exactly signed-byte pairs `(source 0, target 0)` and `(source 4, target 5)`, with signed Int32 source map `25`.
This tuple and its signature/read facts pin the experimental ABI established by the original native binding proof.
They are not shader-name/hash admission keys or a general interpretation of Unity's target codes.

The native mesh must have exactly two attributes in one stream: Float32 POSITION with 3 components at byte 0,
and Float16 UV0 with 2 components at byte 12, both in stream 0 with stride 16 bytes.
Missing POSITION/UV0, insufficient components, Float32 UV, extra attributes, other streams, offsets or strides reject registration before material allocation or routing-bit mutation.
The same guard runs during live source checks. It uses public mesh metadata queries, not vertex data reads, so it does not require `isReadable`.
The adapter never changes mesh data, readability, channel mapping or original DXBC. These new native query calls remain unverified on the target runtime.

The clone must contain exactly one non-static MeshRenderer, one triangle submesh and one non-instanced material.
Property blocks, extra streams, batching, GPU Resident Drawer, LOD/sorting groups, custom sorting and lightmaps are excluded.
The adapter keeps the original material array, mesh, transforms and renderer visibility state unchanged.
It adds only its reserved rendering-layer bit. A private copy retains the same Shader and adds only the compatibility marker.
Keep the compatibility marker disabled globally. The adapter rejects observed global enabling and never toggles it.
The existing renderer feature supplies that copy through `DrawingSettings.overrideMaterial`, only for the owned opaque renderer list.
It does not upload engine buffers, set stereo keywords, change eye counts or issue direct mesh draws.

The host must be the pinned release Windows Player with vertex-stage array-index support, D3D11, RenderGraph and Forward rendering without depth priming.
The attached Game base camera must have no overlay stack. Its renderer must contain only the owned feature.
Other active scene cameras cannot see the clone's GameObject layer. The caller sets visibility and reserves the exclusive routing bit.
The adapter does not change cameras, culling masks, pipeline assets or global VR state.

Each camera render has a new epoch, an identifier for that render.
Recording and execution both require actual single-pass XR, two views and valid two-slice Texture2DArray color/depth attachments.
Unsupported camera/XR states skip the owned draw and clear readiness. Recovery requires a fresh valid epoch.
Before each draw, the adapter compares material properties, keywords, queue, pass state, texture identities and native mesh layout.
It also compares live material content CRC values captured during registration. These values are change checks, not identity or admission keys.
A source change permanently invalidates that registration. Dispose and re-register instead of drawing a stale copy.
A foreign replacement array is never overwritten.

`IsReady` reports observed owned-list scheduling in a closed camera epoch, with a one-frame allowance.
It clears on observed invalid state and checks live ownership when read.
`Error` supplies a waiting, suspended or invalid-source reason. Diagnostics include the epoch, generation and open CPU scopes.
An empty list, callback or counter does not prove native executable selection, buffer binding, context submission after an unrelated graph failure, or a correct image.
The draw-local copy protects foreign views from the marker. It does not prevent arbitrary external draw commands.

Keep the root, mesh, original material, Shader, textures, bundle and dependencies alive until registration disposal succeeds.
Keep borrowed asset contents and the registered renderer/material/mesh associations immutable.
Native transforms and renderer activity remain consumer-owned. The adapter does not change them.
Public layout and identity checks do not detect arbitrary changes to GPU buffer or texture bytes.
Call every mutation and disposal on the creating thread, outside rendering callbacks.
The adapter guards known camera, context and graph callbacks. It rejects an open or unknown scope before teardown and retains ownership.
Public event order cannot prove that all foreign end-context subscribers returned. The outside-callback rule remains the caller's obligation.
Successful disposal invalidates future generations, removes only the added bit and calls ordinary `Object.Destroy` on the private material.
It does not wait for GPU idle. There are no stop/quiescence APIs, fence passes, delays, global waits or readback callbacks in this route.

Diagnostic readback resources have separate owners. Keep their sources and destination storage alive through request completion.
Copy successful readback data while valid. A readback error is not a completion witness or a valid image.
Do not unload a bundle or its dependencies while another clone, CPU draw producer or readback still uses its assets.
Actual override binding, XR transitions, ordinary disposal, source unload and independent readback ordering remain unqualified until a bounded native pilot succeeds.

### Experimental original-content load-only ownership

Optional phase diagnostics use `OriginalContentDiagnostics` and the constructor
`OriginalContentLoader(workspace, trustedAnchor, diagnostics, maximumConcurrentLeases)`.
Existing constructors perform no diagnostic I/O. The diagnostic object belongs to one loader.
Use it on the creating Unity main thread, outside rendering callbacks.
Do not reenter loader or lease APIs from its callback.

The callback receives exact lease, archive, member, role, native path, dependency order, and signed getter IDs.
It must persist and flush each important record before it returns.
`issue` precedes the native call. `owned` follows storage of the returned handle.
Neither record means that asynchronous work completed.
`completed` follows the existing terminal poll or completed cleanup operation.
Archive unmount and cached-file close also expose entry and return around `JobHandle.Complete()`.
Only the first poll entry, first pending state, and terminal state are recorded.
Repeated unchanged pending polls produce no records. A crash prefix cannot identify the exact last poll.

The first callback exception remains in `OriginalContentDiagnostics.Error`.
It does not replace `LoadError` or `CleanupError`.
The loader refuses further acquisition and getters at safe boundaries and continues ordered cleanup through `Pump()`.
An initial diagnostic failure therefore refuses native acquisition.
A failure after acquisition never interrupts handle storage or gives up ownership.
Keep the sink and host alive until ownership drains. A retained diagnostic error invalidates diagnostic success.
Synchronous flushing changes timing. Offline checks do not qualify native loading, crash durability, or race behavior.

`Experimental.OriginalDependencies` owns the content files from a released original archive pair.
A lease holds the files and native handles until release completes.
This API permits controlled loading for a proof host, not renderer registration or production preview admission.
`OriginalDependencyConversionResult.RuntimeAdmissionAllowed` remains false.
All existing renderer, dependency, stereo, and Font guards remain unchanged.
The caller remains responsible for script behavior, fonts and unsupported Shaders.

#### Separate unadmitted-graph qualification

`OriginalGraphLoadQualificationPlan.Create(graph, consumerMemberId, containerAddress, limits)` accepts a complete `OriginalUnadmittedShaderGraphResult` from `ConvertUnadmitted`.
`OriginalContentLoader.BeginQualificationLoad(plan, cancellationToken, whenLoaded, maximumLoadPolls)` starts its separate experimental load-only lease.
The caller needs a separate live-run release before the loader can perform native operations.
This route does not permit rendering, spawning, registration, dependency execution, or whole-asset recovery.

The graph remains offline and unadmitted. Neither API changes `RuntimeAdmissionAllowed`, certifies source history, or fulfills `SupportContract`.
The ordinary `OriginalContentLoadPlan.Create` and `BeginLoad` APIs do not accept a graph or its qualification plan.
`LegacyShaderRuntime` does not accept either graph type. Its existing guards remain unchanged.

The factory copies both artifact buffers once. It makes sure that complete member and object receipts agree with those copies.
It also compares every stored pointer, external ordinal and nonempty stream with the final bytes.
Every required Shader needs its original complete conversion report and matching output identity.
Retained and excluded Shaders remain raw objects, not supported or recovered Shaders.
The factory uses no Shader name, known asset ID, or hash allowlist to select the route.

At graph preparation time, consumers may opt into `OriginalDependencyConversionOptions.PreserveIsolatedProgramlessShaders`.
An unnamed D3D11 Shader with no stored programs, subshaders, or fallback is eligible only if its verified references are local catalog or preload entries.
An actual Material or Shader dependency keeps the original strict requirement.
The result retains the raw object and its address and reports `OriginalGraphShaderRecord.LocalHoldReason`.
This is not a Shader replacement or permission to load or draw the held address.

The qualification plan exposes snapshot hashes, exact container identity, mount prefixes, and ordered dependency keys.
It keeps no caller-owned artifact buffer or mutable report for later loading.
Later edits to the graph cannot change an existing plan. Edits before creation fail the receipt and hash checks.
Keep all inputs stable during the synchronous factory call. Creation stages no files and calls no native API.

Both routes use the same private snapshot and native lifetime owner, described below.
`GetObject` keeps the signed PathID. `GetPrefab` reads only the exact selected original container GameObject.
A qualification lease permits observation of these source objects, not creation of instances or rendering.
Continue `Pump` after cancellation or `Dispose` until ownership drains. Pending native work retains its handles, dependencies and staged bytes.
Files unload in reverse load order before archives unmount and the fresh lease namespaces disappear.

#### Released-pair loading and shared lifetime rules

`OriginalContentLoadPlan.Create` takes the actual conversion result and an exact original `m_Container` address.
It snapshots the mutable archive bytes and makes sure that release hashes, complete membership, object classes, streams, and external ordinals agree.
The bounded final-archive reader and shared-content projection accept the backend writer's UnityFS6–8 flags64/67/194/195 and UnityFS7–8 flags579 conventions.
The original directory compression and position are retained; flags579 data padding must be zero and aligned to sixteen bytes.
Each data block is at most 128 KiB and uses raw, LZ4 or LZ4HC storage.
Raw directories and blocks require equal packed and expanded lengths.
UnityFS7–8 header padding must also be zero and aligned to sixteen bytes.
Existing member order, payload hashes, block limits and expanded-byte budgets remain enforced.
This format support supplies no shader input, capture producer, pass scheduler or runtime admission.
It derives the dependency array from those receipts.
The loader never supplies `ContentFile.GlobalTableDependency` or adds a slot for a host resource.
Every shared serialized member loads before every consumer serialized member.
Each consumer receives only its own external-table order.

The supported topology has a consumer archive and, when required, a shared archive.
Shared files are dependency-free. Consumer files can reference those shared files.
The loader requires zero-GUID, type-zero relative external paths and safe relative stream joins.
Consumer `m_StreamData.path` owners must match the exact embedded class/type pair for Texture2D, Mesh, Cubemap, or Texture2DArray.
AudioClip (83) requires its authentic root `StreamedResource` at `m_Resource`; VideoClip (329) requires `m_ExternalResources`, each with a string `m_Source` and UInt64 offset/length fields.
The complete typed `m_Resource.m_Source` or `m_ExternalResources.m_Source` receipt retains codec/settings and range bytes; its wire length must fit the bounded UInt32 resource profile.
Their object identities, path joins, ranges and stream hashes must match the conversion receipts.
Final inspection includes AudioClip and VideoClip resource declarations, including empty ones, and validates their exact typed receipt before retaining each resource's native read-cache key.
It preserves all opaque members and stream bytes without loading them as serialized files.
It rejects unsupported topology before staging files or allocating native handles.
Each mounted archive needs a prefix from a verified address receipt or an explicit
backend mount contract. An empty shared archive needs no prefix and is never mounted. The plan reads the owning GameObject's signed PathID from the original container address.

Use a persistent host on the Unity main thread, outside rendering callbacks:

```csharp
using ShaderConversion.Unity.Experimental.OriginalDependencies;

// Create accepts a real released OriginalDependencyConversionResult.
var plan = OriginalContentLoadPlan.Create(result,
    consumerMemberId, prefabContainerAddress);
var loader = new OriginalContentLoader(absoluteExistingOwnedWorkspace);
var lease = loader.BeginLoad(plan, requestCancellation);

// The persistent host's independent Update calls loader.Pump() once per frame.
// A caller coroutine can wait without owning or driving native cleanup.
yield return lease.WaitForLoad(maximumFrames: 600);
var originalPrefab = lease.GetPrefab();
var originalObject = lease.GetObject(knownMemberId, knownSignedPathId);

// Observe original objects through public APIs. Do not destroy source objects.
// Destroy any caller-created instances before release.
// Wait for deferred Object.Destroy to finish before releasing their source files.
lease.Release();
// Keep the independent host alive and pumping until lease.IsReleased.
// CleanupBlocked retains ownership. Read CleanupError before RetryCleanup().
loader.Dispose();
// Dispose requests release. Keep pumping until !loader.HasOutstandingOwnership.
```

The native Windows Unity6000.3.19f1 backend temporarily refuses a verified legacy
AnimationClip v6 `StreamedClip` v1 UInt32 inline array spanning more than its
sixteen 2 MiB cache pages, including the array count header. This managed preflight
runs on the immutable final plan before lease acquisition or staging and checks
only members that the lease will load as ContentFiles. It preserves every source
object and byte and reports `NotSupportedException`; it does not migrate clips.
Other engine profiles and other valid clip layouts retain their existing behavior.
Check native clip compatibility and cache use for parent reads and other retained pages separately.

Prepared graph publication moves legacy Texture2DArray v2 image payloads that span
more than sixteen reader pages into owned resource streams. The native copy keeps
the object identity, format, dimensions and image bytes. Its CPU-readable flag
is cleared because the legacy streamed layout can expose an invalid CPU pixel
view. The source bundle keeps the original texture and its readability.

The workspace must exist outside the running game's installation tree, without symlink ancestors.
The existing `OriginalContentLoader(workspaceDirectory, maximumConcurrentLeases)` constructor checks ancestors through the filesystem root.
For caller-verified filesystem mappings, explicitly opt in with
`new OriginalContentLoader(workspaceDirectory, trustedWorkspaceAnchor, maximumConcurrentLeases: 8)`.
The anchor must be an existing absolute directory, with the workspace equal to it or component-contained beneath it.
The loader checks the workspace, intervening directories and anchor for symlinks or reparse points, then stops.
It never inspects ancestors above that anchor. The caller must verify and trust the anchor's physical location and parents,
and ensure that the anchor does not alias the game's installation tree; the existing running-game path guard still applies.
Null, relative, missing, outside-anchor and linked paths reject with the offending path in the diagnostic.
The same owner boundary is checked before staging and before owned cleanup.
A detected cleanup path swap sets `CleanupBlocked` before further native or file release; restore the trusted path before `RetryCleanup()`.
These checks are not atomic path-swap protection (TOCTOU) and do not provide confinement against an adversary.
The loader creates one unique child directory and writes only its two snapshotted archives there.
Each lease creates fresh alphanumeric namespaces named `OcS` and `OcC` plus thirteen isolation characters.
The native backend rejects an existing namespace instead of claiming or deleting it.
Mounted addresses use `ns:/<fresh namespace>/<plan mount prefix>/<exact member name>`.
Fresh namespace names do not change the relative payload references.
Absolute embedded namespace paths reject rather than receive a silent payload edit.

`GetObject(memberId, signedPathId)` calls the public getter on that exact owning `ContentFile`.
It preserves signed IDs through an unchecked conversion to `ulong`.
`GetPrefab()` uses only the plan's original local container entry.
Both getters reject loading, canceled, releasing, blocked, and released leases.
A null script wrapper does not prove recovery of its original behavior.
The loader does not replace Shaders, edit source objects, create streams, or change global builtin resolution.

Cancellation, loading poll limits, callback exceptions, and caller coroutine disposal request deferred cleanup.
After successful loading, cancel the request only after its caller-created instances and other borrowed asset users are gone.
Cancellation requests release, so it has the same ownership precondition as `Release()`.
Each `Pump` call polls bounded work without blocking the main thread.
Native operations cannot be assumed complete after a managed timeout.
The owner waits for terminal loads, unloads consumers before dependencies, and drains archive unmount jobs.
Before deleting staged bytes, it also closes the cached file handles for its exact owned archive paths and drains those close jobs.
Unity's asynchronous reader can cache open files after their archive mounts are removed.
The loader uses `AsyncReadManager.CloseCachedFileAsync` for these paths, not a global cache flush or a replacement archive.
It does not use this API to close caller-owned `FileHandle` instances from `OpenFileAsync`.
Only complete cleanup of the owned native operations, namespaces and staging permits the `Released` state.
The owner retains pending handles, dependencies, namespaces, and bytes for as long as their release remains pending.
A cleanup exception sets `CleanupBlocked`, preserves the remaining ownership, and exposes `CleanupError`.
`RetryCleanup()` resumes at the retained boundary without reissuing an acquired unload, unmount or cached-file close operation.
`OwnedCachedFileCloseCount` reports retained close jobs, including jobs whose completion poll failed.
`OwnedStagedFileCount` reports owned path records until directory removal succeeds, not the number of files currently visible on disk.
Zero content-file, archive and namespace counts do not establish complete release. Use `IsReleased` and `HasOutstandingOwnership` for that decision.
Public namespace enumeration includes pending and failed content files.
If a native call acquires an unexpected file without returning its handle, cleanup blocks before it unloads any dependency or unmounts an archive.
The owner reports that unresolved API outcome instead of inventing an ownership receipt or deleting live bytes.
Do not destroy or disable the pumping host while ownership remains outstanding.
Do not let another component unload these source files or change their owned namespace or staging directory.

The cached-file close contract is documented in the
[Unity 6000.3 API reference](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Unity.IO.LowLevel.Unsafe.AsyncReadManager.CloseCachedFileAsync.html).
Archive unmount completion alone does not establish that all operating-system file handles closed.

## Specialized inputs and renderer ownership

The explicit `ReadSinglePassNativeInputFamily` diagnostic covers the complete structural2019.3 single-ForwardBase1120-byte profile.
It checks the exact converted member/report and every stored local Material owner's absent unexposed values, then resolves the original Material's current local/global selectors.
It uses the unchanged exact named native float/vector and texture getters, including current texture absence, and `Shader.GetGlobalVectorArray` only for the proved Float32x4[5] array at byte48.
Missing or differently sized arrays reject; no colors, fog ratios, textures or padding values are reconstructed as original inputs.
Refresh and submission validate current native state.
Default registration and XR remain guarded; original providers, full buffer bits and appearance parity are unfulfilled.

`ReadNativePanoramicDiagnostic` explicitly admits the complete qualified 2018.1 panoramic source/converted cohort for static-mesh FPFC diagnostics.
It verifies the exact native Bool32/Int32 field packing, authored property types, local Texture2D owners and absence of saved HDR overrides.
The refreshed owned Material retains its whole native `$Globals112` group and source texture identity; no private buffer, numeric casts, Boolean normalization or guessed HDR coefficients are used.
Default `Read` remains strict.
Native construction, refresh and submission revalidate the distinct `Panoramic112` profile.
Original appearance and native buffer words require separate target-player evidence; this does not qualify VR or dynamic renderer families.

Explicit material camera-pass diagnostics also support the exact converted `UnityStereoViewBuffer1056` Float32 4×4 arrays: `unity_StereoMatrixP[2]` at byte 0, `unity_StereoCameraInvProjection[2]` at byte 128 and `unity_StereoMatrixInvV[2]` at byte 384.
They require stored-owner absence proof and no current authored override.
Projection uses the pinned RenderGraph camera getter with current jitter and target flip; inverse camera projection uses the inverse of the current raw camera projection, before the GPU target flip.
Inverse view uses the same validated current view.
Two-eye SPI supplies the matching value for each current native eye; single-view preview duplicates its current view into both entries.
Other offsets/types, unconverted source banks and ordinary-reader admission remain unchanged.
This preview input mapping does not prove original appearance parity.

When a shader's whole-graph fallback needs unresolved original buffers, the converter can retain typed camera inputs for independently qualified untagged or ForwardBase passes.
Unsupported passes retain their original-buffer fallback and unmet runtime requirements; pass order, programs, selectors and render state stay attached to their original passes.
An unsupported camera layout falls back without partial typed changes.
The inverse-projection mapping requires a matched Core, backend and Unity adapter deployment; update all preview binaries together.
The older adapter rejects the new matrix bank in this explicit material route, but there is no general backend/adapter version handshake.

Retained typed native material groups can use reported external Float32x4 arrays through a borrowed `INativeShaderResources` provider.
Resolve the family with `ResolveNativeGlobalArrays` and an exact stored Material owner (or its checked tint-copy witness), then supply the provider to the runtime.
Registration validates the complete native requirements; graph recording, input execution and draw submission verify the actual camera and current producer frame.
The refreshed Material retains its whole native group.
Saved or live Material array overrides, explicit constant-buffer bindings and renderer property blocks reject.
This route is limited to static FPFC MeshRenderers; it supplies no replacement array values and does not qualify XR.

The explicit trail-only native-particle diagnostic also accepts authored `ParticleSystemRenderMode.None` emitters whose Trails module is already enabled.
Unity documents this mode as suppressing particle bodies while retaining trails.
The exact original dormant body slot0 stays unchanged, including a genuinely null slot when slot1 is the sole converted route; active body slots still require a real Material and Shader.
Only trail slot1 receives an owned converted Material and viewer binding.
Null-body registration and refresh pin the actual null getter, emitter identity and registered-root ownership; destroyed Unity-object wrappers do not count as an absent Material.
`TrailPassSubmissions` reports the existing per-pass queue and upload counters without changing native trail generation.
Its complete original slot array, simulation/modules, GPU-instancing setting and native trail geometry remain intact.
The active trail requires the exact matrix-only `UnityPerDraw160/176` prefix with ObjectToWorld at byte0 and optional WorldToObject at byte64, native vertex streams as declared, and the existing no-shadows/probes/custom-sorting constraints.
One resolved ForwardBase material cohort can use the same native geometry and matrices with its qualified current-camera inputs.
Active trail capture, original instance banks and unqualified depth or viewport inputs remain rejected; a capture used only by the dormant body does not draw.
A retained ShadowCaster pass is deferred only while casting and receiving are disabled; RendererList selects ForwardBase.
Mode/trail state, active streams, material identities and GPU setting are checked through lifetime and only owned copies are restored.
No synthetic geometry, default trail material or trail enabling is supplied; this profile remains outside the native XR evidence reported here.

An authored ForwardBase trail can retain complete native Material groups through `ReadNativeForwardBaseTrailMaterialGroupsFamily` and `WithNativeForwardBaseTrailMaterialGroups`.
Every original feature cohort must prove the same typed group ABI and matrix-only draw prefix, without object instancing, depth, capture or another producer.
Resolve exact native Material/Shader getters before composition and retain them through release.
The consumer closes every Shader use to source-proven unused body0 and enabled native trail1 before moving this route out of legacy registration.
Original renderer property blocks keep native precedence; no group values, source flags or pass tags are replaced.
Existing native trail stream, selector, role and resource lifetime guards remain required.
Metadata qualification does not establish target-player delivery or rendered parity.

A metadata-driven converted MONO/SPI report with a sole untagged ordinary primary pass can use that trail route through an explicit private scheduling derivative.
VertexConversions-only and service-free reports bypass this derivative unchanged; their existing routes remain responsible for admission.
`PreviewNativeSchedulingArtifact` adds a private Shader object with a deterministic private name and controlled pass `LightMode`.
Each original Shader, name, Material, object identity and PPtr stays byte-identical, so stock companions keep their original Shader.
The authored logical LightMode stays empty in input contracts.
Immutable receipts identify the original and added Shader IDs, names and Shader/pass hashes.
Reversing only the private names and added tag must recover the source Shader bytes, preserving DXBC, selectors, properties, render state and pass counts.
The typed `OriginalNativeSchedulingPreviewPlan` supplies an exact member/PathID getter for the added object through the retained lease.
Standalone and separate legacy-consumer loaders cannot supply that getter and remain unsupported for this derivative.
Original bundles and the pure converter are unchanged.

Only qualified None-mode trail slots select the added Shader on owned Material copies.
`PreviewNativeSchedulingHandoff` pins those original emitter and Material identities before legacy registration.
Because body0 is dormant and trail1 is the only active slot, only those exact renderer owners bypass legacy copying; shared Shader/Material users on other renderers keep their original registration order and legacy copies.
Every handed-off emitter must then obtain an applied controlled trail draw.
A selected private profile with no draw rejects and both registrations are disposed; load/readiness alone cannot qualify the route.
Other consumers of the same original Shader or Material retain their established routes.
Exact local stored/native Material ownership and absence of stored disabled-pass entries are required.
Registration and every submission check that the added Shader's complete live scene consumer closure, including inactive renderers, consists only of exact owned trail slots below their registered roots.
Changed emitter, Material, Shader or ancestry, ambiguous disabled-pass state and raw unqualified untagged native routes reject.
RendererList selects the private tag and existing reserved rendering-layer bit; ordinary stock URP pass tags cannot select the private pass.
GameObject layers, camera masks, source Materials, simulation, geometry, streams, GPU flags and Animators remain unchanged.
Detaching retires registrations containing private scheduling copies; ForwardBase routes retain their existing behavior.
Native execution and GPU delivery require separate qualification.

Use the separate `CreateBillboardBodyAndTrail` artifact API for a source-qualified Billboard emitter with body slot0 and enabled trail slot1.
Its receipts carry the distinct `BillboardBodyAndTrail` owner kind and reserved pass tag.
Read each sole untagged pass with `ReadBillboardParticleBodyTrailFeatureFamily`.
An ordinary single `ForwardBase` companion can instead use `ReadBillboardParticleBodyTrailCompanionFeatureFamily`; it retains its authored pass tag and requires the other slot's private receipt.
Resolve both slots through their exact owners and effective feature contracts before registration.
The complete stored-program proof may retain a serialized instancing capability flag when it proves that no object-instanced execution path exists; source streams and actual renderer mode remain guarded.
`PreviewNativeSchedulingHandoff.CreateCombined` composes disjoint owner sets with the existing None-mode trail handoff.
Each opaque or transparent phase admits one renderer list for the applicable source/private tags, with separate per-slot Material bindings.
Complete pair ownership, original queue ordering and shared-consumer closure remain required.
This route supplies no missing vertex stream or original object-instance data and does not admit a captured or multipass body, or a depth-consuming companion.

For an exact transparent pair, call `WithNativeTransparentBillboardOrder` on its handoff to retain a nonzero authored renderer order.
Supply the retained original prefab and its exact Instantiate origin getter.
The getter must return null after the source lease or origin association expires.
Both original Material queues must stay in the native transparent range.
The handoff checks source and clone order, sorting layer, priority, roots, Material owners and queues before registration.
The registration repeats those checks before native culling, upload and submission.
Observed drift latches rejection until disposal and a fresh owner.
Rejection changes no caller or source properties.
All old factories retain zero-order admission.
Sorting groups, custom layers, priorities, capture and consumed block overrides keep their existing guards.
The adapter changes no source order or input.
Unity's `CommonTransparent` RendererList supplies sorting within the existing phase.
Exact source-engine tie ordering and pixels require separate native evidence.


`TryReadNativeRendererAuthoredMaterialGroupsFamily` is a separate static composition for the sole ordinary camera pass already accepted by default `Read`.
It checks every stored feature cohort, exact source/added stage links, the complete exposed scalar/vector `$Globals` layout and canonical native object prefix.
Other authored passes, fallback and deferred services retain the default contract; this selected-pass proof does not establish whole-Shader authored-group coverage.
The strict authored-group readers remain unchanged.
Resolve with the actual local Material/Shader owning getter and any checked `_Color` copy, retaining both through release.
Use `NeedsNativeRendererPropertyBlocks` only to detect a consumed whole-renderer field behind an empty slot copy; it does not determine whether that slot is absent or explicitly empty.
Complete controlled static slot/submesh ownership, original properties/selectors, resources, render state and constant-buffer guards remain required.
Unity retains the complete group and effective block precedence; the adapter creates no replacement values.
On a recognized unique ordinary camera pass, source associations and complete authored-group eligibility are checked before the default reader.
Unsupported native-input groups return false; successful eligibility reuses its proof after the unchanged default reader confirms the same pass.
Other shapes retain their existing selection and rejection path.
Unsupported profiles return false, while malformed source/report associations reject.
Native group words and rendered delivery require target-player qualification.

`TryReadDiagnosticNativeMixedParticleMaterialGroupsFamily` separately retains complete mixed Float32 Material/global groups for an ordinary native Billboard camera cohort.
The graph converter may retain `$Globals` as well as `Props`; every selected stage keeps its complete original group extent, fields and binding, and compatible stage declarations must form the exact nonoverlapping selected union.
An optional `MonoToSpi` descriptor does not supply this authority: every selected typed stage independently replays the native conversion from its retained source, including the complete added metadata/binding envelope and every compatible original/generated physical-eye link.
Resolve through the exact stored Material/Shader getter.
The existing native camera-body registration owns a disabled-trail emitter and its complete original array, including a nonnull dormant trail slot.
Enabled trails require both independently source-certified native roles and their unchanged source streams, modules, alignment and private-tag consumer closure.
Hybrid MONO reports retain the source Material instancing capability only while its actual captured local/global selection remains the proved typed non-object-instanced cohort; Mesh execution and active object-instancing selectors stay unsupported.
Source GPU and Material flags remain unchanged.
Complete mixed roles may retain a defined native particle sort mode with an unchanged snapshot; existing nonmixed roles retain their earlier None policy and the body/trail RendererList sequence is unchanged.
Unity owns group values, padding, native global resolution and effective property-block precedence.
No field is read into a replacement buffer, and no AudioLink, camera-texture or historical producer is supplied.
The optional private-variant projection also checks this complete source policy independently of renderer eligibility and returns no derivative or native admission; missing owners or unsupported geometry retain their ordinary runtime blockers.
The old static and None-trail readers remain separate.
Native Material resolution, geometry/order and GPU words still require target-player qualification.

`NeedsNativeRendererAuthoredGroups` detects the same ambiguous whole-renderer block shape for consumed exposed fields in named Material groups such as `Props`.
It supplies presence information only.
Resolve the existing complete authored-group family, then use `RegisterWithNativeStaticMaterialGroups` with exact `MeshRenderer`/slot selections.
The runtime copies that table, validates source Materials and unchanged complete camera-pass identity, and applies it only to those static slots.
The existing Material-wide map remains the fallback for other static and particle consumers.
Source/getter, native layout, MPB precedence, resource and lifetime guards remain active; no numeric field is reconstructed.

The separate `PreserveFontRecords` graph policy does not admit font rendering.
For an exact source-proved TextMesh draw, create
`PreviewIgnoredTextRendererRegistration` before registering either shader runtime
and pass that owner through the corresponding typed registration overload. Keep
it alive until both runtimes release their registrations. It filters only its
exact owned renderers, including when a non-text renderer shares their Shader;
shared non-text users keep their existing conversion and input checks. Source
identity, component, slot or suppression drift rejects the owner before
culling. Authored text content, style, color, enabled state and child activity may
change while draws remain suppressed. Retire the caller-owned clone before disposing the text owner, which
restores only the suppression state it owns. The preview performs this ordering
on failure and normal cleanup. Other font closures and legacy consumer routes
without owning getters retain their existing rejection.

A source-null Shader on an unused particle body is a separate case from whole-renderer dormancy.
`PreviewNonParticipatingShaderInputs.SourceNullMaterialIdentity` requires proof of every incoming source Material use, exact source-to-clone renderer origins, original None mode, complete body0/trail1 slots and a qualified enabled native trail owner.
The runtime keys this exception by exact Material and renderer/body0 occurrence.
The observed native error Shader is retained only for drift checks and supplies no Shader identity or conversion report.
A participating/shared body, slot replacement, changed mode/module/streams or identity drift rejects before submission.
The absent body executable remains absent; trail scheduling and cleanup keep their independent requirements.

For an original None-mode emitter whose trail receives Material property-block inputs, resolve the strict authored-group family with its exact graph owner getter, then call `TryWithNativeAuthoredMaterialTrailScheduling` on that selected pass set.
A true result composes complete native Material-group retention with the exact private trail receipt.
Unity keeps control of whole-renderer and per-slot block precedence; the adapter neither reads block values nor uploads a replacement group.
Only properties whose every compiled occurrence belongs to a retained group receive this treatment.
State, resource, camera/private-buffer inputs and all constant-buffer overrides retain their guards.
An enabled source Material instancing flag is retained only when the receipt proves there are no executable object-instancing programs; the owned submission copy stays non-instanced.
False leaves the prior route available.
Registration still proves the original enabled slot1 trail, unused body0, source/copy/getter and Shader lineage, streams, capability, complete consumer closure and release lifetime.
The direct static APIs and ordinary trail path keep their existing contracts.

Report-validated Original2021 contracts can use that same trail-only diagnostic with the existing exact matrix prefix, current paired camera inputs and native geometry.
A resolved family must carry the recognized Original2021 selector guard.
Bindings require the exact stored/native Material owner, reject authored matrix properties and explicit Material/viewer `UnityPerDraw` overrides, and recheck those conditions before submission.
Private upload leaves the native per-draw group untouched.
Particle bodies, captures, depth/viewport inputs, original instance banks and per-emitter SH remain unsupported; attaching a selector does not grant generic global inputs.
`Original2021NativeTrailDiagnostic` records this route separately from native execution evidence.
Inactive emitters establish no trail-program execution.

The inactive-ShadowCaster rule also applies to ordinary billboard emitters while shadow casting and receiving remain disabled. The authored pass stays unchanged and unscheduled; material, stream and renderer-profile checks still apply.

Private-scheduled None-mode trail handoffs preserve a genuinely null dormant body0 through initial validation and applied-draw completion, using the same exact nullable-slot checks as the controlled trail state.

The same explicit FPFC particle route admits the `StarNest240` material family only with its one eligible ForwardBase pass, original six-pass order, Position/Normal/UV shader channels, and exact `UnityPerDraw160` ObjectToWorld/WorldToObject matrices at bytes0/64.
The observed World-aligned emitters retain Local simulation/scaling: a single triangle-mesh body with trails disabled, or None mode with authored trails enabled.
Actual body/trail streams must remain Position/Normal/Color/UV.
The native RendererList supplies geometry and both matrices; the owned Material retains the entire native240-byte material group.
No integer words, particle meshes, streams, emission settings or GPU-instancing flags are replaced.
Lifetime checks pin mesh identity, source slot ownership, consumed property blocks and original renderer settings.
`NativeStarNestParticles`, `NativeStarNestMeshId` and the existing `ParticleCount` diagnostics distinguish registration from an emitter that actually has particles.
Zero particles prove no visible mesh-body execution; target-player delivery and VR remain unverified until separately observed.
Other material families, including StarNest224 and cubemap profiles, remain excluded from this particle route.

A qualified None-mode trail also retains an ordinary source `Meta` pass without scheduling the editor baking role described by the [Unity 6.3 URP pass-tag contract](https://docs.unity3d.com/6000.3/Documentation/Manual/urp/urp-shaders/urp-shaderlab-pass-tags.html).
The exact typed source pass must be `Meta`; a retained native pass must also project to `Meta`, while the existing editor-only projection may omit it.
Other passes retain their existing camera and shadow guards.
This does not change Material selection, source programs, pass tables, emitter settings or input ownership.
Target-player trail rendering still requires separate verification.

The native billboard ForwardBase preview requires a typed matrix-only `UnityPerDraw160` prefix with ObjectToWorld at byte 0 and WorldToObject at byte 64.
RendererList selects ForwardBase; authored ForwardAdd and Meta passes remain preserved and unscheduled.

The exact `StarNest240` native material group can also compose with the existing explicit native-skinned FPFC route when the same single ForwardBase contract has ObjectToWorld/WorldToObject at bytes0/64 in `UnityPerDraw160`.
The skinned layout and authored-matrix-property guards still run independently.
Native `DrawRenderer` supplies the skinned geometry and matrices while the owned Material retains the entire 240-byte group.
Bone, root-bone, mesh and slot ownership stay unchanged; no geometry is baked and no static transform buffer replaces the native prefix.
`NativeStarNestSkinnedDraw` records this composition.
StarNest224, CubeHDR and other native material groups remain excluded from this skinned composition; target-player skinning and GPU delivery still need observation.

Native particle and skinned routes share one typed per-draw prefix matcher for the existing 160/176-byte schemas.
It retains each route’s required/optional fields and separate extent, pass, material, stream, alias and diagnostic guards; it changes no source buffer extent or shader instructions.
StarNest RendererList emitters retain their authored population limit without requiring a specific number.
Cherry’s separate one-particle direct-draw limit remains.
This matcher validates serialized layout, not compiled read confinement: the current ordinary UnityPerDraw converter branch does not attach readable-lane masks.
The ordinary176 skinned extension adds that program-level proof separately, tied to the exact report, pass, metadata and program hashes.
The exact 2021-player SPI-only append also certifies both preserved and added selected vertex/fragment programs against their composed common and parameter buffer bindings before selecting native skinned matrices.
Padding reads, dynamic addressing, unknown bindings and incomplete prefixes reject.
The proof is computed during preparation and reused during registration; it does not establish native GPU delivery.

The default metadata reader can also certify the existing native skinned `DrawRenderer` route for a triangle geometry-stage pass.
This requires one exact selected vertex/geometry/fragment cohort, complete source/added occurrence provenance, an unchanged canonical176 per-draw ABI in every stage, and compiled source and added reads confined to its named matrix fields.
The caller must select the explicit native skinned prefix option; the ordinary static geometry route stays unchanged.
The original shared mesh, skin weights, bind poses, root bone, bones and complete Material array remain resident and unchanged.
Registration checks the skin, source Shader/instancing identities, submesh count, root ownership, live bone identities and certificate before Cull and again before submission.

Source and applicable tint-original `UnityPerDraw` Material constant-buffer overrides reject before owned Material construction.
Owned-copy overrides reject before registration is applied.
All three handles are checked again before upload and submission; override values are never read or cleared.
If the caller clears the clone's owned stock-draw suppression, the adapter rejects and temporarily suppresses that clone until registration retirement.
Retirement restores the observed external false replacement if the adapter's temporary true suppression still remains; a later false caller replacement remains untouched.
No skin bake, source-property override, new pass, provider or geometry is supplied.
Native skinning through the selected geometry stage and both-eye GPU delivery still require target-player observation.

`TryReadSinglePassMaterialFeatureFamily` qualifies one ordinary camera pass with a complete original source report and distinct non-instanced material feature layouts.
It checks every observed cohort separately, retains exact source-stage links, requires stored local Material ownership and proves absence of saved values for unexposed inputs.
Native resolution guards every observed custom selector and an explicit `INSTANCING_ON=false` cohort when that selector exists; a missing cohort rejects.
A separate capability-only proof may retain an enabled source Material flag when every retained ordinary vertex/fragment pass, including unscheduled passes, has no object-instancing selector, source InstanceID declaration/input, instance bank or instancing/procedural flag.
Complete original/added program coverage, exact selector/model/tier/native-binding records, source/output executable hashes and linked source associations are required.
The source flag is snapshotted and revalidated through release, and the owned submission copy remains non-instanced.
This proof grants no additional pass scheduling or input producer; the existing one-pass topology predicates remain unchanged.
Original Material instancing capability stays unchanged while the owned static draw copy selects only the proven non-instanced programs.
Original arrays and base buffers stay preserved and unbound.
Current native paired camera inputs support the two-eye preview when the selected linked stages have no consumed original viewport requirement.
A source viewport provider is retained only when the connected fragment program reads `SV_Position.xy`; that `CurrentCameraViewport0` diagnostic remains single-view FPFC-only.
External texture absence remains absence, and original source producers remain unfulfilled.

Hybrid native-MONO discovery validates every retained source association and offers complete typed states.
Unsupported opaque states remain in the artifact and reject when selected.
A hybrid source accepted by the existing single-camera feature family keeps that resolver and receives no optional ordinary function-class derivative; class receipts do not carry its opaque source obligations or effective typed-cohort selection.
The complete family proof runs before that optional projection is declined, so missing or mismatched provenance still rejects.
A graph-owned native-field conversion can preserve a complete mixed Float32 `Props` group, including unexposed words, and emit typed paired camera metadata.
Such a group requires the separate exact-owner static or unchanged None-mode trail mixed-group family; ordinary associated-camera delivery cannot supply its unexposed values.
Before ordinary equivalent-variant discovery, the exact converted artifact and report must pass one of these existing complete mixed-group readers.
A qualifying source keeps that family and receives no ordinary private-Shader derivative, whose receipts cannot carry its native renderer/property-block policy.
All source/added program, complete group, stored owner, selector, slot, prefix and submission checks remain required; this supplies no values or new native admission.

Projected MONO conversion can preserve opaque instanced variants while producing typed native-field derivatives for proved non-instanced cohorts.
A fully typed graph can use the same complete proof without retaining an artificial opaque component.
`NativeMonoCohortData` records immutable source/added program and record associations and linked stages.
The reader validates complete coverage before selecting a cohort; an explicit effective `INSTANCING_ON=false` state and selected opposite-stage links are required.
Unsupported linked components, including deferred and shadow passes, retain their opaque source and producer obligations.
Qualification commits an entire connected stage component only after every stage and opposite-stage link passes; one unsupported stage leaves that whole component opaque.
A genuine typed primary camera component is required, and all-opaque candidates fall back to the prior route.
The original Material instancing capability remains unchanged and guarded through the registration lifetime.
This route does not provide object instance data or flatten structured buffers.

`ReadOriginal2021CameraCaptureFamily` composes a report-bound player-program family with the existing current-camera capture service only when the complete converted graph proves that the named target and its `_TexelSize` alias have no native Shader consumer.
The proof retains every required Shader/report payload and the exact source-to-derivative pass mapping.
It preserves the producer and complete selector guards; sampled targets still need an independent resource and UV contract.
This controlled preview API does not establish the original capture shape, publish host-global textures or waive reflection-probe and other input providers.
The existing capture APIs keep their prior restrictions.

An ordinary diagnostic viewer may borrow the optional AudioLink `_AudioTexture` global when the exact source Shader and stored Material prove the input is unexposed, unsaved and free of consumed ST/texel-size obligations.
Associate its stored native owners before registration.
A valid live Texture2D is retained by identity through submission; native absence remains optional.
Discovery leaves prior reader policy and owner sets unchanged when the certificate cannot be established.
No audio producer, pixel data, capture or depth input is supplied.

An experimental ordinary compiled `Float32x4` texture-size path reads the native Material vector even when it is absent from the ShaderLab property enumeration.
An assigned input requires its exact declared Texture2D property, live ordinary Texture2D identity and dimensions, and an available native vector.
A managed-null input can retain its declared Texture2D default when the serialized and native default tokens satisfy the existing equivalence rule, after `RequiresNativeTextureTexelSizeDefaultOwners` and `WithNativeMaterialOwners` authenticate the stored null/absent assignment through its owning-object getter and any checked color-copy witness.
The source, original owner and pass copy remain null; destroyed Texture wrappers do not qualify.
Both source and copy Shader declarations/default names, Material/Shader/resource identity and constant-buffer ownership remain checked through submission.
Consumed renderer property-block overrides keep their existing guards.
One source `Material.GetVector` snapshot supplies both eyes; copied sources must also preserve their original owner's implicit vector words.
No dimensions, Y sign, default texture pixels or vector values are reconstructed.
Explicit ShaderLab vectors retain their existing property path.

Complete native scalar/vector material groups can also retain ordinary cohorts wrapped in an original-instance report.
The selected cohort must have no instance stage, instance arrays or active object-instancing selector.
Exact stored Material ownership, full group metadata and source instancing capability remain required; the native group retains Float-backed integer words without a CPU encoding or substitute value.
Captures and texture producers keep their separate input contracts.

`TryReadOriginalSpiNativeGlobalsFamily` qualifies one unchanged original-SPI vertex/fragment camera pass with a complete Float32 scalar/vector `$Globals` layout and a consumed unexposed scalar or Float4 array.
`ResolveOriginalSpiNativeGlobals` requires the exact stored/native Material getter and optional checked tint witness.
The entire group stays on the native Material copy, preserving Material/global/default precedence and native empty array storage.
Source bindings, all feasible selector cohorts, group extent, array stride and stage links must match.
Explicit constant-buffer overrides, object-instancing paths and saved unexposed overrides do not qualify.
Other camera, texture, geometry and consumed property-block obligations remain unchanged.
This supplies no producer or array values; native delivery remains a separate runtime check.

`ReadOriginal2021NativeTrailFeatureFamily` selects a complete non-instanced player-program cohort while retaining every original selector, program and instance-bank obligation.
Resolve the exact stored Material through `ResolveOriginal2021Features`, then compose it with `WithOriginal2021NativeScheduling` and the source-bound private Shader receipt.
Registration retains the source Material instancing flag and validates it before queued draws; the controlled copy selects non-instanced execution.
The original emitter must remain in None mode with only its enabled trail slot scheduled.
Unity documents particle GPU instancing as requiring Mesh mode.
Registration snapshots the authored GPU-instancing flag and checks both that flag and the actual renderer mode before queued draws; it does not disable the setting.
The stripped game API need not expose `supportsMeshInstancing`, and no return value is inferred for that missing getter.
This proof is separate from the existing whole-Shader absence profile and supplies no original object-instance producer.


`PreviewConsumerSubshaderOwnership` is a separate ownership contract for unchanged consumer Shader objects in a tag-only identity derivative.
It does not implement or claim an owning signed member/PathID getter.
A host explicitly loads `OriginalSubshaderIdentityPreviewPlan` through `BeginControlledSharedDependencyIdentityPreviewLoad`, routes its exact consumer with `PreviewNativeConsumerArchive.Create`, and retains the physical staged bytes, native create/prefab/all-assets requests and shared lease.
Create the capability only after every request completes, passing an ownership callback that becomes false immediately on cancellation, release or owner failure.
The factory independently parses the complete selected prefab, requires local unambiguous Material/Shader associations and completed all-assets membership, and checks each selected identity receipt.
`WithConsumerSubshaderIdentity` associates a contract or Material pass set through this distinct capability.
Existing `WithSubshaderIdentity` getter requirements stay unchanged.

The host must destroy borrowed clones and release their registrations before consumer release.
Pending native requests cannot be canceled by deleting bytes.
Retain consumer ownership through unload and exact physical cached-file close, then release and pump the shared lease until native handles, mounts and staging drain.
`PreviewNativeConsumerReservation` reserves original serialized member identities across different derivatives and is released only after that full lifetime.
Consumer bindings, components, ancestry, receipt tags and loaded request owners are revalidated before Cull; relevant source bindings/ancestry and lifetime are also checked at queued submission.
Any changed owner latches rejection.
No source Sprite, renderer setting, geometry, animation, Material value, shader input or program is created or replaced.
This exploratory route does not qualify dependency/fallback execution, other derivatives or native pixels; the host owns native acceptance.

### Complete native-authored camera-pass families

The static SPI path can migrate a single fragment depth read to the current
camera array when the original stereo programs prove the eye, the projected
vertex and fragment programs link, and the final read uses that eye. The
private shader receives the current two-slice depth during the transparent
stage. A material override, an incompatible camera or an unproved array
index leaves this route unavailable. The depth-only exception to renderer
shadow checks requires a complete source without a shadow pass, lighting
dependency or shadow input.

A static shader with multiple `ForwardBase` passes can retain the base and
outline in their original order. The private copy may omit `ForwardAdd` and
`ShadowCaster` when the complete pass list is accounted for and there is
no named fallback or dependency. This is a degraded result. Omitting a
caster requires the original renderer to stay forced off, a complete
single-material draw list, and proof that the selected passes have no
shadow or lightmap inputs. The original shader and material are preserved.

Repeated records for the same selector count as one choice only when they
reference the same original program, produce byte-identical Unity programs,
and have identical serialized metadata apart from the appended program
index. The check runs during preparation. Conflicting records remain
ambiguous.

The runtime can supply per-eye projection, the URP main light and classic
scene probe coefficients to matching legacy layouts. A missing proxy-volume
texture is safe only when every relevant program guards the sample with
the volume-enable flag. The runtime binds a zeroed private volume buffer
and checks that the renderer still uses ordinary probes or has probes off.
A probe override, a lightmap or a property block overriding a camera-owned
input invalidates that decision. The slot guard ignores unrelated entries.

For a static pass retaining its original single-pass instanced programs, Unity
can supply the HDR decode vector paired with a cubemap. Preparation matches a
float4 named `<texture>_HDR` in `$Globals` to the selected Cube binding and
the authored texture property. The decode field must be absent from the
property declarations and all stored material values. Binding checks the
live texture dimension and original owner. Keep the original texture, sampler
and decode arithmetic together. Consumers do not supply decode coefficients.

The native-authored camera guard also accepts the standalone MONO-to-SPI texture/color profile through its sole `OriginalTextureColorDraw` obligation when the vertex/fragment variants include unchanged material-only fragments and the retained `$Globals` material group satisfies the existing complete native Material-group proof.
The original `_MainTex`, `_Color` and `_CustomColors` properties, Texture2D/sampler, mesh channels and full pass state remain guarded, and the conversion still rewrites only the view-projection binding to the native paired camera array.
No material values, textures, geometry or object producers are supplied, and target-player delivery still requires observation.

Prepared native-authored skinned groups can also retain absent non-Position mesh attributes through Unity's native `DrawRenderer` input binding when the selected contract carries a matching `PreviewNativeVertexInputInheritance` ABI certificate and the existing prepared skinned slot keeps the original renderer, shared Mesh, complete Material array, bones, weights and engine-owned object prefix.
The skinned slot receipt covers absent Normal, Tangent, Color and TexCoord0–3 inputs; Position and every other required service remain strict.
No geometry, vertex stream, matrix, normal, tangent, color or UV value is created, and diagnostics continue to report missing attributes.
Native delivery and both-eye appearance still require direct observation.

`ReadNativeAuthoredMultipassMaterialGroupsFamily` is a separate static-renderer family for two to eight ordinary camera passes when they cover the entire primary subshader in authored order.
Each pass must independently satisfy the existing complete native Material-group, original/added program, selector, canonical object-prefix and input-service proofs.
Resolution retains every selected pass and its state, queue and exact stored/native Material owner.
The existing one-pass readers keep their topology restrictions.

The preview can associate this family with an original serialized missing Tangent only through an exact source Renderer/MeshFilter/Mesh and Material-slot witness.
The serialized channel, packed Tangent data and external stream must all be absent; source-to-clone origins, native getters and unchanged mesh schema remain live through submission.
Every pass carries its original/selected-SPI input ABI certificate.
Unity owns the absent input in the existing native `DrawRenderer` submission; no stream or numeric value is generated.
Ordinary channel checks, DrawMesh, missing-Normal admission and property-block/constant-buffer precedence retain their existing guards.
Native owner resolution, all-pass delivery and both-eye appearance still require target-player verification; this metadata proof does not establish the missing input’s numeric value or source-engine equivalence.

### Retained legacy Float controls with compiled Int32 fields

`PreviewMaterialArtifactSnapshot.TryReadRetainedNativeMaterialGroupsFamily` is an explicit exploratory native static-renderer route.
It can retain an entire unchanged `$Globals` group when a compiled scalar Int32 field belongs to a serialized legacy Float property.
It does not read, cast, round, reinterpret or upload that field's value.
The ordinary report-based and authored-only readers keep their existing rejection rules.

Qualification requires one ordinary vertex/fragment camera pass, complete structural source/added occurrence receipts, byte-exact original/output material-group and object-prefix declarations and bindings, every selector cohort, and exact saved property-bank ownership.
The selected group keeps Unity's Material and property-block precedence.
Resolve through `ResolveRetainedNativeMaterialGroups` with independently mapped original Material and Shader PathIDs; immutable native Shader property metadata is checked at binding, and complete selected layouts, types and owner lifetime remain checked during submission.
A checked `_Color` copy retains its existing separate witness.

This grants no nullable-slot, capture, instancing, input-stream or external-value capability.
Static slot/submesh ownership, constant-buffer override absence, selectors and existing native draw guards still apply.
It supplies no numeric Int32 provider and does not establish native word or visual parity before target-player validation.

The optional `ReadXrNativeGlobalArrayMaterialFamily` route retains the complete original typed `$Globals` group for a separately qualified static XR selection.
It proves the ordinary source/added programs and unchanged native group bindings, the canonical object prefix, paired current view-bank layout, and absence of reads from the original singleton eye bank.
Exact stored/native Material getters and effective selectors remain live until release.
The route rejects property blocks, original constant-buffer overrides, mixed/native-companion slots, other renderer kinds and unsupported camera/resource layouts.

Existing `INativeShaderResources` implementations remain on their existing FPFC contract.
XR requires the optional `IXrNativeGlobalArrayResources` capability: the same original producer must supply view-invariant words with verified semantics and coordinate space, then pass exact current-camera/current-frame validation during recording and submission.
The runtime independently checks both physical views, paired SPI array targets and unchanged complete static geometry/Material slots.
No array values or new provider are created; native buffer and both-eye delivery require runtime verification.

`BeatSaberDirectionalLightSource` is a reusable implementation for the verified Beat Saber 1.45.3, 1.46.0 and matching 1.47.0 HMRendering directional arrays.
It has no Harmony dependency and installs no game hooks.
Create it on Unity's main thread, obtain its exact `CameraCallback`, and subscribe using the consuming mod's supported callback mechanism.
Use the value-based API in per-camera hooks.

1. In the prefix, save the `CallbackInvocation` returned by `BeginInvocation(actualProducer, actualCamera)`.
2. In the postfix, call `CompleteInvocation(state, actualOriginalRan)`, including when the game skipped the original.
3. In the finalizer, call `EndInvocation(state, originalException)` even on failure. Preserve the game's original exception.

Use the same verifier for all three calls. The outer call reuses one record, and each invocation carries its own generation. Nested callbacks use independent records. An expired or retired invocation cannot authorize a new camera. Avoid boxing the state in a per-frame hook.

Existing consumers can keep using `BeginCallback`, `CompleteCallback` and `EndCallback` together. That API allocates a distinct `CallbackObservation` object for each call. A skipped original cannot authorize a camera.

The source copies completed publications, retains authentic zeros, checks all 40 Float32 words in the two vector arrays and checks five more words if the shader reads `_DirectionalLightRadii`.
It caches the layout by immutable requirement identity.
Frame validation checks the current camera, publisher and global array contents against the completed callback.
It supplies neither missing legacy lighting banks nor native shader/resource-view admission.
Selection requires the existing exact compiled-read and native-binding proof for these game globals.
Unity/BiRP lighting, SH, reflection, shadow and fade have separate producers, which may include bundle-authored Unity Light components.
A mixed consumer retains every unfulfilled requirement; asset names or enabled keywords do not select this provider, and game arrays are never remapped into Unity-light fields.

After the callback subscription is live, pass the same borrowed source to the existing runtime:

```csharp
var source = new BeatSaberDirectionalLightSource();
var originalCallback = source.CameraCallback;
// Install the prefix/postfix/finalizer bridge described above on originalCallback.
var runtime = new PreviewMonoShaderRuntime(enableDiagnosticNativeInputs: true, nativeResources: source);
// Attach/register the already qualified original native-array family as usual.
// Retire registrations and drain ownership before removing the bridge and disposing source.
```

The preview mod contains a concrete Harmony bridge to those methods.
It forwards Harmony's real `__runOriginal` flag and retains ownership of its own subscription.
The adapter source has no preview-plugin, Harmony or new package dependency.
Dispose the callback subscription and source only after every consuming registration drains.
Context retirement clears camera authorization; source disposal clears borrowed producer/camera references, and completed invocation states release their native references.
Calls on another thread reject.
Current-module mismatch, missing callbacks and stale values remain explicit failures; this provider is not a general Unity-light replacement or a current Vivify gameplay integration.


The XR array route retains its recorded XR qualification when live XR settings change; such a change rejects the draw.
Its per-binding camera snapshot keeps exact camera/frame identity, eye views and projections, full compatible viewports, target geometry and layers0/1.
The actual GPU projections and target origin used during upload must still match at submission.
The stored Material association and live getter witness share one resolved object reference; later getter results must be reference-identical.

### Variant classes retain their source material policy

Native function-class receipts preserve the earlier qualified camera family selected for the original Shader.
A complete original-SPS native group and the existing native StarNest profiles use a separate source-bound policy certificate.
They retain their original selectors, complete native group, stored owners and unexposed-input obligations; they do not fall back to the generic per-field or typed-global policy.

The certificate binds the exact report, original Shader hash, property types, camera passes and feature/input policy.
Every selected class still needs the existing executable, envelope, serialized ABI, stage-link and original/added occurrence proofs.
Original-SPS classes additionally recheck every selected program against its unchanged original material-group declaration and binding; native StarNest classes retain the complete existing profile.
Registration binds the original Material and both original/private Shaders through their exact owning getter.
The StarNest variant route repeats its complete native profile checks at submission and rejects a `$Globals` constant-buffer override on the current source, owned copy or original Material.
Existing native copy, selector, property-block and submission checks continue.
No keyword, source program, material value, numerical provider or renderer capability is introduced.
Target-player delivery and both-eye rendering remain separate acceptance checks.


### Original-SPS native groups on camera-body particles

The explicit diagnostic particle camera-body route can retain an independently qualified complete original-SPS native Material group on its original Shader.
It requires the exact stored Material getter, original Material/Shader identities, selected source cohort, complete body0/disabled-trail slot array, and the existing noncapture Billboard/Stretch/VerticalBillboard/HorizontalBillboard input and camera profile.
The certificate preserves source streams, GPU setting, sorting/probe/shadow recipe, consumed property-block guards and registration ancestry through submission.
The whole `$Globals` group and `UnityPerDraw` object prefix stay engine-owned; neither bank is privately uploaded and no native group words are read or converted.
Material-level overrides of either bank on the source, original or owned copy reject during admission and submission.

This optional capability does not admit private equivalent-variant particle Shaders, captures, mesh particles, skinned renderers, trails or the separate native-particle route.
Existing static original-SPS behavior remains unchanged.
The certificate supplies no texture, light, geometry or numeric provider; native word and both-eye delivery require target-player validation.

### Native captured-reflection camera family

Use `PreviewMaterialArtifactSnapshot.ReadNativeReflectionMaterialFamily(report)` (or the equivalent byte-array contract reader), then `ResolveNativeReflection(source, storedMaterialPathId, memberGetter)`.
Pass the resolved set to `RegisterWithMaterialCameraPasses` on an attached controlled runtime.
Retain the original getter, Material/Shader, Mesh and content lease until registration and deferred cleanup finish.
The normal preview caller discovers this family from its typed report and complete archived-source replay.

This route preserves effective selectors and supports the selected no-SH cohort on complete static owners with one Material and one submesh.
It creates owned camera-only companions and uses an actual RendererList with Unity's native reflection bank, both cubes, ordered probe weights and current stereo setup.
No reflection constant buffer, cube, HDR value or probe weight is reconstructed.
The named capture remains scheduled; source Material arrays and source Shader programs stay unchanged.
SH/LPPV selections, property blocks, bank/probe-texture overrides, incompatible geometry, unrelated capture scopes and native-particle list mixing remain explicit holds.
Caller-owned values must stay valid through submission.

### Approved two-element camera-array repair

Enable `AllowOriginalSpiTwoElementArrayBoundsRepair` only after accepting its bounded-array semantics in the library README.
`TryReadArrayBoundsRepairCameraFamily` reads the replayed artifact; `ReadInputDisposition` selects `ApprovedArrayBoundsCamera` for the controlled paired-eye path.
Resolve with `ResolveOriginalSpiCamera` and the exact stored Material/Shader getter, then retain the ordinary static owner, complete Mesh/slots and registration lifetime.
The preview dependency configuration uses `allowOriginalSpiTwoElementArrayBoundsRepair`; absence remains false.

The dedicated family proves the complete stored no-object-instancing domain while retaining genuine per-eye `SV_InstanceID` behavior.
It keeps the complete Float32 `$Globals` group native, supplies existing current object/camera/time inputs, and borrows actual unexposed global textures or their native absence.
It creates no replacement texture.
Mono, active object instancing, property blocks, owner drift and stale camera/attachment inputs reject.
The source programs remain intact; the separately recorded derivative returns zero outside selectors 0 and 1 and does not claim strict original behavior.
Native both-eye output and lifetime checks remain separate from the source proof.

### Selected flat original-SPI camera features

`PreviewMaterialArtifactSnapshot.TryReadOriginalSpiCameraFamily` and `PreviewMonoShaderContract.TryReadOriginalSpiCameraFamily` provide a separate controlled two-eye camera route for complete original-SPI sources that retain object-instancing variants.
Resolve through `ResolveOriginalSpiCamera` with the exact source-prefab Material PathID and owning getter.
Keep that owner, its content, source Shader/Material and any checked `_Color` copy alive until release.
The normal input-disposition reader selects this route only after its source and ownership proofs succeed.

The reader reconstructs the retained original program prefix and independently runs `OriginalSpiSourcePreservation.Verify` for every appended SPI occurrence, including the existing exact approved layer-parity correction and unchanged fragment consumers.
It authenticates the stored selector domain and selects only one linked non-object-instanced SPI vertex/fragment pair.
Effective Material/global object-instancing selectors must remain false.
The source `enableInstancing` capability and all original programs remain unchanged; only the owned preview copy disables instancing.
Complete typed native material groups, including `$Globals` and `Props` when present, keep native storage and property getters.
No material value or padding is reconstructed.
Static Mesh identity, attributes, strides, submesh/index ranges, normal channel checks, absence of property blocks, paired attachments and the current stereo camera witness are checked through submission.
Native vertex-stage array-index capability remains required.
Original base-instance/object/PropsArray producers, native integer marshaling and physical GPU delivery remain unverified; this route grants no universal native or object-instanced admission.

`TryReadSinglePassMaterialFeatureFamily` has a separate source-qualified route that keeps mutually exclusive layouts separate for a genuine flat original-SPI camera pass.
It authenticates every complete unchanged original/added stage association, envelope, binding, typed buffer declaration and stage link, then reads each actual keyword cohort independently.
Resolve uses the original Material's effective local/global selectors and exact stored/native getter; keywords and source programs remain unchanged.
The arrays-only original-SPI native-group route retains its separate contract.

Only a selected cohort that consumes bloom acquires its existing current-camera publication dependency.
Source and added vertex programs must prove the physical `SV_InstanceID & 1` projected coordinate expression, and linked fragment programs must prove the unchanged Texture2D sample.
Same-camera/frame texture, origin, ratio, symmetric eye offsets, optional fog scalar publication, overrides and lifetime remain guarded by the existing bloom service.
Fog-off selections request none of those unused inputs.
This supplies no new producer, values, resource pixels or renderer capability; native buffer and both-eye delivery still require target-player verification.


The flat original-SPI feature route can reproduce an unchanged unobserved-carrier source only after deriving every compatible original fragment from the complete stored global/local keyword domains, shader model and hardware tier.
Exact report link sets and mutually linked compatibility peers must agree.
The existing Core `PreserveWithUnobservedCarrier` proof runs on both complete original and added cohorts, proving the flat carrier is not consumed while preserving physical parity, paired bank addresses, rasterizer layer and every executable instruction.
The ordinary original-SPI native-array reader and the existing strict bloom coordinate API keep their stricter carrier-origin contracts.
The coordinate composition overload additionally requires this complete companion cohort; no caller boolean can replace its executable proof.


Bloom stored-value absence is checked only for consumed inputs in the exact selected stored/native Material owner.
An off cohort does not inherit another cohort's saved-input or fog-scalar publication requirements; declared fields proved unread remain provider-free.
The route uses no generic global-input fallback.
Source/original constant-buffer overrides reject, and the refreshed owned copy must retain only its recorded private constant-buffer handles through submission.


The complete companion coordinate entry and typed fragment sample entry also qualify SM5 through their preserved original stage plans.
They retain the same physical parity, projected expression, Float32 interpolation, ordinary Texture2D/SAMPLE and exclusive-use checks.
Existing overloads without these source certificates remain SM4-only; no unsupported instruction or addressing form is admitted by the model change.

The same original-SPI feature route may separately qualify a homogeneous bloom varying through `ValidateOriginalSpiProjectedBloomFog`.
This paired proof retains the exact vertex MAD ordering and original clip z/w, then proves every compatible original and added fragment divides x/y by that same w before sampling.
It preserves ordinary perspective-linear interpolation and checks the existing SM5 Texture2D/FLOAT sample extension chain without stripping flags.
Only the source-proved BFI(1,2,physical instance,0) index is accepted by this separate trace.
Division results may pass through unchanged direct temporary MOVs; overwrites, other uses, a changed denominator, unknown extensions and changed sampling reject.
The normalized-coordinate APIs keep their existing arithmetic and sample contracts.


### Controlled paired-static geometry

`ReadPairedStaticGeometryMaterialFamily` is a separate VS/GS/PS preview reader.
It replays the complete retained original/generated cohort with `OriginalPairedStaticGeometryReplay`, including explicit invocation termination after the original declared Nth emitted vertex.
Native output capacity alone cannot qualify the route.
It retains the original report and general admission=false; ordinary readers continue rejecting this source family.
Only one flat ordinary primary camera pass without tessellation, object instancing, textures or viewport semantics is supported.
Every selected stage must have its complete original producer/consumer partners.

Resolve with `ResolvePairedStaticGeometry`, the exact stored Material PathID, owning member getter and optional existing `_Color`-only copy.
The getter must return both the original Material and the report's Shader.
Keep those objects and content alive through deferred release.
The complete typed `$Globals` remains on Unity's refreshed owned Material; saved Float/Range-backed Int32 controls are never read into private buffers or numerically converted.
This preserves native ownership without claiming a particular integer-marshaling result.
Native constant-buffer overrides reject.

Rendering requires the explicit diagnostic XR route, native geometry-stage capability, a direct non-instanced static `DrawMesh`, unchanged complete source Mesh/Material slots and no property blocks.
The existing controlled paired-target witness proves current-frame full identical viewports, color/depth role formats, target geometry/layers, effective scale1 and uploaded paired projections at recording/upload/submission.
The current object prefix and time are supplied separately; the GS selects the render-target eye layer.
The preview does not require the unrelated vertex-stage OPTIONS3 capability for this GS-layer route.
Other source and loading holds remain enforced.

### Selected-prefab ContentFile projection

`OriginalSelectedPrefabPreviewPlan.Create` creates a distinct private load plan from an authenticated complete-consumer source plan, optionally after its exact tag-only SubShader identity plan.
Supply the exact reports selected by the original prefab renderer/Material traversal.
The original address is resolved against the complete source container before projection; native loading uses ContentFile/GetObject by that retained PathID.
This derivative omits the AssetBundle container and supports neither AssetBundle.LoadAsset nor address enumeration.

The plan retains the prefab's complete recursive PPtr closure and all stored Material owners of its selected Shaders.
Exact selected report/owner association, retained payload/type spans, external ordinals/tables and stream owner/range/content receipts are checked.
Stream members remain unchanged.
The default factory rejects named Shader dependencies, fallbacks, nonordinary passes, retained script/type dependencies and other private derivative compositions.
Complete ordinary conversion outputs and their source plan remain unchanged.
The loader uses the projected membership for owning getters and the existing fresh per-lease namespace/staging identities, hash verification and deferred cache-close lifecycle.

For a separately authenticated capture source, use `CreateCaptureQualified(sourcePlan, graph, selectedReports, captures)`.
Create each `PreviewCameraCaptureArtifact` from the source plan's exact consumer or projected-shared bytes and its original selected reports.
This factory projects unchanged source objects, never the capture artifacts' derivative bytes.
Each selected capture must match its complete source Shader, initial programless capture pass and sole ordinary continuation.
Pass the resulting plan to `PreparedCurrentUrpForwardBundle.PrepareGraph` as `selectedPlan`; load the returned `GraphContentPlan` only with the corresponding controlled-preview API and runtime qualifications.

The graph-qualified prefab and catalog factories share the same omission proof for programless named GrabPass declarations.
Omission requires a closed graph with no retained reader of the capture texture or its texel-size input.
Use this projection only when the consumer owns the complete lifetime and cannot add outside readers, enable omitted effects or select passes by their original indices.
A separately rejected anonymous capture can be excluded from the named-reader check only when every root reaching it is held.
When multiple ordinary passes follow the capture, every exact stored Material owner must also disable the capture's LightMode.
For the StandardParticlesShaderGUI Always capture of `_GrabTexture`, the newer `GrabPass` switch also qualifies when the material explicitly disables distortion and carries no distortion keywords.
`OriginalPreparedGraphCaptureLoadPlan` checks appended Shaders before removing the pass from the private load copy and records it in `CaptureShaders[].Omission`.
All ordinary passes retain their exact bytes and still need their own runtime qualifications.

`PreviewParticleForwardCohortArtifact.Create` is a separate opt-in preparation API.
Pass the exact selected graph, its original report, and the original D3D11 vertex/fragment pairs you intend to use.
The API verifies their complete reciprocal links and replays their stage code and native declarations.
It appends a private Shader with one ForwardBase role and a compact SPI program table.
The private copy has its own name and scheduling tag, drops the unused instancing flags, and has no fallback.
The original Shader, Material objects, resource declarations, and raster state remain intact.
`OriginalProgramPairs` and `PrivateProgramPairs` map the source and compact ordinals without allocating during reads.

The standalone carrier's `CopyBytes()` still contains the original GrabPass declarations.
To publish private carriers with a prepared graph, call `OriginalPreparedGraphCaptureLoadPlan.CreateWithParticleForwardCohorts` with exact report instances and their source pairs.
It builds the usual capture derivative first, then appends only the private Shader objects.
Passing no requests produces the ordinary capture-load bytes.
An invalid request does not change that ordinary plan or its source.

Use `BeginControlledPreviewLoad` for the resulting plan.
Once the exact lease is ready, call `BorrowParticleForwardShader` for a receipt in `ParticleForwardCohorts`.
Keep the returned borrow until the last use, then dispose it on the lease thread.
The original materials are not reassigned.
The mod must still resolve the exact live Material and renderer, supply camera depth and lighting or probes where read, and schedule the draw.
This API does not qualify procedural instancing, MONO, or any material automatically.

Use `CreateWithStoredParticleForwardMaterials` to derive candidate pairs instead of supplying program indices.
It reads the retained, typed Material-to-Shader association and matches the stored keyword state against the original linked stereo ForwardBase records.
The policy retains both soft-particle selector values where available, unless the Material explicitly selects the enabled value.
`ParticleForwardMaterials` identifies the stored owner by member and PathID, lists its candidate pairs and depth declarations, and reports local preparation holds.
This is a cold preparation policy for non-instanced unlit or unshadowed directional/SH candidates.
It does not select a live variant or authorize drawing when input delivery cannot be proved.

For a cold trial of the URP 17.3 stereo ABI, use `CreateWithStoredParticleStockStereoBanks` with that same prepared graph.
The resulting shader receipts expose `UsesStockStereoBank`.
Only the proved eye-relative fields move to `UnityStereoViewBuffer`, and an unsupported cohort stays held without changing other owners or the ordinary preparation path.
The private scheduling tag, legacy camera inputs, blend/depth state, and Material declarations are unchanged.
Keep the same controlled load and borrow lifetime.
This is not permission to use the stock transparent pass.
The consumer still needs to prove the remaining live inputs and ordering on its camera before drawing.

On a bound graph, `TryPrepareStoredParticleBody` resolves an owned Billboard renderer against those exact native Material identities.
It checks the stored material selectors, forward role, and complete body/dormant-trail ownership at setup, then reports the active Unity streams and the source shader inputs read by its candidate programs.
Call it again if the source or role changes.
It does not replace the source material, turn off the original renderer, or infer that Unity supplied each consumed input to the shader.

The experimental `CreateWithNativeStockParticleTransparency` factory publishes a stock `SRPDefaultUnlit` carrier for a narrower role.
The stored Material must explicitly disable soft particles, and the linked program must use only the verified unlit texture, color, object and stereo inputs.
Resolve the body on the original inactive clone, install its exact mapped fallback, then call `Client.RegisterNativeStockParticle` before activation.
It borrows the private Shader and fallback receipt.
It does not add a render pass or replace the renderer's native particle simulation.
The current implementation selects the stock carrier only inside the registered D3D11 SPI base camera's draw scope, while other camera paths keep the fallback.
Dispose the registration and wait for the client's pending cleanup before releasing the map lease or destroying mapped copies.

This is an opt-in integration candidate, not a default compatibility rule.
The current implementation changes the slot inside the eligible camera scope.
Its allocation cost, secondary-camera behavior and independently authored positive cases still need qualification.
Soft-on, lit, mesh-instanced and multi-slot bodies do not borrow this path.

`CreateWithStableStockParticleMaterials` is a separate cold preparation option for ordinary transparent particle shaders with both authored mono and static stereo stages.
Provide the prepared graph's Material catalog and all authored addresses that change shader keywords or serve a separate role, such as a Blit, saber trail or skybox.
An address hold applies to its exact stored Material, including aliases of that same object.
This path currently requires fixed selectors.
Do not use it for a shader whose selected stages can change with global keyword events.
It appends one stock transparent Shader per proved shader/selector group without modifying any original objects.
Skipped owners retain their previous route.

Load the derivative only after the normal native safety scan.
`StableStockParticleMaterials` reports body Material identities and local holds.
Bind the exact graph lease and call `PrepareStableStockParticleMaterials` once before preparing rooted instances or running authored Material events.
For an independent renderer group, call `TryPrepareStableStockParticle` before any fallback write.
If it succeeds, supply the occurrence to the clone binding's `UseStableStockParticle` before registration.
Other groups keep their existing plan.
The existing registration owns the installed slot and restores it when it closes.
No custom camera pass or per-camera Material swap is needed.

The standalone form is opt-in through `PreparedShaderInputPolicy.WithStockParticleColorProjections()` on `PrepareStandaloneAsset` or `PrepareStandaloneAssetWithLocalShaderRecovery`.
Preparation adds a private Shader for an exact stored material whose capture is disabled and whose selected color pass reads only its ordinary texture, tint and stock camera transforms.
`StockParticleColorMaterials` reports projections and material-specific holds.
It does not report rendered pixels or change the original material.
Resolve the complete `NativeObjectAddresses` from the returned forward archive as usual.
`Bind` and `BindComposed` can admit the private material for a held, independent Billboard renderer with the matching source slot, streams, property inputs and inactive trails/shadows.
A renderer that already has a qualified fallback remains on that route.
The normal combined registration owns and restores the original slot.
Call `TryRetireStandaloneStockParticleMaterials()` after all standalone roots retire and before unloading their bundle.
Poll only during retirement until it returns true.

The same standalone policy also admits an older qualified Billboard body0 and enabled native trail1 as one independent renderer group.
It needs a prepared transparent body Material without depth writes and an opaque trail Material with depth writes.
Both selected pairs must pass the exact stock camera and vertex-input proof and the existing capture, shadow, and property checks.
The private Shaders rename the older paired camera binding without editing DXBC.
Unity keeps the simulation, streams, queues and depth state.
Publication and retirement own both material slots, with no extra camera pass.
A failure in either slot holds the complete pair.
This does not admit None-mode trails or an arbitrary trail shader.

An independent None-mode particle trail can use the retained stock camera cohort when its exact static-MONO source provides the proved unlit-equivalent color variants and authored camera clock.
The native renderer still owns the trail geometry and keeps both original slot positions.
The runtime publishes a private color Material only in trail1 and retains the original body0 input even if its Shader never converted.
The complete array, renderer mode and active trail must still validate at registration.
The existing retained stock camera route supplies the camera and clock banks and keeps the original compiled color programs.
It does not schedule the authored caster for owners that prove no shadow demand.
Separate static or generated mesh consumers may use that same projection only with their own exact Material and geometry receipts.
Other camera, lighting or geometry requirements stay on their existing paths.

For a player-format shader with paired mono and single-pass instanced programs, the same trail-only path can share a prepared camera set.
Preparation checks the local material reference, the single color pass, stage links, feature selectors, vertex streams and resource layouts.
It leaves the mono selectors intact and relocates the stereo view-projection reads in the private shader to URP’s stereo buffer.
The original material keeps its instancing setting.
Only the private trail copy disables object instancing when body0 has no draw.

Full-set mono cameras can share the trail submission.
Root-scoped views cannot publish another root’s trails.
The owned mono feature runs before the shared dispatcher takes its queue snapshot.
A later external feature still prevents admission when it could change the required inputs.
Transparent draws outside the stock layer mask report degraded ordering.

Deliver authored typed Material changes to the original and to `GetProjection(original)`, if present.
Do not forward keyword changes into a fixed-selector projection.
After property-event users and renderer registrations retire, call `TryRetire` until the copied Materials are destroyed and their Shader leases released, then dispose the loaded graph.
A non-null retirement reason identifies a remaining live owner.
`BorrowStableStockParticleShader` is also available for a caller who owns its own Material and renderer lifecycle.
Normal Vivify binding and concurrent mono/SPI readbacks are qualified at the 4c036 opacity cues and the independently authored 43a24 nebula burst.
These checks do not qualify other stream layouts, view-aligned bodies, or dynamic compiled selectors.

A flat-SPI named array capture can also qualify a sampled `_CameraDepthTexture` array.
Preparation checks that the depth and color samples use the eye selected by their linked vertex stage.
It verifies any depth texel-size field and checks the stored Material for overrides.
The selected contract requests depth only for cohorts that sample it.
Native drawing still requires a renderer and Material binding that can supply both current-camera textures.

The controlled native particle route can submit a single Billboard body with trails and GPU object instancing disabled.
Resolve the exact stored Material and inherit the proved native vertex inputs before registration.
The private graph load exposes the paired capture and depth textures.
If the original pass stores legacy Float-backed integer controls in the same bank as the depth texel size, the complete qualified bank remains native and the owned draw Material receives the current depth texel-size vector.
Unity also supplies animated renderer and material-slot overrides for authored Float, Range, Color and Vector fields when every consuming pass leaves the field in that qualified native bank.
Constant-buffer overrides, render state, textures and separately supplied inputs remain guarded.

The prepared compatibility plan can use this path for an independently owned single-slot Billboard renderer.
The plan matches the exact loaded capture derivative and stored Material before resolving its native vertex inputs.
A supported transparent particle capture follows the current opaque reflection draws in the same camera frame.
An attached mono camera holds this group until it has a qualified variant, while the primary stereo camera keeps its own registration.

Use `CreateCaptureQualifiedWithCamera(sourcePlan, graph, selectedReports, cameraAddress)` when a separate camera-only prefab writes an original `RenderTexture` referenced by the primary prefab.
The caller supplies the exact camera address in the same consumer member.
After loading the prepared graph, resolve `CameraCompanionPathId` and `CameraTargetPathId` with `lease.GetObject(sourcePlan.ConsumerMemberId, pathId)`.
The caller owns activation, camera ordering, and culling to prevent feedback.
Retire the camera and screen instances before releasing their shared lease.

This explicit factory can also preserve fallback and programless `UsePass` declarations when their complete original serialized Shader dependency vectors and recursive targets are retained.
Every occurrence keeps its ordinal, external file ID and target PathID.
A retained `UsePass` must have a nonempty name, zero program mask and no stored programs in any schema-supported stage.
Names remain opaque: preservation establishes neither fallback association nor imported-pass selection, native composition or execution.
Native linking may change effective pass indices.
A renderer requiring these unresolved services remains held by its execution contract; `RuntimeAdmissionAllowed` remains false.

Use the default selected-prefab factory for an exact prefab without a capture service, including when the complete archive contains unrelated capture Shaders. Keep the physical-Shader GrabPass scan.
A capture-qualified source projection can instead feed the prepared primary route and an independently qualified retained-MONO capture continuation described above.

### Independent Material closures for map consumers

Use `OriginalSelectedMaterialPreviewPlan.CreatePartitioned` with the exact source, shader graph and typed source catalog to prepare Material addresses independently of a prefab.
The partition lists `SelectedAddresses` and per-address `Holds`.
If every address is held, `Plan` is null.
Invalid pointers, source identity and whole-output native scan failures still reject the preparation.
A held Material does not add its private dependency objects to the accepted union.

Prepare the plan's typed catalog with `OriginalContentAssetCatalog.Prepare` and mount it with `OriginalContentLoader.BeginControlledPreviewLoad`.
That lease only supplies the selected authored objects.
The consumer still owns the actual fullscreen inputs, authored pass timing, drawn output and retirement.
Release the lease after all native Material and draw users have retired.

Keep the consumer and adapter from a verified pairing. Assembly version alone cannot verify compatible projection APIs or artifact identities.

### Explicit source-control geometry camera preview

`ReadSourceControlGeometryMaterialFamily(bytes, report, cameraPassIndex)` is a separate diagnostic reader for a complete original source-control camera cohort.
It replays the retained prefix and every compatible source tuple.
For a geometry stage, it also checks the generated GS invocation counter at the unchanged declared maximum.
It never derives a limit from a saved Material value.
Original guard instructions and native bindings remain retained; scalar Int32 fields in the complete `UnityPerMaterial` group stay engine-owned without a numeric cast or private buffer.

Use `ReadSourceControlGeometryMaterialPassFamily(bytes, report, cameraPassIndices)` for multiple explicit camera passes, such as an authored fur prepass followed by its transparent continuation.
Indices must be nonempty, unique and in original order.
Each pass retains its independent complete replay and current-input checks; the family must have a shared supported selector state.
Relevant keyword changes remain guarded for the whole set.
The single-pass reader remains supported.

Resolve with `ResolveSourceControlGeometry` and exact member-bound Shader, Material, MeshRenderer, MeshFilter and Mesh getters.
Supply the original source renderer, its owned preview clone and the unchanged original Material-slot/submesh index.
The complete original Mesh and Material arrays must remain intact.
Readable Mesh index sequences are compared with `applyBaseVertex:false`; a non-readable Mesh keeps the supported original-owner/schema premise without changing readability.
The mesh owner revalidates index start/count/base, vertex ranges, attributes and strides at the current paired-camera submission boundaries.
Retain all borrowed content and owners through deferred cleanup.

`RegisterSourceControlGeometryPreview(root, renderer, slot, resolved)` requires a root containing only the exact MeshRenderer.
It suppresses the stock renderer reversibly and submits only the selected slot and camera passes in authored order while retaining the complete original array and Mesh.
Every resolved pass must retain the same exact source/selector/Mesh owner.
Each draw owns its Material and uploaded buffers; a later pass cannot replace an earlier draw’s data.
Only the explicitly requested ordinary camera passes are scheduled.
Unselected base, additive and shadow roles retain their independent holds; ordinary full-Shader admission remains false.
Current time, fog, paired view/camera, authentic current-scene main-light and classic SH producers use their existing policies.
Named native fields cannot replace those producers.
Stored feature cohorts remain selectable in the complete domain, but resolving a cohort that consumes unsupported four-light or other current-scene fields rejects; their values are not replaced with generic diagnostic defaults.
Historical batching, native integer marshaling, physical IA calls, original lighting and GPU delivery remain explicitly unverified.
This API requires the existing controlled XR direct `DrawMesh` route and current paired color/depth attachment witness; it does not promote a whole asset or add a normal gallery pass selector.

The same explicit source-control API also accepts an unchanged VS/PS cohort only with an independent conditional-input certificate.
The retained and appended DXBC must match exactly.
A replayed leading direct native `IF_NZ` hidden-VS exit must be backed by an exact Float/Range Material property.
Conservative structured control-flow traversal separately proves that every Cube resource read, reflection-probe field read and unexposed Material-field read is unreachable under a direct scalar Material `IF_NZ`.
The runtime requires every certificate predicate to remain bit-exact positive zero on the exact original/source/owned-copy Float getter.
Negative zero and nonzero values reject; no integer cast, reflection default, Cube assignment, HDR reconstruction or shader change is made.
Complete source layouts, Shader/property types, native Material ownership, constant-buffer overrides and consumed renderer property blocks retain their checks through recording, upload and submission.
These getter observations do not prove native integer marshaling, hidden GPU bits or stage delivery.

This conditional camera profile supplies only the actual current camera's orthographic flag in `unity_OrthoParams.w`, after every selected unchanged stage independently proves xyz unread, with the exact Float32x4 field at byte112 in UnityPerCamera128.
The owning camera, frame and flag are captured at recording and checked at upload/submission; x/y size semantics are not inferred.
It reuses the current object determinant sign in `unity_WorldTransformParams.w` only after every selected unchanged stage independently proves xyz unread, with the exact Float32x4 field at byte144 in UnityPerDraw176.
Original paired view/projection and full current attachment witnesses remain required.
A final VS layer producer still requires native vertex-stage array-layer support.
The existing optional `_AudioTexture` service qualifies exact stored absence and native Material ownership, preserves either the current native global or its absence, and revalidates borrowed resource identity/lifetime; it supplies no generated audio data.
These conditional exceptions apply only to the certificate's exact selected cohort.
Other camera, additive, shadow and general runtime obligations stay retained and held.

### Ordered legacy offscreen passes

`PreparedLegacyGraphicsPasses.Prepare` re-encodes an ordered set of supported legacy
MONO D3D11 passes in a closed Unity 6.3 player Shader carrier. It retains the original
SM4 programs, buffer layouts and raster state, including depth and stencil. Pass
indices must be unique and in source order. `PreparedLegacyGeometryPass.Prepare`
uses the same path for one vertex/geometry/pixel pass.

Pass the prepared family to `OriginalContentLoader.BeginControlledPreviewLoad`.
Pump the loader until the lease is loaded, then call `family.GetPrivateShader(lease)`
to check the player-selected pass order and borrow the shader. For an ordered
offscreen chain, pass the families and leases to
`client.RegisterLegacyOffscreenGraphics(camera, target, draws)`. Supply the original
materials and meshes in authored draw order. Use a mono producer camera with a
matching scratch target and schedule it before the target's receivers. The shared
renderer feature writes to the original color and stencil target directly.

For repeated instances of an authored mesh slot, give `LegacyOffscreenDraw` an
`instanceCapacity` during preparation. Choose capacity and slot order from the
level's instance plan. Bind preloaded clones with
`registration.SetDrawInstance(drawIndex, instanceIndex, transform)` before
activating them. The schedule draws active clones using their current transforms.
Clear a slot with `null` when its clone is removed, then bind the replacement
when it is ready. These changes reuse the same camera, target and materials.

For a selected graph with a `VertexOffscreen` plan, `PreparedVertexOffscreenRegistration`
creates the producer and binds the exact graph meshes and source materials. Give it
the graph lease, shader leases, earliest receiver camera depth, and maximum clone
count. Call `SetInstance(index, clone)` during preload and `SetEnabled(true)` when
the camera should run. Activation follows the clone hierarchy. On rewind, clear
old slots with `SetInstance(index, null)` before destroying the clones, then bind
their replacements. A separate scene-texture camera keeps its own schedule.

Dispose the registration and keep its borrowed camera, meshes, and targets alive
until `IsReleased` is true. GPU retirement and material destruction complete before
the loader releases the borrowed shaders. Continue pumping the content loader
until its cleanup finishes. `PreparedVertexOffscreenRegistration` releases its own
camera and scratch target during this drain. Its caller retains the graph and
shader leases until `IsReleased` is true.

### Prepared legacy fullscreen passes

`PreparedLegacyGraphicsPasses.PrepareFullscreen` takes the exact source Shader,
local Material, subshader and pass IDs, plus a closed Unity 6.3 player carrier.
The stored Material keywords must identify one matching mono vertex and fragment
pair. The prepared Shader keeps that pair's bytecode, vertex inputs, raster state
and native material layout. For both legacy and split player passes, the draw checks the live
source Material and any global overrides for the recorded authored keywords.
It skips the draw if the effective selection changes and resumes when it matches
again. Drawing another selection requires another prepared pass.

Use `PrepareFullscreenBatch` for several selections from the same archive. It
decodes the source archive once and returns an ordered pass or unsupported reason
for each selection. Invalid input and cancellation still fail preparation.

For a prepared dependency graph, use `PrepareFullscreenContentBatch` with the
verified `OriginalSharedDependencyPreviewPlan` and its `OriginalContentAssetCatalog`.
Include each Blit Material address in the catalog as `OriginalContentAssetKind.Material`.
Supply the explicit subshader and pass indices in request order. The library resolves
the exact local Material-to-Shader link and reads the source plan's archive directly.
If the authored content has no prefab, create the shared dependency plan with
`OriginalSharedDependencyPreviewPlan.CreateForMaterialAddress` and one exact authored
Material address. The address must uniquely identify an unchanged local Material.
Mount the verified plan and resolve that Material from its typed catalog on the same
lease. No prefab is selected. A streamless consumer still needs an explicit safe
mount prefix. Check the mounted archives for native GrabPass safety, and keep the
source lease alive through retirement of the prepared draws.
For an event that can request all passes, call `PrepareFullscreenContentGroups`.
Use `-1` to request every authored pass of the selected subshader. A successful group
contains the passes in authored order. An unsupported member holds that whole group.
Draw the passes against the same source and destination so later passes retain any
prior color writes. Stage the output before publishing when a runtime input failure
could otherwise leave a partial result. A sequence that needs persistent depth or
stencil state requires a consumer that preserves it across passes.

The overload taking `FullscreenPassOptions` prepares the same groups with explicit
consumer choices. Pass the flags before the player carrier. Existing overloads
use `None`. Combine only options that match the calling mod.

* `BlitSourceTransform` sets the implicit `_MainTex_ST` to (1, 1, 0, 0) for a
  full-source Unity Blit. A plain mesh draw otherwise inherits the Material's
  saved tiling, which can collapse the camera image into a single column.
  Other texture transforms keep their live values. Leave this off for an
  intentional crop or a mesh that owns its UV transform.
* `SavedFloats` restores an exact, unique, finite `m_Floats` entry for a scalar
  Float32 uniform with no ShaderLab property. Inspect `RecoveredFloats` and
  report the recovery. Apply further animation to the private Material. A
  different property name never substitutes for the original field.
* `DefaultTextures` gives undeclared 2D samplers private texture slots.
  A registered producer keeps exclusive ownership and must supply a valid view.
  Otherwise an animated texture set on the private Material takes priority over
  the live Unity global. Clearing it restores the global. If both are absent,
  the draw uses one sRGB pixel (128 in each RGBA byte), matching the observed
  unbound sample on this player. The private pixel supplies neither tiling nor
  dimensions. This does not replace declared shader defaults, camera buffers
  or AudioLink. An incompatible live view skips the draw. Record
  `ImplicitTextureCount` at setup and `LastDrawUsedDefaultTexture` after a
  successful draw. Treat an absent input as degraded. Without this option an
  undeclared texture proven to have zero weight still requires that weight to
  stay zero unless a producer supplies the input.
* `Stereo` can prepare a second native pass from the original instanced
  vertex and fragment programs. The library checks the keyword selection,
  fullscreen transform, linkage and physical layer of each scene sample.
  This pass is an alternative to pass zero. It does not extend the authored
  pass sequence. If the program is ineligible, use the retained per-eye
  path. `StereoFallbackReason` reports an attempted projection's rejection.

Both shader layouts select variants from the Material's exact stage keywords.
Changes to relevant Material or CPU-visible global keywords invalidate the draw.
Command-buffer-only keyword transitions need a separately prepared selection.
The XR pass owns stereo selection. Object-instanced draws are unsupported here.

For a whole chain of independent, single-pass main-color effects, require
`SupportsStereo` on every prepared draw. Check
`PreparedLegacyFullscreenDraw.CanRecordStereo(cameraData, width, height)`
for the current camera and use the per-eye path if it fails. For a stereo
chain, keep URP single-pass instancing active. Declare a distinct resolved
two-layer array matching the color target with the expected filter and wrap
modes. Copy the current camera color to the array before **each** effect.
Call `draw.TryRecordStereo(command, cameraData, inputArray, cameraColor)` in
authored order. This leaves the destination initialized for blending and
partial writes. On false, report the skipped effect and preserve the current
color for the next independent effect. The caller owns all textures through
submission. Retain separate-eye scheduling for other camera layouts, depth
attachments, named targets and multi-pass groups.

Load the plan through `OriginalContentLoader`. For a compatible color-only pass,
create a `PreparedLegacyFullscreenDraw` with the prepared plan, shader lease and
source Material. Apply authored property animation to the draw's private `Material`.
Its `TryRecord` method binds the private constants, quad and textures. The caller
owns pass ordering, resolved camera color, sampled camera depth, target initialization
and copy-back. During URP's active single-pass XR scope, call
`cameraData.xr.StopSinglePass(command)` before submitting mono draws. Submit once
per eye with that eye's 2D views, then call `cameraData.xr.StartSinglePass(command)`
in a `finally` block on the same command buffer. The CPU keyword state can differ
from queued XR commands. Restoring the XR pass state also lets URP's final resolve
and desktop mirror select the correct variants. Unsupported resource layouts return
false.

For a Blit chain with differently sized named targets, prepare each authored pass
index and use `TryRecordResampled`. Pass the unscaled eye dimensions for camera
constants and depth. The bound source supplies `_MainTex_TexelSize`, and the
destination supplies the viewport. Preserve authored order and keep source and
destination distinct. Use a separate target for self-Blits and copy the result back
after the draw. Preserve the destination contents when the pass blends or masks writes.

When `RequiresPrivateDepthAttachment` is true, pass a scratch depth attachment to
the `TryRecordResampled` overload. Declare it in Render Graph, with one sample and
the color destination's dimensions. The draw clears it to far depth and discards
its contents. Supply any sampled camera depth separately through the depth input.

Declared 2D texture properties use the private Material's values and shader defaults.
An authored Texture2DArray property uses the array on the private Material and
preserves the shader's original slice selection. A missing or incompatible array
skips the draw.
For textures produced by the map or another mod, declare the exact binding names in
`externalTextureNames` and pass a reusable resolver to `TryRecord`. It receives the
shader property ID and the eye index. Supply the current eye's resolved 2D texture
and keep it alive through GPU completion. A missing or invalid view skips that draw.
Schedule secondary-camera producers before the consuming render pass, outside an
active camera render callback.

In strict mode an undeclared fullscreen Texture2D without a caller producer can use a finite
clear pixel only if every sampled channel in the selected fragment is proven to
be overwritten or weighted by the same typed Material scalar. The native draw
checks that scalar on its private Material. Anything other than positive zero
skips the draw. A later zero resumes on the same owner. This does not permit an
arbitrary missing global, replace an explicitly declared producer, or certify
pixel equivalence to an independently supplied texture.

An explicit silent AudioLink policy supplies a zeroed 128 × 64 float texture when
the shader uses `_AudioTexture` and a compatible producer is absent. For another
fullscreen mesh or binding scheme, use `GetPrivateShader(lease)` with the listed
`FullscreenBuffers` and `FullscreenTextures`. `RegisterLegacyOffscreenGraphics`
does not bind those resources. Stop scheduling an owned draw, call `Dispose`, and
pump `TryRelease` until its GPU work and Unity objects retire. Then release the lease.

### Explicit retained-MONO directional shadows

The source-control family can also opt into one unchanged source-MONO directional ShadowCaster with
`family.WithRetainedMonoShadowCaster(shadowPassIndex, completeShadowFeatureStates)`. Resolve through the same
`ResolveSourceControlGeometry` call, register its camera passes, then call
`registration.AttachRetainedMonoShadowCaster(resolved.RetainedMonoShadowCaster)`. The explicit shadow feature
selection must include the complete original shadow domain. Resolution replays the complete retained prefix and
authenticates both unchanged MONO stage records, typed native bindings and implicit-viewport-zero witness.

The controlled shadow pass extends the actual current `mainShadowsTexture` as a depth ReadWrite attachment at
`AfterRenderingShadows`, before XR starts single-pass rendering. It uses the actual directional main Light,
current culling result, `ShadowUtils.ExtractDirectionalLightMatrix`, light near plane, atlas dimensions and slice
viewports. One through four directional cascades use URP's nominal tile sizing and actual atlas dimensions:
two cascades use the native half-height atlas; three and four use the first three or all four tiles of its two-by-two layout.
Each possible slice retains a separate owned Material and buffer bank through deferred cleanup. Effective depth
and normal bias must both be zero; the legacy directional vector is `(0,1,0,0)`, including its near-plane clamp.
Nonzero/punctual bias, other cascade layouts and two-sided raster overrides reject. The existing camera
registration restrictions still apply. Authored cast mode, layers, complete Material arrays and Mesh data are
retained. Only eligible active casters submit to the real light's masks, and raster matrices, viewport, scissor
and depth bias are restored before later camera work.
The shared VS/PS and five-stage coordinator records buffer uploads in a separate unsafe pass, importing the
exact owned slice buffers as writes. Its raster pass reads those same buffers and declares the actual atlas
with `SetRenderAttachmentDepth(..., AccessFlags.ReadWrite)`; it uses the raster command API for state and draws.
The graph controls target binding and preserves the existing atlas contents. Both passes retain a separate
recording snapshot, and queued uploads defer buffer cleanup even when a later binding or draw fails.
Frames with no active main-light shadow demand or no current native atlas retain camera readiness and report
an explicit current-frame skip. Authored casting Off or a disabled exact native ShadowCaster LightMode does not
allocate shadow Material/buffer banks or submit a draw. Native mode/pass-enable changes require re-registration.

Each slice has a separate owned Material and current-input buffer bank. Complete typed `UnityPerMaterial`
storage stays on that Material without reading/coercing saved integer properties. Known native camera/time,
directional light, legacy shadow bias, object matrices and slice projection/VP fields are validated by exact
typed layout; unknown fields reject. Declared Material textures keep native authored storage and defaults.
The established optional unexposed `_AudioTexture` global preserves native absence. `_DitherMaskLOD` borrows
the unique existing engine `UnityDitherMask3D` resource under its checked dimensions/format/mips/sampler/lifetime
contract, with no generated pixels or substitute texture. Registration diagnostics report exact source selectors,
native bindings, Material banks, light/frame/slice data and submission counts. These are semantic input and CPU
submission evidence; original native buffer-word identity, physical binding delivery, observed shadow pixels
and general runtime admission remain independently unverified. Dispose the same registration and pump its
runtime until `IsReleased` before releasing borrowed source owners.

`PreviewRetainedMonoShadowTexturePropertyArtifact.Create` and
`WithRetainedMonoShadowTextureProperty` associate a private Shader for the selected VS/PS pair when it needs
the hidden native Texture3D property. The private Shader also appends selected MONO records with external
constant-buffer names derived from each complete authenticated layout. This keeps, for example, distinct
128-byte and 144-byte `UnityPerCamera` declarations from sharing a Material constant-buffer override name.
Stage-specific member subsets receive separate names; the same merged semantic bank can bind each compatible
alias. The receipt and independent whole-Shader replay authenticate every alias. The entire original program
prefix and all original metadata records remain unchanged; appended executable DXBC words are identical.
`UnityPerMaterial` and `$Globals` retain their native authored storage. Native property-sheet handles and
upload/submission counts are diagnostics, and do not establish physical GPU binding or atlas contribution.

The existing five-stage tessellation/geometry camera family has a separate explicit private-Shader route.
Create `OriginalRetainedMonoTessellationShadowPreviewPlan` from the verified original source plan, exact graph,
complete selected reports, exact shadow report, authored shadow-pass index and explicit point-output opt-in.
Its `Source` retains the existing selected-prefab closure proof; `Artifact` retains the independently replayed
full-archive private Shader receipt. The delivered pair preserves every selected original object and type,
all streams and external metadata, then adds only that private Shader to its exact owning member and native
getter manifest. Every final physical Shader is scanned for the existing unsupported named/nonordinary
services, including native GrabPass. Load through `BeginControlledPreviewLoad(plan)` and use the lease's
`GetObject(plan.ShaderMemberId, pathId)` getter. Camera readers still use the unchanged original artifact
and report. The full private artifact receipt and selected load-pair lineage are separate proofs.

Resolve and register the original camera family normally with one retained member getter. Then use:

```csharp
var shadow = resolved.SelectRetainedMonoTessellationShadowCaster(
    plan.Artifact, completeShadowFeatureStates, exactHardwareTier, getMemberObject);
registration.AttachRetainedMonoTessellationShadowCaster(
    shadow, originalRenderer, originalMesh, originalMaterialSlot, originalSubmesh);
```

This selection requires explicit `SHADOWS_DEPTH` and rejects Cube scheduling. It replays the complete selected
repaired MONO VS/HS/DS/GS/PS chain with narrower constant-buffer masks before supplying only
`_ProjectionParams.x`. The sign describes the actual light slice's raw-to-GPU projection flip; Y/Z/W remain
unread by that proof. Time, current viewing-camera position, object matrices, legacy zero-effective-bias and
the actual slice VP use exact typed layouts. Whole authored native groups such as `$Globals` remain on the
owned Material and are never reconstructed from saved scalar values. Unsupported current fields, resources,
native buffer overrides and missing consumed control-point channels reject.

The same actual-atlas pass schedules both shadow shapes. Only the owned five-stage shadow Materials use
the receipt's private Shader and compatibility selector; the original camera Shader, Material arrays,
pass-enable state, cast mode and masks remain borrowed and unchanged. The exact original triangle Mesh,
submesh descriptors, vertex schema, Material slot and existing camera draw are revalidated through submission.
The existing tessellation/geometry device witness remains required. DrawMesh supplies the unchanged indexed
triangle patches; it does not bound shader-driven tessellation factors or prove native patch/stage delivery.
The explicit Hull point-output approximation can still change density or placement. Diagnostics distinguish
CPU submission from unverified original buffer words, native bindings, workload and observed shadow pixels;
general runtime admission remains false. Retire the same registration and pump cleanup before releasing the
borrowed lease, getter, source Material, original/private Shaders or Mesh.

The five-stage private records use the same complete-layout buffer alias policy. Each stage witness and the
archive receipt retain its exact original layout and private binding name. Aliasing changes the appended
native binding metadata/envelope names only; the original program prefix, other passes and authored native
groups remain unchanged. The already explicit Hull point-output repair remains the only executable change.

### Explicit directional additive lighting

Use `ReadSourceControlDirectionalAdditiveMaterialPassFamily(bytes, report, cameraPassIndices)`, then the same `ResolveSourceControlGeometry` and `RegisterSourceControlGeometryPreview` ownership/lifetime sequence above, to select an ordered camera/ForwardAdd family.
The ordinary camera reader still rejects ForwardAdd.
The explicit reader replays each selected source cohort and preserves all original programs, Material values, Mesh data and unselected roles.

The current camera must supply the complete, untruncated per-pixel additional-light set.
Each affected light must be a real, realtime, unshadowed directional Light without a cookie; light layers, punctual/baked lights, lightmaps, proxy volumes and property-block overrides retain their separate holds.
Zero current additional lights means zero additive draws.
Classic BlendProbes or Off is supported.
Exact renderer, Material slot, source selectors, current camera/frame, visible-light selection and Light owners are checked again before submission.
Only the owned draw Material selects the directional keyword.

A source expression proof can establish that disabled proxy-volume reads are unreachable and that the sole remaining occlusion-selector consumer yields unoccluded factor1.
Only that proved consumer uses the equivalent canonical selector `(1,0,0,0)`; no proxy texture or original native buffer words are invented.
Each additional Light owns separate constant-buffer banks and draw properties, preventing a later upload from replacing an earlier light's data.
These resources follow the existing deferred cleanup lifetime.

### Explicit original-SPI object instancing

The separate original-SPI object-instanced camera route uses
`TryReadOriginalSpiInstancedCameraFamily`, then
`ResolveOriginalSpiInstancedCamera(source, ownerPathId, getter)` and
`RegisterWithOriginalSpiInstancedBatches`. Each `PreviewOriginalSpiInstancedBatch`
contains one or two distinct actual MeshRenderer owners in logical object order.
All entries in a batch retain the same exact Mesh, original Material, slot/submesh
and selected pass. Count2 requires opaque scheduling and matching visibility.
The source enableInstancing capability remains true; the owned submission selects
INSTANCING_ON and uses DrawMeshInstanced with logical count1/2. Current paired SPI
supplies multiplier2, with a separately owned zero-base UnityDrawCallInfo binding.
The original Shader programs, array metadata, complete object/Props layouts and
source renderer/material arrays remain intact. No source offset is reset or draw
silently split; this API declares a fresh zero-based owned batch.

The complete retained-prefix replay independently checks the selected original
SPI stages, auxiliary typed instance arrays, every executable array read and
paired index bounds. Unknown consumed fields, procedural/structured inputs,
incomplete selectors, mismatched Mesh/Material owners, source property blocks,
nonfinite matrices and unsupported scheduling reject. The normal Mesh/channel,
current camera/attachment and vertex array-index capability guards still apply.
Source Material and owning getter stay borrowed until registration release.

Native DrawMeshInstanced owns the object and Props bank upload from the actual
matrix array and unchanged shared Material. This deliberately retains native
Color/Gamma/HDR handling, full field layouts and padding rather than reconstructing
Color values or inventing historical unread words. Current property declarations,
flags and color space are guarded and exposed in diagnostics. Only members with
proved executable reads require exposed property types, stored ownership and live
getters; complete unread declarations such as an unused clip plane retain native
storage and are not replaced or assigned guessed values. The actual native
GPU bank bytes and physical GPU delivery still require target-player evidence;
registration proves the supported controlled API boundary only. The default
non-object-instanced original-SPI reader and preservation-only source contracts
remain unchanged. An explicit batch service is required for this separate route.

For nonambient scene SH, delivery resamples the same registered renderer and position and checks each consumed packed coefficient by exact Float32 words. Probe-set identity and count alone do not detect in-place coefficient changes. Ambient, source ownership and native zero-light rules remain separate and unchanged.


### Current URP forward camera preview

Create an `OriginalCurrentUrpForwardPreviewPlan` from an exact retained shared-dependency
plan, graph and report, or from its existing original opaque-depth plan. Load the
original and private plans as separate controlled leases. Call `Register` with the
attached paired-camera runtime, both live leases, the complete static root and its
original Material ID. The source Shader, Material, Mesh and other roles remain owned
by the original lease; the private Shader supplies only the current camera role.

This explicit route uses current URP lighting, classic ambient/interpolated SH and
reflection inputs. It preserves the source BRDF and authored features while adapting
the proved engine lighting and camera reads. A frame without a main Light uses the
actual URP default-light helper. Additional affecting lights, cookies, mixed/baked
lighting, active lightmaps, proxy volumes and property-block overrides retain their
separate errors. Shadowed frames additionally need the same renderer's exact
original-depth registration and an explicitly owned current collector. Registration
does not grant permission to take over a game's collector globals.

With `CurrentForwardInputPreference.PreferUnshadowed`, the loader can also
select a typed MONO directional base pass. It verifies the retained stage
records, replays the stereo conversion and checks the linked pair before
publishing a private pass. This path requires a unique `DIRECTIONAL` +
`LIGHTPROBE_SH` pair with no extra active feature. It preserves the material's
own textures, UVs and values. Only proved engine inputs are redirected, including
the orthographic flag when the program reads only its W component. A live
global `_AudioTexture` used by this pair must be a 128 by 64 RGBA32F texture.
If that producer is absent at admission, a separately qualified fallback can
still render the surface. Other roles retain their optional AudioLink policy.

For an admitted shared, private unshadowed projection, the runtime prepares
the property IDs for the selected stages and their render state once. It
compares live values at pre-cull and upload, including textures and their
transforms. Unchanged values can reuse the existing material. A change,
a runtime-only override or a render texture keeps Unity's full copy path.
A material checksum alone misses some runtime-only uniforms. Published
renderer slots, other projection roles and continuous diagnostics retain
their existing ownership and refresh rules.

A light can request shadows even when the URP asset disables shadow rendering
with zero shadow distance. For an unshadowed current pass, the runtime checks
the asset before culling, then checks that the actual camera distance is zero
and both main and additional shadow paths are disabled when recording and
executing the pass. The renderer's own casting and receiving flags must
remain consistent. This exception supplies no shadow map or collector input.

For the ordinary opaque current-forward role, the source Material may retain its instancing capability flag when the existing reader selects a linked, proof-covered non-object-instanced stage pair with no instance banks.
The selected contract, profile and Material feature snapshot must remain exact.
The owned submission still disables object instancing; genuine stereo instance delivery is unchanged.
A source-flag or effective-selector change requires requalification.
Transparent and retained-stock current profiles keep their existing restrictions.
Mono clones retain this capability only with their own qualified execution receipt; the capability supplies no mono, shadow, capture or other missing input service.

`PreparedShaderInputPolicy.UrpCompatible` can select one directional light for a verified unshadowed base pass.
Original SPI, MONO Standard and structural conversions qualify through `UsesUnshadowedCurrentInputs`.
When only realtime directional lights without cookies affect that role, it can run the base pass using the URP main light.
If URP main lighting is disabled, it chooses the scene sun when eligible, then the brightest eligible light, with instance ID breaking ties within a session.
Omitted directional contributions are reported as a degraded result.
The other policy constructors require the complete light set by default.
Original programs and auxiliary passes remain in the source.

With `PreparedCurrentTransparencyPolicy.StockPremultipliedStaticAndSkinned`, the exclusive camera path can publish qualified opaque passes on the original `SkinnedMeshRenderer`.
It keeps the mesh, skeleton, slot order and ordinary companion materials intact.
Each converted slot needs one verified unshadowed opaque pass, without a separate MONO camera role or bloom fog.
All slots must be non-instanced.
The existing transparent path still requires its own complete set of compatible passes.
An incompatible slot holds the renderer together, leaving independent groups available.

The owner uses the reserved rendering-layer bit for opaque draws. During retirement the host can clear that bit while suppressing the renderer. All other bits must remain unchanged. Current materials skip the retained-shader reader because their prepared material owns the shader selection.

Some shaders name a scene-color capture but only use probe lighting in the selected variant.
The retained stock camera path can keep such a material alongside other slots on the same
static renderer. It requires the prepared indirect specular adaptation, native stereo inputs
and a named URP Texture2D capture with no private stereo bank or capture texel-size input.
The runtime checks the selected texture reads during material resolution.
A variant sampling the captured image still needs its certified camera binding.
The shared scene image remains available to other consumers.

A retained ordinary camera pass can also use a geometry shader. Preparation requires
one matching vertex, geometry and fragment program per camera mode, with validated
stage interfaces, resource bindings and stereo eye routing at every emission.
Registration requires geometry shader support and a static triangle submesh for
each affected material slot. A generated mesh, a skinned or particle renderer,
or an unsupported topology holds the dependent material array together. These
checks run before drawing. Cross-domain transparency ordering remains approximate.

For retained, single-slot mesh renderers whose Animator owns the entire
renderer-wide override, call `binding.UseOwnedTextureAnimations(resolve)`
once before preparation. For each inactive projection renderer, return all
verified texture scale and offset names ending in `_ST`, or null to keep the
normal property block checks. Preparation and rebind resolve the names. The
runtime publishes only finite transform vectors to the private draw helper.
A caller must exclude other writers for the lifetime of the binding, including
explicitly empty per-slot overrides. A conflicting input holds the affected
group. This opt-in does not authorize material remapping or copying an
arbitrary property block.

An ordinary camera can use a shader that also contains stereo-cubemap
variants. Preparation replays the complete structural conversion and checks
both vertex and fragment selectors. For each cubemap variant there must be
a corresponding ordinary variant with the same other features and hardware
tier. Only the private ordinary pass loses the cubemap records. Its bindings
exclude the cubemap bank only after every retained program proves it does
not use that bank. The published source report and program table remain
complete. Materials explicitly requesting cubemap rendering still require
a separate producer for the authored eye separation.

An exclusive camera can publish a complete opaque skinned array with
current URP lighting and single-pass ordinary companions. The companions
use the same private color pass and camera bindings as ordinary camera
sets. The whole renderer remains on its original skin. Every slot must
qualify before publication. The current lighting approximation makes the
group **degraded**, even when all slots are visible.

For a standalone MONO shader with ordinary and object-instanced variants,
the private camera draw can also use a proven `ForwardBase` followed by
`ForwardAdd`. Preparation replays both passes, then selects the ordinary
base variants in the private copy. The original programs and pass states
stay intact. The additional light pass remains held and the result is
**degraded**. This path excludes pre-existing stereo selectors and captures.

A single-pass MatCap material can use its authored texture and paired
grayscale and custom color selectors when the shader reads the current
eye's view and view-projection matrices from the stereo buffer. Preparation
verifies the complete selector pairs and buffer layout once for the draw.

The static single-pass route can bind legacy fog endpoints when the original
`$Globals` metadata identifies both `unity_FogStart` and `unity_FogEnd` as
unexposed float4 values. The authored material still owns its other fields.
A material property claiming either endpoint, `unity_FogColor` or
`glstate_lightmodel_ambient` excludes this route. The runtime writes the current
linear range to the private material, using zero to the camera far plane for
disabled fog or an invalid range. For the matching scene vectors it supplies
the fog color (opaque black when disabled) and half the ambient light color,
following the [URP ambient convention](https://github.com/Unity-Technologies/Graphics/blob/6000.3/staging/Packages/com.unity.render-pipelines.universal/ShaderLibrary/UnityInput.hlsl).
The plan reports degraded rendering because these inputs approximate the old scene.

For an untagged legacy pass with lighting enabled, Unity can expose the native
light mode as `Vertex`. The camera route uses that mode only when the original
shader has a single subshader and pass, both native lookups agree on the tag
and the material allows the pass. The serialized pass remains unchanged.

A shader can retain object-instanced programs while its actual material uses ordinary drawing.
The ordinary camera set accepts that case on a static `MeshRenderer` only after replaying
the original program selections and verifying one marked vertex/fragment color pass.
Both source and private materials must have GPU instancing and instancing keywords off.
The private draw list disables object instancing while it owns such a registration.
This retains single-pass stereo. Instanced materials, procedural dispatch and unowned
trail descriptors cannot use this route.

During rebind a particle renderer may lose its second slot with trails disabled.
The surviving body must still match. A missing non-null trail must have its exact
saved source or a validated caller color copy of that input. A simulation-only
renderer in `None` mode can lose only a null trail slot. No draw permission follows
from this slot check. Likewise, when registration publishes an active drawing
body, Unity may trim its trailing disabled trail slot; the owned-root snapshot
keeps the complete expected two-slot array and still validates the live body0
publication and the exact retained trail1 source identity.

Unity may also drop that trailing second slot between preparation and group
publication for an exact disabled-trail `ParticleSystemRenderer`. Admission
accepts only the exact two-to-one loss: same renderer type and owning
`ParticleSystem`, unchanged render mode, disabled trails and an exact body0
Material/Shader slot. A dropped null slot needs only that exact role match;
a non-null dropped Material additionally requires a qualified ordinary body
(`Billboard`, `Stretch`, `Mesh`) or camera-billboard (`Billboard`, `Stretch`,
`VerticalBillboard`, `HorizontalBillboard`) mode with an intact dormant trail
Material/Shader. Ordinary camera sets can validate this omission without
creating a drawing body, while authored drawing-body construction covers every
ordinary body mode with disabled trails. Preparation, rebind, publication and
retirement retain the original expected two-slot array and still reject changed
modes, enabled trails, mismatched body slots or unqualified dropped materials.

`PreparedShaderInputPolicy.UrpCompatible` also allows the ordinary camera set to render a proved opaque body without its decorative outline.
The adapter requires a separate, same-member single-pass Shader with the exact body state, metadata, compiled programs and supported camera inputs.
It also checks that the omitted programs actually read the dedicated outline width and color buffers and do not bind unrelated resources.
It does not use Shader or asset names to select the fallback.
The original Shader, both passes and every compiled program are preserved.
Only the private execution Shader's pass tags change, and the ordinary renderer feature schedules its body tag only.
The cold `PreparedOrdinaryCameraShader.OmittedOutline` receipt identifies the retained pass, and the selected renderer group reports `SafeOptionalDisable` and `Degraded` when this projection is used.
`Strict` and the original policy constructors continue to reject this omission.
An unproven pass or a missing witness still holds that group.

If a host reserves its URP camera target alpha for bloom, pass `PreparedShaderInputPolicy.UrpCompatible.WithBloomInCameraTargetAlpha()` to preparation.
Keep the choice in the host's preparation cache key.
The rule only applies when every linked packed-capture fragment computes the RGBA complement of the exact named scene-color sample and the pass uses fixed replacement blending without alpha-to-coverage.
The private pass writes RGB only, leaving destination alpha intact.
The original shader, all programs and the original RGB calculation are preserved.
A program with no material globals is admitted on this route only after the same proof, with the original material and renderer owners still required.
`InputResolutions` reports `PreserveTargetBloomAlpha` when preparation actually produced that pass.
There is no new render pass, texture or frame-time policy decision.
Hosts that do not opt in retain existing behavior.

The original-SPI adapter follows typed lane definitions for the recognized shadow-fade expression rather than requiring fixed temporary registers.
It retains the exact physical-eye, matrix, world-position and discarded-value checks.
A separate source-and-derivative proof can establish that every selected pixel variant has no reflection inputs.
Such a role requests no reflection producer; it supplies no replacement cubes or probe values.
Roles that consume reflection retain their existing requirements.
These are preparation decisions, outside the per-frame path.

The static original-SPI camera role can also retain programless imported `SHADOWCASTER` declarations beside its single ordinary vertex/fragment pass.
Each declaration must match its original report and source ordinal; the native source pass must independently resolve to `ShadowCaster`.
Only the private camera Shader omits these declarations.
The source tree, complete program table, dependencies and fallback remain unchanged, and no shadow draw is granted.
The ordinary preview proof stays single-pass.
Private pass zero maps to the authenticated original color ordinal; native primary selection still rejects ambiguous fallback sequences.
Complete mixed renderer arrays retain their separate partition requirements.

A readable Mesh keeps its geometry in CPU memory.
For eligible mixed static Material arrays, `PreparedCurrentUrpForwardBundle.PartitionMeshes` describes one private readable Mesh per source Mesh.
Preparation copies the exact source vertex span into private inline storage and clears only the private external stream binding.
It enables the private CPU retention flags.
The original Mesh, resource bytes, indices, channel descriptors, bounds and Material arrays remain intact.

`MaterializesVertexData` identifies this storage change.
`VertexStreams` records source stream lengths, strides and hashes.
`PrivateSerializedBytes` includes the materialized bytes in the existing size budgets.
`ReferencedStreamBytes` describes the preserved source resource ranges.
These ranges do not represent a second private external binding.
Unsupported layouts appear in `PartitionMeshFindings` and retain their separate group hold.

Before creating a subset, the loaded owner compares its private CPU data with the source hashes once per loaded artifact.
Registration compares each subset's vertex and index bytes with that private source.
These geometry checks run outside frame updates.
The original renderer stays suppressed while owned children draw its selected subsets.
Retain the existing owner and lease until their pending draws drain.
Native CPU storage and private geometry increase memory use, so collection-wide costs still need measurement.

The caller retains the original root and lease until the returned owner releases.
Dispose the owner and keep pumping the runtime and content loader until `IsReleased`;
only then retire the original depth owner/root and release the original lease. The
owner releases its exclusive private lease after draw resources drain. Runtime
admission remains false; frame/binding counters describe submitted work, not pixel
parity or native resource-view identity.
