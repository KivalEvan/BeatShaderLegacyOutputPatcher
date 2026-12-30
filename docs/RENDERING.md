# Rendering pipeline

[Overview](../README.md) · [Architecture](ARCHITECTURE.md) · [Conversion](CONVERSION.md) · [Mod integration](../RuntimeMod/README.md)

A conversion report can describe a shader that samples scene color. Only the player knows which camera is drawing, whether its image exists yet and which eye owns the requested slice. The adapter prepares those choices before loading, associates them with actual Unity objects and supplies the changing inputs at draw time.

## Who does what

The flow below covers the prefab adapter. If your mod already owns a renderer feature, see [shared URP inputs](../ShaderConversion.URP/README.md). The [Vivify camera and lighting flow](VIVIFY.md#during-rendering) is one example. Choose one owner for each draw and binding.

```mermaid
sequenceDiagram
    participant CPU as Worker
    participant Mod as Consuming mod
    participant Host as Runtime client
    participant URP as URP renderer
    Mod->>CPU: Original bytes and policy
    CPU-->>Mod: Load image and addresses
    Note over Mod: Load in Unity, resolve objects<br/>and bind the scene clone
    Mod->>Host: Register binding
    Host-->>Mod: Handle and group state
    loop Each admitted view
        URP->>Host: Camera and resources
        Host-->>URP: Passes and inputs
    end
    Mod->>Host: Retire views and draws
    Host-->>Mod: Cleanup drained
    Note over Mod: Release objects and archives
```

The mod performs all Unity object operations on the Unity thread. It can borrow the [shared runtime provider](../RuntimeMod/README.md#prepared-consumer-flow) or own the corresponding adapter services. A preparation *receipt* records exactly which bytes, addresses and reports belong together. Keep those associations through the matching registration's lifetime.

## Prepare before loading

For a standalone asset call [`PreparedCurrentUrpForwardBundle.PrepareStandaloneAsset`](../ShaderConversion.Unity/Contracts/PreparedCurrentUrpForwardBundle.Standalone.cs) on a worker. This call is synchronous. Give it the original byte array, keep that array unchanged until return and honor cancellation. It preserves script objects. Pass `null` for unavailable optional packs.

```csharp
using ShaderConversion;
using ShaderConversion.Unity;

// Run on the preparation worker. The caller supplies originalBytes and cancellationToken.
var prepared = PreparedCurrentUrpForwardBundle.PrepareStandaloneAsset(
    originalBytes, new BundleConversionOptions(), PreparedShaderInputPolicy.UrpCompatible,
    stockPack: null, premultipliedPack: null, cancellationToken: cancellationToken);
```

[`Strict`](../ShaderConversion.Unity/Contracts/PreparedShaderInputPolicy.cs) retains controlled first-use capture and omits the optional URP scene image, mono companion and indirect specular fallback. `UrpCompatible` lets eligible shaders use URP's opaque texture, a mono camera projection, environment lighting and certain other approximations. It can permit an inactive AudioLink texture for a qualified input. None of those choices creates a producer for live audio, scene geometry or gameplay events.

| Returned value | Next action |
| --- | --- |
| `Update.HasOutput == false` | Stop before Unity loading. Record the stage and `Update.Diagnostics`. |
| Complete update with `Forward == null` | Use `Update.BundleBytes`. Inspect any particle texture findings. There are no prepared forward roles. |
| `Forward` present | Use `Forward.CopyNativeBytes()` once. It includes the final addresses and any private projections. Keep the matching catalog. |
| `Update.IsPartial` | Require the prepared forward owner. Hold all uses of unconverted shaders, including descriptors outside renderer arrays. Never send the whole result straight to a draw. |
| `Fallback` present | Load the separate companion for the eligible mapped materials. Keep it alive alongside the main archive. |

For isolated recovery use `PrepareStandaloneAssetWithLocalShaderRecovery` **instead of** the first call. It tries strict conversion and permits partial output only for supported failures with at least one successful conversion, recognized original layouts and verifiable local Material pointers. A held original is still present in the archive. See [partial output](CONVERSION.md#interpret-a-result).

For explicitly supplied dependencies, use the [graph and lease APIs](../ShaderConversion.Unity/README.md#experimental-original-content-load-only-ownership). A graph can include a shared archive. Bind it with `LoadedCurrentUrpForwardBundle.BindGraph` and retain the exact lease.

## Static mesh scene inputs

Pass the original bytes once to either standalone entry point above. With the `UrpCompatible` preset and the default options (`PreferNativeUrp` on, `AddUrpTags` off), the call includes [shared scene analysis](../ShaderConversion/Bundles/BundleConverter.StandaloneScene.cs). The existing retained-stock camera set can submit the draw. A prefab mod needs no additional renderer feature or second conversion.

This route requires a single little-endian serialized file in the bundle. The converter checks the material owners, mesh inputs, pass order and linked mono and stereo programs. A non-instanced static mesh can qualify with one unlit `ForwardBase` draw, optionally preceded by a `GrabPass`. The private `NativeScene` pass preserves material properties and the render queue. The public shader keeps its pass indices. Generated trails, particles and skinned meshes still need their own checks.

When `Forward` is present, look for `RetainedStockCameraShaderRole.NativeScene` in `Forward.RetainedStockCameraShaders.Values`. This describes an available pass. Check `Forward.InputResolutions` for its inputs, then inspect the [bound group's decision](#plan-the-prefab-and-bind-each-clone) to see which pass the runtime selected.

| Prepared input | Behavior on the selected camera |
| --- | --- |
| `UrpOpaqueSceneColor` | The private pass reads URP's resolved opaque image. This is a **degraded** timing approximation. Earlier transparent objects may be missing from refraction. The host checks the graph's published texture, target and eye layout before submission. |
| `UrpCameraDepth` | A verified transparent reader uses the existing sampled camera depth. Objects absent from that texture stay absent. |

Only active, enabled readers request these images. `SceneColorBinding` identifies the original texture alias. If `ApproximatesPerObjectCapture` is true, record the timing difference even if both eyes render. A conflicting texture owner, an unproved selector or live shadow demand can still hold a draw.

The `Strict` policy, direct byte conversion and explicitly supplied dependency graphs keep their existing preparation routes. A consumer that schedules fullscreen effects or an ordered capture should use the [stereo scene plan](../ShaderConversion.URP/README.md).

## Bind the bytes Unity actually loaded

A private projection is an additional Shader or Material prepared for a particular role. It lets the adapter use that role while retaining the original for other draws. The hash of the native load image can therefore differ from the hash of the portable conversion.

1. Resolve [mount-name conflicts](../ShaderConversion.Unity/README.md#standalone-bundles-with-the-same-unity-mount-name) before loading the final bytes. Mount each required archive once.
2. For every `Forward.ShaderCatalog.Entries` item, load the exact native Shader at the recorded address and pair it with the same report instance. Include the whole catalog.
3. Resolve every `NativeObjectAddresses` entry to its expected class. For `ParticleShapeTextureInputs`, supply the original and private `Texture2D` instances keyed by their exact asset addresses.
4. Construct [`LoadedCurrentUrpForwardBundle`](../ShaderConversion.Unity/Contracts/LoadedCurrentUrpForwardBundle.cs) with these maps. It verifies the associations. The mod still owns the mounted bundle and every borrowed object.
5. Before exposing anything to URP, check held materials and native GrabPass isolation for every relevant slot and trail. A name match or another mount of the same file cannot substitute for the registered instance.

The [complete loading sequence](../ShaderConversion.Unity/README.md#prepare-and-bind-a-standalone-archive) covers the three- and four-argument constructors and optional companion.

## Plan the prefab and bind each clone

A **recipe** records the choices for an unchanged source prefab, its resources, policy and inactive planning copy. A **binding** applies that recipe to one owned scene clone with a separate inactive source projection. A **cohort** selects how those groups share cameras. Reuse the recipe while its inputs and owners remain valid. Bind each new clone separately.

[`PrepareRootCompatibility`](../ShaderConversion.Unity/Contracts/PreparedRootCompatibilityPlan.cs) groups renderers that must succeed or fail together. Complete material arrays, skinning, capture producers and dependent consumers can couple several slots. An unrelated effect can be held without hiding a sound blade. If the only producer of a sampled image is held, the dependent consumer needs another qualified strategy or must also stay held.

The planner chooses among the camera owners the caller permits, favoring coverage and then the least changed treatment. For each group it considers the following strategies in order.

| Strategy | Qualification | Reported outcome |
| --- | --- | --- |
| `Direct` | The selected source path has the required inputs and supported state. | Working |
| `UrpEquivalent` | A supported URP resource or prepared role can supply the needed behavior. | Degraded |
| `MeaningfulDefault` | A declared input policy admits a specific default for this use. | Degraded |
| `SafeOptionalDisable` | A proven optional path or separable pass can be omitted. | Degraded |
| `MappedUrp` | A matching companion and exact Material mapping can represent the supported subset. | Degraded |
| No eligible treatment | The group remains suppressed with a reason. | Blocked |

The initial `SourceStrategy` and effective `Strategy` can differ after live checks. A missing texture may be an authored empty slot, a camera output or an external global. A white texture cannot stand in for all three.

Set the clone's final GameObject layers before binding. For each [native camera group](../ShaderConversion.Unity/Contracts/PreparedNativeUrpCameraSlots.cs), the adapter checks the selected shader and every active slot against the stock opaque or transparent layer masks. An eligible group stays on Unity's renderer lists without per-frame BSLOP draws. A camera can see the GameObject while its transparent pass excludes that layer. When a compatible owner is available, the adapter can submit the missing color separately. Cross-list transparency order is approximate and reported as degraded. Preserve the assigned layers and material arrays until rebind.

For a [mixed static renderer](../ShaderConversion.Unity/Runtime/PreparedMixedStaticProjection.cs), Unity can reuse the final submesh for multiple material slots. An eligible opaque base and its transparent overlays keep separate draw owners. The overlays share one helper with the original material order. A suppressed group without drawable geometry has a separate non-drawing reason. Count it separately from visible pixels, even if the registration is ready.

### Register with the selected owner

Capture the original `Renderer.forceRenderingOff` and `renderingLayerMask` values before staging the clone. Bind the clone, record any supported caller-owned Material copies at creation and call `PrepareForRegistration`. Follow [the binding's registration table](../ShaderConversion.Unity/README.md#plan-bind-and-register-clones). A binding with no original groups goes through `RegisterNativeCompatibility` and needs no shader-service camera.

Keep the registration handle through errors and cancellation using its `acquired` callback. From the consumer's main-thread maintenance path call `MaintainOwnedSuppression`. At lifecycle changes inspect [`GroupStates`](../ShaderConversion.Unity/Runtime/PreparedRootCompatibilityRegistration.cs). Taking a snapshot allocates, so keep it out of the frame loop.

- `Ready` describes current admission. `Pending` means an eligible group is still waiting.
- `IsReady` can be true with only one usable group. `OriginalShaderInputsReady` has the stronger all-original requirement.
- A private draw can supply an image while the source renderer stays suppressed. Check the actual camera output.

## What happens during a frame

```mermaid
flowchart TD
    Match{"View attached?"} -->|No| Usual["Skip this route"]
    Match -->|Yes| Inputs["Check live inputs and ownership"]
    Inputs -->|Pending or blocked| Wait["Maintain suppression"]
    Inputs -->|Ready| Owner{"Draw owner"}
    Owner -->|Native| Normal["URP draws the material"]
    Owner -->|Scheduled| Graph["Declare graph resources"]
    Graph --> Draw["Bind view inputs and draw"]
```

The [shared renderer feature](../ShaderConversion.Unity/Rendering/LegacyCameraSetRendererFeature.cs) dispatches automatic ordinary and retained-stock camera sets on their actual `ScriptableRenderer`. It looks up explicitly attached cameras, orders their routes and allows each owner to retain its own input and cleanup state. A newly instantiated camera needs an attachment if it consumes those services. A shared feature does not turn a mirror's matrices or render target into the headset's inputs.

The [ordinary feature](../ShaderConversion.Unity/Rendering/LegacyShaderRendererFeature.cs) can schedule opaque and transparent work just before the corresponding URP phases. Depth consumers request sampled depth at the supported point. [Prepared and retained roles](../ShaderConversion.Unity/README.md#retained-render-roles) have separate scheduling and ownership checks. A sampled image must have a valid producer at that point in the frame. Depth attachment, sampled depth, opaque color and a named earlier capture are different resources.

`AdmissionOnly` is the default structural validation policy. Camera identity, object lifetime, pose, bounds, material selection, suppression and changing inputs still matter during rendering. `ContinuousDiagnostics` enables extra repeated checks for investigation. Keep conversion, catalog enumeration and prefab planning outside rendering callbacks.

## Cases that need a consumer decision

### Fallback pack path

The source tree includes [shader sources and pack contracts](../ShaderConversion.Unity/FallbackShaders/README.md). Compiled optional packs are separate inputs. [Fallback preparation](../ShaderConversion.Unity/Contracts/PreparedUrpMaterialFallbackBundle.cs) checks the pack identities and the actual source material state, including the consumed base image, tint, transform, queue and blend state. It builds a private companion for eligible mappings. A premultiplied state needs its matching program. Preserve the original Material, bind the exact companion and report any approximated appearance as degraded. A later write to the original cannot automatically update a different Material.

### Animation and live writes

A clip can assign a Material that a static renderer scan never sees. The optional [animated capture catalog](../ShaderConversion.Unity/Contracts/PreparedAnimatedCapture.cs) can inspect a rejected direct candidate in one member. When it supplies private addresses, resolve the prefab and listed Materials from that exact private mount. Use the original bytes for ordinary preparation and the matching pinned pack for `PrepareAnimatedCaptures`.

An eligible slot-zero swap needs the matching animated color channels, texture, named capture and exclusive ownership. Validate each plan's Shader, Material, queue and texture transform before playback. Preserve the instance the clip animates. Restore borrowed shaders, keywords and queues on failure or retirement, leaving external replacements untouched. This straight-alpha approximation loses scene distortion and lighting. Never apply it in place on shared assets.

For retained color controls, validate the exact source with `ValidateOwnedColorSource` and forward `UpdateOwnedColor` on the main thread when the event occurs. Accessing `renderer.material` can produce a different instance. See [live material writes](../RuntimeMod/README.md#live-material-writes) for the private tint policy.

### Offscreen targets, blits and particles

A private copy of a prefab can reference a private copy of its RenderTexture. Identify the live producer by its hierarchy, camera and target layout. At binding time map all properties referencing the exact donor texture to the verified live target. Leave conflicting mappings unresolved. Rebind if the producer or target changes. For a fullscreen blit, verify that its source already contains the intended image and the destination is the intended camera output.

A trail needs a consumer generating vertices. Particle inputs can also depend on shape textures, simulation data and a separate trail Material. Verify the relevant draw while it is active. A static preview can show a material on a quad without exercising those producers.

## Trace one renderer

If a translucent shell is flat gray, start with the failing draw. Change one input at a time.

| Checkpoint | Decisive observation |
| --- | --- |
| Serialized source | Identify the member, Shader PathID, Material slot, selected pass and sampled property. Does the shader read a texture, a global or a render target? |
| Conversion | Read that Shader's report and ordered rejections. Was it converted or preserved? Which buffer and image requirements were declared? |
| Native mount | Compare `NativeLoadSha256` and the loaded Shader and Material instances with their addresses. Inspect private projections and later animation swaps. |
| Registration | Read the affected group's strategy, dependency, readiness and reason. Determine whether the draw is owned by the original renderer, a private pass or a mapped Material. |
| Camera | Compare the producer image immediately before sampling with the actual bound texture, eye slice, viewport and draw order. Check each additional view separately. |
| Pixels | Vary the input with a known pattern. Confirm the image changes in both views. For transparency check source alpha, blending and the destination's use of alpha. |

This separates an empty source image from a missing binding, a deliberately approximated effect or a scheduling error. The [verification cases](../verification/release-cases.md) describe the corresponding controls.

## Rebind and retire

`PreparedRootCompatibilityBinding.Rebind()` validates the **same clone**, including complete arrays and retired mapped slots. Use the recipe's `Bind` for a new clone. Where a mapped publication must survive a transition, retain its lease through replacement admission or destruction.

Disconnect controllers and retire dependent views. Dispose registrations, then camera owners and the client. Wait at each boundary for deferred cleanup before releasing borrowed inputs, source projections, clones or archives. Retry failed cleanup with its owners intact. Call `TryDispose(out reason)` on a loaded fallback only after releasing uses of its mapped assets and caller copies. `HasPendingCleanup == false` reports host cleanup state. Keep any separate GPU synchronization required by the caller.

[Camera ownership and teardown](../RuntimeMod/README.md#camera-cohorts-and-lifetime) · [Detailed Unity API reference](../ShaderConversion.Unity/README.md)
