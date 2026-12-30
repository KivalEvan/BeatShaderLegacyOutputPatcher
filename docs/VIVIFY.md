# Vivify stereo rendering

[Overview](../README.md) · [Install or build Vivify](../Integrations/Vivify/README.md) · [Supported cases and limits](COVERAGE.md) · [Public types](../ShaderConversion/Contracts/StereoBlit.cs) · [Converter](../ShaderConversion/Bundles/BundleConverter.StereoBlit.cs)

Vivify owns a timeline of fullscreen draws, cameras, named textures and scene objects. BSLOP can inspect the exact material and pass each event requests before Unity loads an archive. A scene can need a texture at draw time even when every program already has a stereo variant.

## What the host supplies

The converter returns compatible bytes and a plan for the inputs the converted draws read. Vivify still decides when to create objects, play events and draw effects. The [shared library](../ShaderConversion.URP/README.md) supplies missing BiRP data from the current camera, lights and render targets. Vivify is one consumer. Other asset mods can supply a scene plan without a chart. A request for a texture describes its contents, eye layout and lifetime. A property name alone cannot establish any of those.

| Owner | Responsibility |
| --- | --- |
| Converter | Preserve the original bundle, prepare programs and serialized references, identify readers and report approximations. |
| Compatibility layer | Bind the current eye, color, depth and lighting data to qualifying draws. Reuse an existing producer when its output matches. Keep private images and buffers scoped to their readers. |
| Game and URP | Decide which stock objects draw, which passes they have, and which lighting and shadow settings are active. |

For example, a converted fullscreen effect can ask for opaque depth. The adapter can gather the camera's existing caster passes. If the new game no longer gives a stock saber such a pass, leave the gap in the image. Do not add a substitute saber pass, change its material or adjust game quality to reproduce a previous release. Test that the converted effect reads the available depth correctly. Compare stock behavior separately.

## Read the setup log

In the game log, search for `[BSLOP] Vivify source=`. The [loader](../Integrations/Vivify/BSLOP/BlitBundleLoader.cs) prints the setup line after Unity accepts the bundle. Use these fields to compare the selected content and required inputs with the plan.

| Field | How to read it |
| --- | --- |
| `source` | The chart's Unity content CRC, checked against the original Windows 2021 bundle before conversion. |
| `load`, `bytes` | `original` means the checked input needed no rewrite. `converted` means BSLOP prepared a private copy. Both paths report how many bytes Unity received. |
| `inputs` | A bit mask of the [required camera inputs](#camera-input-flags). For example, directional and punctual lighting together give 6. |
| `captures` | Number of scene-color texture names. A nonzero count can require the opaque camera image even when `inputs` is zero. Several names can share one image. |
| `eyes`, `layers` | Number of shaders with a static eye repair and programs with a layer parity repair, respectively. The [fullscreen link repair](#select-program-repairs-explicitly) has its own API counter, `AlignedFullscreenLayers`, which this line omits. |
| `bounds`, `topology`, `physical`, `implicitGlobals` | Bounded camera reads, point-output programs, physical-eye camera lookups and passes retaining optional globals. |
| `text` | Number of legacy distance-field shaders converted to the current text mesh layout. |
| `indexed` | Total shaders using Unity's per-object light indices, including billboard shaders. |
| `indexedBillboards` | Subset of `indexed` that gathers lights in a billboard vertex program. |
| `opaqueCaptureHost` | Whether the adapter could establish a common URP opaque layer mask for the requested camera work. Check `inputs` to see which features actually qualified. |

If the line is missing, check [which bundle Vivify selected](../Integrations/Vivify/README.md#which-bundle-loads). Only a normal Windows 2021 load with Direct3D 11 and active Single Pass Instanced XR produces this line. Heck debug mode bypasses it. A missing or zero CRC produces `Missing checksum for the selected Windows 2021 bundle`. Look for `[BlitSetup] Rejected Windows 2021 input` or `[BlitSetup] Cannot supply this camera capture` if preparation failed.

Each `[BSLOP] Vivify degraded` line describes a possible difference. Examples include a [shared background](#a-transparent-draw-before-refraction), [fullscreen blending](#fullscreen-sources-and-history), [particle ordering](#particle-renderers), [text blending](#textmeshpro-fonts), [local lighting](#per-object-light-selection), [suppressed feedback](#offscreen-self-sampling) and [packed depth and normals](#packed-depth-and-normals). A successful load establishes that Unity accepted the selected bytes. To investigate a missing effect, record the difficulty, song time, camera and affected eye, then [compare the input and output of that draw](../verification/release-cases.md#fullscreen-effects-and-dynamically-created-cameras).

### Camera input flags

Each bit in `RequiredInputs` tells the host what to supply for this bundle. Offering a capability at setup leaves it unused until a draw qualifies.

| Bit | Host responsibility |
| ---: | --- |
| 1 | Supply the real eye views during fullscreen draws. |
| 2 | Publish directional and ambient lighting. |
| 4 | Draw eligible punctual light passes alongside the directional base. |
| 8 | Supply the stock bloom prepass and fog settings. |
| 16 | Request resolved camera depth before transparents. |
| 32 | Draw private caster depth for scene geometry before opaque color. |
| 64 | Supply the stock spotlight projection. |
| 128 | Draw the selected [transparent layer](#a-transparent-draw-before-refraction) before the opaque copy. |
| 256 | Publish [mesh lighting for mono camera targets](#offscreen-mesh-lighting). |
| 512 | Suppress [stale offscreen feedback](#offscreen-self-sampling) on identified targets. |
| 1024 | Keep [caster depth for fullscreen effects](#fullscreen-caster-depth) through the last reader. |
| 2048 | Supply lighting to [qualifying reflection cameras](#offscreen-mesh-lighting). |
| 4096 | Submit the tagged [opaque readers and foreground](#keeping-foreground-objects-out-of-refraction) together after publishing scene color. |
| 8192 | Supply [packed view normals and depth](#packed-depth-and-normals) to the selected fullscreen passes. |
| 16384 | Make the composed [transparent background](#particle-renderers) available to tagged particle readers. |

## Before the level

```mermaid
flowchart TD
    S["Original Windows 2021 bundle"] --> C["Check source CRC"]
    E["Chart events"] --> D["Collect material and pass pairs"]
    C --> A["Inspect objects, programs and resource reads"]
    D --> A
    A --> K{"Inputs available?"}
    K -->|No| X["Stop and report the blocker"]
    K -->|Yes| P["Prepare passes and bindings"]
    P --> O{"Rewrite needed?"}
    O -->|No| F["Reuse checked source"]
    O -->|Yes| B["Rewrite and verify archive"]
    F --> L["Load from memory"]
    B --> L
    L --> R["Keep the plan for this level"]
```

During scene setup, the loader reads the selected file once. BSLOP checks its Unity content CRC against `_windows2021` while decoding the original archive. A missing, zero or mismatched CRC stops that load. A draw-policy retry reuses the same private source bytes. If the converter rewrites the archive, it reopens the result and verifies the expected object changes and preserved data. The loader passes the selected image directly to [Unity's memory loader](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/AssetBundle.LoadFromMemory.html) without computing another CRC. The original file stays intact. There is no cross-level bundle cache.

The filename is a hint about the requested stereo build. `bundleWindows2019.vivify` usually targets double-wide single pass (SP) and `bundleWindows2021.vivify` usually targets single pass instanced (SPI). Either file can contain Unity 2019.4 data. Read the serialized version to select the reference player. [Inspect each pass and shader stage](../verification/StandaloneUnity/README.md#pick-the-input-and-view) for the actual selectors. Mixed layouts and programs without a stereo selector both occur.

The in-game loader selects the Windows 2021 build. For a paired Windows 2019 build, check [double-wide conversion](CONVERSION.md#double-wide-and-instanced-stereo) offline using that file's own `_windows2019` CRC and the matching chart. A map with only a 2019 build needs a separate playback check. Never substitute one build's CRC or infer that the two output images agree.

The loader gathers one request per distinct material address and pass from Blit events with a material, defaults missing or negative pass indices to zero and uses `_MainTex` as the source. Material-free copies still participate in [history analysis](#fullscreen-sources-and-history).

Use `PrepareStereoBlits` for a caller that exclusively owns the specified fullscreen draws. Use `PrepareStereoRendering` when the caller also owns scene capture and can pass its supported input flags. Both rendering methods accept `repairStaticEyes`. Only `PrepareStereoRenderingWithRepairs` also accepts the `StereoProgramRepairs` flags.

```csharp
if (originalCrc == 0) throw new InvalidDataException("Missing Windows 2021 content CRC.");

// One example request. Use each exact address and pass submitted by the caller.
var draws = new[] { new StereoBlit(materialAddress, passIndex, "_MainTex") };
var plan = BundleConverter.PrepareStereoRenderingWithRepairs(
    source, draws, shadowProfile, availableInputs, approvedRepairs,
    repairStaticEyes: true, sharedViewport: true,
    deferOpaqueReaders: true, expectedContentCrc32: originalCrc);

if (plan.SceneColorBlocker != null || plan.InputBlocker != null)
    throw new InvalidDataException(plan.SceneColorBlocker ?? plan.InputBlocker);

// Confirm global ownership and prepare the required inputs before loading on Unity's main thread.
var bundle = AssetBundle.LoadFromMemory(plan.BundleBytes ?? source);
if (bundle == null) throw new InvalidDataException("Unity rejected the prepared bundle.");
```

The example assumes two eyes with the same viewport, scissor and depth convention. Deferring opaque readers can change queue ordering. Opt in only where those conditions hold. Supply a verified `MissingAuxiliaryShadowProfile` or pass `null`.

The loader checks Unity's version and the digest of `unity_builtin_extra` once before allowing a missing trailing shadow pass to be omitted. It also checks the game build before offering repairs specific to the stock player. If this profile check fails, the loader can still prepare supported stereo and forward programs. The chart's bloom checks are independent.

A null `BundleBytes` means that no private archive was produced. Always check the blockers first. A cache must retain the plan and its exact image together. Its key must account for original bytes, draw requests, chart writers and history order, target profile, converter build, input capabilities and policies. Reprocess the original bytes when these change.

Two difficulties can select different passes of the same material. Pass every distinct draw request to a single preparation call so ownership checks see the whole chart. Preparing only the first event can miss a later stereo repair.

### Fullscreen sources and history

Unity's full-source blit supplies `_MainTex_ST = (1, 1, 0, 0)`. A mesh draw can instead inherit the saved texture scale and offset. A scale of zero on X repeats a single column across the display, even when the shader samples the right eye slice. For XR, the integration sets the transform, source and texel size on the draw's reusable property block. It clears the block after recording the command. This leaves the saved material and its use on scene objects untouched.

For a packed stereo shader, a two-dimensional source and a two-slice camera texture need different sampling instructions. [PackedFullscreen](../Integrations/Vivify/BSLOP/PackedFullscreen.cs) analyzes chart usage once. A material must be used by camera-to-camera draws on pass zero. The converter checks the actual shader reads before returning private source and optional history aliases in `PackedArrays`.

For a history reader, the chart must declare the named texture once, no later than the first copy. Each reader needs exactly one material-free copy from the camera to that texture with the same start, positive duration and stage. Vivify runs higher priorities first. Even the highest writer priority for that texture must be strictly lower than the reader's, so each reader sees the preceding image.

A conflicting writer, early destroy or override of the reader's history property can invalidate that order. The loader retries from the original bytes with the affected requests excluded from packed conversion. The other requests remain eligible. Two difficulties using the same bundle can therefore need different plans.

During rendering, the integration uses the original SPI eye selector and binds the current arrays for this draw only. The history reader waits for the first write after allocation or resize. Unsupported views, missing bindings and unwritten history skip the affected packed draw. A skipped draw leaves the preceding camera color available to later effects.

**Blended fullscreen draws.** A temporary destination can contain undefined pixels. A blend that reads those pixels can produce a flash or an opaque rectangle. For an isolated, qualified camera-to-camera effect after the main effect, [CameraBlend](../Integrations/Vivify/BSLOP/CameraBlend.cs) copies the current color to the temporary source, then loads and blends into the camera target. The two arrays must be distinct and match the full-eye layout, format and sampling state. The adapter checks the active effect, registered material and shader again at the draw. Report this as degraded because the chosen background can differ from the original destination. History and multi-effect chains keep their ordinary route.

#### Additional camera colors

A caller that owns several simultaneous full-eye color images can use [`StereoBlit.WithAdditionalColors`](../ShaderConversion/Contracts/StereoBlit.cs). For example, a draw might read the camera and a separately rendered mask.

```csharp
var draw = StereoBlit.WithAdditionalColors(materialAddress, 0, "_MainTex", "_MaskColor");
```

The caller must supply each named global with one known producer, matching size, orientation, sampler and eye order. Bind it before the draw and keep it alive through the read. The converter checks the compiled texture slots and promotes only the supplied color bindings. An ordinary noise texture stays two-dimensional. Material overrides, a missing variant binding or an extra scale or size input can prevent conversion.

Chart preparation preserves explicit additional-color requests even when the host also supports packed histories. The Vivify loader does not infer this contract from property names. An offline test that supplies these bindings explicitly establishes library support only. Use the dedicated paths for history and depth.

### Read the result

`Status` has one entry per request, including duplicates. It is independent of the scene-level result.

| Decision | Meaning |
| --- | --- |
| `Added` | The converter added stereo selectors and kept the original programs. A pass that generates its own color can gain stereo without sampling the requested source. |
| `PreservedStereoSelectors` | The existing stereo route declares an array input. Its selector can point to a corrected program. Check `PackedArrays` and the repair counters even when this status stays the same. |
| `UnboundSource` | The shader declares the requested 2D property, but the pass binds it in neither its plain nor its stereo programs. Check the draw’s other inputs, such as a history texture. This decision leaves the source binding alone. |
| `Shared` | The material, shader or requested draws have overlapping ownership. The dedicated conversion is left alone. |
| `Unsupported` | The requested input pattern could not be established. A procedural draw or a different texture binding can still produce an image. |

Check `RequiredInputs`, `OpaqueColorBindings` and `OpaqueTexelSizeBindings` independently. Check `PackedArrays[i]` against the request at the same index and reserve its private aliases. Reject conflicting chart textures or global-property writes. Keep the original plan for the entire level. A second preparation on private bytes cannot recover the original ownership arrangement.

### Select program repairs explicitly

| Flag | Evidence required and effect |
| --- | --- |
| `LayerParity` | A verified SPI vertex path writes a constant zero layer. Use the genuine physical instance parity for a host with two consecutive instances per logical object. |
| `CameraArrayBounds` | A proved two-element camera-position array is indexed with a raw value from the supported arithmetic pattern. Preserve indexes 0 and 1 and use positive zero for other values. |
| `PreferPhysicalCameraEye` | Requires `CameraArrayBounds`. Both derivatives must use the same interpolated Float32 TEXCOORD pair. Another read of the same camera array must use the genuine raster layer and all linked vertex routes must prove its origin. Use that layer for this camera lookup, even for coincidental raw values of 0 or 1. An unproved alternative keeps the bounded behavior. |
| `PointTopology` | A hull stage declares triangle output while every associated geometry consumer requires points. Emit points. Density and placement can differ. |
| `SpriteDestinationBlend` | For a qualified unlit sprite with an anonymous capture, blend against the current color target. Report the approximation through `ApproximatedSpriteBlend` and `SpriteBlendControls`. |

The converter retains original compiled programs. It redirects only eligible selectors. `LayerParityPrograms`, `BoundedCameraPrograms`, `PhysicalEyeCameraPrograms` and `PointTopologyPrograms` count changes to the corresponding programs. An asset name, a single constant zero or a texture property name cannot establish how a value is used.

With `repairStaticEyes`, the converter can correct a constant first-eye camera position in a qualified two-pass lit shader or an eligible native forward variant. The converter redirects those reads only if the original vertex stage produces the physical eye, the pixel input matches it, the mono program confirms the camera field, and the entire lighting conversion succeeds. The mono programs remain intact.

For an isolated `unity_StereoCameraToWorld` matrix pair, the [camera rewrite](../ShaderConversion/Rules/Original/MarkerlessStaticSpiRepair.cs) can use URP's `unity_StereoMatrixInvV`. The [bytecode change](../ShaderConversion.Core/Conversion/D3D11CurrentUrpForwardAdapter.CameraToWorld.cs) reverses the forward axis by negating the third column and preserves translation. A shared bank or an unrecognized read keeps the original binding.

For an owned fullscreen draw, `repairStaticEyes` also checks the [render-target array index](https://microsoft.github.io/DirectX-Specs/d3d/archive/D3D11_3_FunctionalSpec.htm#interpretedvalue_RENDER_TARGET_ARRAY_INDEX). A vertex shader can write the eye to `.y` beside an unused instance field in `.x` while the pixel shader reads `.x`. The [fullscreen rule](../ShaderConversion/Rules/MonoToSpi/StereoBlitRule.cs) requires exactly one stereo vertex and pixel pair with matching tier and keywords and no intervening stages.

When the mismatch is proven, the converter appends a pixel program with a corrected signature, declaration and scalar read. It redirects the existing selector and retains the vertex program, sampling operations and original program entries. `AlignedFullscreenLayers` counts repaired passes once, even if requested repeatedly. The status stays `PreservedStereoSelectors` because the keyword combination remains the same. Shared draws, ambiguous pairs and unproved inputs keep their existing path.

### Route object passes before loading

A material can reference another local shader through `UsePass`. For a [verified imported base](../ShaderConversion/Bundles/BundleConverter.ImportedDirectionalBase.cs), the converter resolves the shader and pass name against the bundle’s own dependencies. It leaves an ambiguous import alone. Preserving a render queue also leaves the order of equal-queue draws up to the renderer. Inspect overlapping surfaces in both eyes before relying on their order.

The adapter selects capabilities during bundle preparation. They can be combined with stereo repairs. They add no per-object update loop. The host must uphold the selected capabilities for the lifetime of every draw that uses the prepared bundle.

An untagged mesh pass can already run in URP but draw into only one eye. With `repairStaticEyes`, `UnlitForwardBase`, `NativeForwardVariants` and a shared viewport, the [single-pass mesh rule](../ShaderConversion/Bundles/BundleConverter.MonoUnlit.cs) can add a stereo selector to that same pass. It checks the compiled position, optional UV0 and color reads, native transforms, material values, 2D textures and time inputs. The fragment math, queue, culling, depth and blend controls stay intact, including property-driven states. A blend mode alone cannot identify a particle. Actual particle slots require a separate check of the generated vertex streams.

A mesh can emit its visible surface in the geometry stage. The [geometry rule](../ShaderConversion/Bundles/BundleConverter.StaticGeometry.cs) checks the vertex, geometry and fragment links for every authored mono and stereo choice. For a qualified unlit `ForwardBase`, it appends a `UniversalForwardOnly` pass with current stereo camera bindings. It keeps the original programs, queue, render state and any separate `ShadowCaster`. A geometry program can read the global AudioLink texture through verified direct loads. Audio response still depends on the live producer.

For packed mono shaders, ownership matters. A mesh and a fullscreen effect can both sample `_MainTex`. The [packed scene rule](../ShaderConversion/Rules/MonoToSpi/PackedStereoBlitRule.Scene.cs) accepts that name as an ordinary 2D texture only when every participating material has a verified mesh owner and the texture has no fixed binding. It checks the compiled texture and transform reads against the authored properties.

The packed mesh route also checks the vertex output used by the rasterizer, even when the fragment shader never reads position. All four lanes of `SV_Position` must be written on every path. A retained vertex loop cannot supply the only write or index native instance data. A material control in a mixed globals buffer needs a matching property declaration and verified mesh ownership.

A skybox can have no mesh renderer. Pass all skybox material addresses to `StereoSceneCompatibility(sourceLayer, destinationLayer, skyboxMaterials)` and keep the collection stable during conversion. Use equal layers to leave camera masks alone. The Vivify adapter collects addresses from the chart’s rendering settings. An eligible skybox receives a stereo view and eye slice for each instance. A mixed mesh and skybox group cannot use this ownership proof.

| Flag | What changes | What the host must supply |
| --- | --- | --- |
| `UnlitForwardBase` | Qualifying legacy base passes become selectable in URP. The plan validates the material, renderer and linked vertex and fragment programs before retagging. | A compatible native draw list. Check `RequiredInputs` and the capture bindings separately. |
| `NativeForwardVariants` | A verified family can use `SRPDefaultUnlit`, `UniversalForward` and `UniversalForwardOnly` once each in authored order. This includes [qualifying mesh outlines](CONVERSION.md) with a separate shell. The converter checks the relevant material keywords, probe choices, instance banks and stereo reads together. | Matching tag order, native instance data where used, and any directional inputs the result requests. This path assumes realtime, unshadowed draws outside proxy volumes. |
| `PreserveUnlitGlobals` | With `UnlitForwardBase` and `NativeForwardVariants`, a single unlit base pass can keep undeclared user Float32 scalars and vectors. A pixel shader may also keep the optional `_AudioTexture` after a direct float Texture2D read is verified. | Accept Unity’s defaults when no producer is present. Supply a compatible global to drive the effect. `PreservedGlobalPasses` counts these passes. |
| `RangeRelativeFalloff` | Converted point and spot programs approximate the legacy attenuation curve from squared distance relative to range. The outer 20 percent of the radius fades to zero. | The punctual input and pass contract. The default cone uses URP data. See [projected spotlights](#projected-spotlights) for the stock texture option. |

The following options also require `NativeForwardVariants`. The Vivify adapter checks the game and Unity versions, global values, enabled keywords and chart writers before offering these options. A conflicting write removes the affected option. A chart that controls `qualitySettings.softParticles` through `SetRenderingSettings` cannot assume soft particles stay off, even if its first change is late in the level. An unknown writer disables the optional inputs under review. If another mod can supply or change an input later, leave the corresponding flag off.

| Additional flag | Required contract |
| --- | --- |
| `DisableUnprovidedLightVolumes` | The optional light volume producer is absent. Only select the original disabled branch after proving the enable comparison and every guarded buffer and texture read. This preserves the rest of the shader, including its water and surface calculations. |
| `UrpEnvironmentColor` | Use the stock URP `_GlossyEnvironmentColor` RGB for a verified legacy indirect specular read with glossy reflections disabled. Neither field may be overridden. This approximates the ambient color. |
| `DirectionalVertexLighting` | Supply the directional light and ambient probe. Keep `VERTEXLIGHT_ON` off and additional vertex-light colors at zero in rows 7–10. This path does not add legacy per-vertex lights. |
| `InactiveSoftParticles` | Soft particles must remain disabled. A shader with only a mono soft variant can use its compiled non-soft stereo variant when the linked pair qualifies. |
| `MissingDefaultScriptAssembly` | No `Assembly-CSharp` assembly or remapping can supply that component. A typed reference from the missing assembly may be secondary to a valid renderer. This flag neither removes scripts nor makes a script an eligible draw owner. |

The converter checks serialized references before accepting a renderer. A non-instanced terrain can qualify with a standalone material and a local heightmap. Splat maps, terrain shader families and baked lightmaps are outside that proof. A stock UI Image may share a tag-only material with a qualifying renderer when the pass and stencil behavior are preserved. Hardware tiers can share a proof only when the corresponding compiled programs and metadata agree.

When an eligible unlit pass moves from `ForwardBase` to `SRPDefaultUnlit`, the converter updates matching pass types in its `ShaderVariantCollection` in the same operation. The shader reference and keyword set stay intact. Mixed or ambiguous warmup keys keep that shader on its prior path. In packed player data, the proof pairs the actual stored vertex and fragment variants and checks the instance layout before retagging.

The optional globals policy leaves the shader and material bindings intact. It does not add a property or set a global. A material override can hide later global updates. Unity's default texture can produce a flat color while numeric inputs remain zero. An unresolved arbitrary texture still needs its own producer. The policy excludes scene captures, camera and lighting inputs, and the native bloom pass.

For example, a vertex shader may calculate spherical harmonics and write the result to an interpolator that no linked fragment reads. The converter can retain those instructions when their values cannot reach position, a system output or a consumed semantic. A live lighting read requires a separate input proof. A particle that samples a scene capture must also retain its verified texture binding. A shader whose ownership or inputs remain unresolved keeps its previous route. Count the verified unlit passes in `UnlitForwardPasses`. A successful bundle load alone says nothing about the visibility of other passes.

`StereoRenderingInputs.NativeBloomFog` is a host capability. The Beat Saber 1.47 gameplay camera publishes the bloom prepass and fog parameters. The adapter withholds this capability when the chart declares a culling camera, can disable the bloom prepass or competes for the fog keyword or its bindings. `NativeBloomFogPasses` counts prepared passes that use these inputs, including eligible lit meshes. This capability alone requires no additional camera hook or texture copy. Other hosts should opt in only when the same inputs exist before the draw.

When a chart explicitly requests `DepthTextureMode.Depth`, the verification adapter enables depth on that camera’s existing URP camera data. It records the previous option and restores it when the request ends if the override is still in place. This uses URP’s normal depth production. Draws that run before the copy can still see a fallback texture.

With `StereoRenderingInputs.NativeTransparentDepth`, the host can supply stock URP depth for an eligible **named** capture with one unlit transparent base pass. The route needs `UnlitForwardBase`, `NativeForwardVariants` and a shared viewport. The existing scene-color pass requests depth alongside color before transparents, with two eye slices. A chart that writes the depth inputs cannot use this route. An opaque camera copy can still miss earlier transparent draws.

A shader that samples depth before the normal camera copy can see an empty image. A later copy can include a sky mesh that never contributed to legacy depth. With `StereoRenderingInputs.OpaqueDepthPrepass`, the [depth reader rule](../ShaderConversion/Bundles/BundleConverter.OpaqueDepth.cs) can redirect a verified stereo read to `BSLOP_OpaqueDepthTexture`. It keeps the material queue and the original mono program. The [adapter](../ShaderConversion.URP/StereoSceneInputs.cs) draws opaque `DepthOnly` or `ShadowCaster` passes into a private single-sample depth array before opaque color. This adds a renderer list and a two-slice texture only when requested. Objects without a compatible depth pass are absent from that texture.

The private texture respects the current XR hidden-area mask and camera culling. A camera drawing directly to an XR swapchain can use a different vertical origin from the sampled depth texture. When this pass runs, it requests an intermediate target from URP to keep both images aligned. This can add a resolve. Check a known surface at the same pixel in each eye, including on a camera that normally requests neither depth nor opaque color. Compare caster coverage against the [current game](#what-the-host-supplies).

A double-wide mesh can use the same prepass even when only one keyword variant reads depth. Its early and late materials keep their original queues. The converter traces the projected XY and W into the depth sample, preserves an eligible per-eye bias and uses the eye to select the array slice. A fog or soft-particle fragment can have no eye scalar of its own. In that case BSLOP brings the eye in through the vertex link. A later sample of a material texture must use separate input coordinates and keeps its original sampler and 2D texture. Only the new stereo reader receives the private binding. A saved depth override, a conflicting alias or an unproved projection excludes that shader from the repair.

Check the camera that produced each texture. In two realtime probes, one captured on activation and one refreshed every frame, the fog programs sampled a gray `UnityDefault2D` in 1.44.1 and a black `_CameraDepthTexture` fallback in 1.47. The game's sky draw also selected a different bloom fog variant. Restoring either input alone left the reflections dark. A black texel can also represent real far-plane depth, so BSLOP does not infer a missing texture from its color.

To isolate a dark reflective material, compare the cube faces at the mip levels sampled by its shader. Replay both draws with the same constant reflection, first black and then gray. If both controls match, inspect the probe's sky, fog and depth inputs before changing the material. For a probe that renders once, verify that any diagnostic recapture reproduces the original texture closely enough to diagnose the difference.

### Fullscreen caster depth

A transparent screen that writes depth can dominate a later fullscreen effect. If the original effect used an opaque caster prepass, offer `StereoRenderingInputs.FullscreenOpaqueDepth` and set `useOpaqueDepth: true` on each exclusive `StereoBlit` reader. Packed texture support is independent. The [converter](../ShaderConversion/Bundles/BundleConverter.OpaqueDepth.cs) checks the linked eye selectors for color and depth and redirects only the stereo depth binding. It preserves the executable, local variants and mono path. Every material sharing the shader must qualify.

The adapter requires an explicit main-camera depth request by the first blit, with no competing depth mode or binding. It also declines the redirect if `CreateCamera` uses the main camera ID (`_Main`), since that event can override the same settings. It resolves `FullscreenDepthMaterials` once. An active reader uses the existing private depth pass, shared with scene geometry when both need it. The render graph keeps the texture alive through the effect. The adapter reports this as degraded because the set of URP casters can differ from the original.

### Packed depth and normals

Some outlines read `_CameraDepthNormalsTexture`. An ordinary depth image lacks the view normals, and a world-normal texture lacks the expected encoding. Check the selected pixel program and the camera mode at the time of the draw.

The [loader](../Integrations/Vivify/BSLOP/BlitBundleLoader.cs) looks for an explicit `DepthNormals` request on the main camera and an eligible camera-to-camera blit. The [converter](../ShaderConversion/Rules/MonoToSpi/PackedStereoBlitRule.DepthNormals.cs) checks the requested pass, the SPI array binding and the compiled sample. A competing material property, chart writer or incompatible selector rules out this route. Inspect `FullscreenDepthNormalsReaders` for the precise material and pass pairs. A new input requirement can leave the entire converted bundle byte-identical.

For a live reader with that mode enabled, the [adapter](../ShaderConversion.URP/PackedDepthNormalsPass.cs) draws the camera's eligible opaque geometry into a private two-slice RGBA8 target using the player's built-in depth-normals shader and a private depth attachment. Readers in that camera graph share the result. The fullscreen draw receives the image through its property block. No reader means no replacement draw.

Report this as degraded. Replacement geometry can differ from authored cutouts, deformations and multi-pass silhouettes. Compare the sampled slices, the first and last active frames and the effect outside that interval.

### Which lighting settings apply

URP can draw a pass with no `LightMode` tag even when its legacy light inputs are missing. For a single untagged mesh pass, the converter checks for direct reads of light direction and color, verifies the authored material selectors and unbaked owners, and rebinds the existing stereo programs. It leaves the pass untagged. A panorama drawn on a mesh can use this route.

Beat Saber 1.44.1 ships with Built-in forward rendering, a pixel-light budget of zero, hard shadows and a 30 m shadow distance. A chart can override those values. In Beat Saber 1.47 the legacy quality profile still reports 30 m, but the active URP asset disables main and additional lights and sets shadow distance to zero. Check the active pipeline and the camera before assuming that a legacy quality event produced a shadow map.

The adapter supplies qualified legacy light values without switching the game's quality profile. It accounts for the older intensity calculation on compatible lights. A light's color, a shadow caster and a shader that samples a shadow texture are separate requirements. A converted unshadowed variant can draw correctly while still losing occlusion.

`UnshadowedMeshShaders` counts shaders prepared with an unshadowed variant. For an ordinary stereo mesh, the [receiver check](../ShaderConversion/Bundles/BundleConverter.NativeReceiver.cs) looks for a renderer with Receive Shadows enabled and a matching compiled `SHADOWS_SCREEN` variant that actually samples the screen shadow array. Material-owned bindings and ambiguous selectors are excluded from this check. The diagnostic leaves the draw and bundle bytes unchanged. A nonzero count flags a potential loss of occlusion. Whether a shadow was visible at a particular time also depends on the light, the caster and the camera.

When comparing versions, start with the source game's published profile and apply chart events in time order. An omitted distance inherits the active value. An explicit zero or disabled shadow setting must stay off. A one-time decision from the initial settings is valid only for a static policy. The 30 m value is specific to this source profile.

### Native directional shadows

Use `StereoProgramRepairs.NativeMainLightShadows` only if the host controls the URP shadow contract. The stock 1.47 adapter leaves this option off. The [receiver conversion](../ShaderConversion/Bundles/BundleConverter.NativeReceiver.cs) adds an optional `_MAIN_LIGHT_SHADOWS` selector alongside ordinary lighting. `StereoBlitResult.NativeMainLightShadowPasses` counts the prepared passes. It says nothing about whether the camera has rendered a shadow map.

The host needs URP 17.3, a single hard-shadow cascade and the same directional light for the lighting buffer and shadow map. Select the variant only when URP supplies `_MainLightShadowmapTexture` and `LightShadows`. Leave the keyword off otherwise. Preserve the qualified mesh owners, standard positions with W equal to one, shared stereo viewport, and the absence of instancing, lightmaps and proxy volumes. Do not override the shadow bindings from a chart or material property block.

The converter leaves pipeline assets, cameras, lights and quality settings untouched. A chart's legacy shadow distance alone cannot enable a disabled [URP main light](https://docs.unity3d.com/6000.3/Documentation/Manual/urp/universalrp-asset.html). Treat missing occlusion, different cascade splits and lower shadow resolution as potential visual differences. This path covers neither point and spot shadows nor soft shadows.

For intermittent loss, inspect the caster matrices and depth writes for each camera before changing the receiver. In 1.47 Mock XR the game's arc mesh used `float.MaxValue` for its bounds depth. The main camera produced a non-finite matrix and an empty atlas while another camera still produced valid depth. Finite renderer bounds restored the shadow with the original arc geometry and identical bundle bytes. A second control disabled shadow casting on pooled arcs whose shader had no caster pass. This prevented invalid matrices on two charts. BSLOP leaves game-owned bounds and caster flags untouched.

### Two directional lights

The [shared lighting producer](../ShaderConversion.URP/StereoSceneLighting.cs) can supply a second directional light through ambient spherical harmonics in the existing shader buffer. On the pinned 1.47 player this applies to two visible, uniformly masked realtime lights with automatic priority, no cookies or color temperatures, no light layers, no URP main light, zero pixel-light budget and an empty ambient probe. An explicit chart sun or unknown writer disables the adjustment.

A shadow-casting primary can receive fill from an unshadowed secondary. If both lights request shadows, the secondary contributes fill only when the primary has strictly higher intensity. The second light contributes no shadow map.

For identical unshadowed lights under the same parent, the adapter uses the later sibling as the direct light and the earlier one as fill. This tie-break is an approximation. The original culling order can differ between players. The adapter leaves scene lights, the global probe and the camera unchanged. It does not reconstruct missing shadow maps.

**Layer-specific pairs.** If separate sibling pairs light different physical layers, one camera-wide light can leave another layer dark. The [converter](../ShaderConversion/Bundles/BundleConverter.LayeredDirectional.cs) verifies each pair, receiver ownership and the compiled direct and ambient reads. It marks eligible subshaders and reports the layer mask. The [adapter](../ShaderConversion.URP/LayeredLighting.cs) binds a shared buffer per eligible layer to the matching slots on preloaded map instances. A tracked culling override can invalidate fixed layer ownership and disables this route.

For each camera the two visible lights must still be the registered pair. The stronger light supplies direct color, with culling order breaking a tie. The other contributes ambient fill. Missing or ambiguous pairs use the ordinary camera values. Teardown releases the private binding while preserving other slot properties.

### Projected spotlights

The [spotlight conversion](../ShaderConversion/Bundles/BundleConverter.PunctualLighting.cs) can keep the compiled projection, forward-facing test and alpha lookup for an ordinary spot light. Offer `StereoRenderingInputs.ProjectedSpotCookie` only when the player supplies Unity's stock `Soft` texture at default resource 10001. The converter resolves the serialized external reference by identity and writes the reference into a hidden texture property on the shader. It copies no texture data. A missing or ambiguous reference or a conflicting property leaves the URP cone path available.

If the result requests this input, compute the spot matrix's fourth row as the third row times `2 * tan(outerAngleRadians / 2)`. Keep XYZ in world units for the radial attenuation. The existing punctual pass supplies those rows. The formula applies only to an additive spotlight pass. A spot in the original [vertex light list](#shared-light-selection) follows different math. Custom light cookies and cast shadows still require their own producers.

### Optional native conversions

The stock 1.47 adapter requests eligible native mono meshes, their globals, single-directional billboards, unshadowed mesh fallbacks and unlit tessellation. It can supply per-object lights for meshes and billboards. Zero-fade shadows and shared four-light selection require separate host evidence. Check the contract for every camera and every animated use of the material. One frame without shadows cannot prove that shadows stay disabled.

| Option | What the converter can use | Required conditions |
| --- | --- | --- |
| `NativeMonoDirectionalMeshes` | A stereo variant for a non-instanced mesh. A [standalone forward base](../ShaderConversion/Bundles/BundleConverter.MonoDirectionalMesh.cs) can follow a removable, unread capture. Its fragment can use ambient lighting or read the main light from the directional bank. | Native variants, shared viewports, one directional light, no additional lights or local probe contribution. Preserve native reflections. All owners must agree on probe and shadow use. A verified bloom read needs `NativeBloomFog`. CPU mesh particles also need `NativeParticlePasses`. |
| `PreserveNativeMeshGlobals` | Authored globals, camera inputs, inline samplers and optional AudioLink bindings on that path. | Preserve Unity's named inputs, defaults, opaque ordering and depth state. |
| `ZeroFadeShadowFallback` | Retain the legacy shadow sample without its fade. | Both mesh options above, matching default texture and sampler, zero fade everywhere, no screen-shadow producer and no binding for `_BSLOP_AbsentLegacyScreenShadow` or its companions. |
| `UnshadowedMeshForwardFallback` | An authored unshadowed variant, including qualified normal, emission and alpha variants. An unbaked mono mesh can also use its shadow-free pair when legacy screen shadows are unavailable. | Native variants, shared viewports, directional inputs, native per-draw data and reflection probes. Baked lightmaps and proxy volumes disqualify the shader. Report `DirectionalLighting.UnshadowedMeshShaders` as degraded. |
| `SingleDirectionalVertexBillboard` | A legacy vertex-lit billboard with directional and ambient terms. | Native particle passes, shared viewports, plain stereo selector and a single light shared by the draws. |
| `BillboardVertexLighting` | Authored four-light vertex calculations on a billboard body or generated trail. | Native particle passes and `DirectionalVertexLighting`. Supply identical light data and ordering for all draws sharing the bank. Check `DirectionalLighting.BillboardVertexLightingShaders`. |
| `PerObjectBillboardLights` | A billboard body gathers up to four lights per vertex using the renderer's own indices. | Requires native particle passes, shared viewports, `DirectionalVertexLighting` and `PerObjectFragmentLights`. Explicit `BillboardVertexLighting` takes precedence. Check `DirectionalLighting.PerObjectBillboardLightShaders`. |
| `SharedFragmentLights` | A mesh's authored `VERTEXLIGHT_ON` fragment can evaluate up to four lights in the base pass. No separate point or spot pass is added for that shader. | Native variants and directional inputs. Certify the [shared light selection](#shared-light-selection) for every draw. Check `DirectionalLighting.SharedFragmentLightShaders`. |
| `PerObjectFragmentLights` | A non-instanced mesh can use its own first four light indices for the same authored fragment calculation. | Native variants, directional inputs and a host that supplies [per-object light selection](#per-object-light-selection). Check `DirectionalLighting.PerObjectFragmentLightShaders`. |
| `NativeTessellatedUnlit` | Authored triangle patches and all five linked stages, including stereo geometry emission. The 1.47 verification adapter requests this for the stock pipeline. | Native unlit variants and shared viewports. Materials that enable GPU instancing need a complete instanced family. Supply `NativeBloomFog` for the verified fog branch. Otherwise expect the authored fog-free variant. |

With `PointTopology` enabled, the converter can also retain a separate shadow caster on a non-instanced tessellated mesh. The color pass must need point repair and its stereo lighting variants must have identical programs and bindings within each stage. The converter relocates the geometry stage's stereo view matrices and preserves a verified fixed camera-position read for tessellation. The topology approximation still applies.

#### Shared light selection

Some shaders use the legacy vertex light list in the **fragment** program. A spotlight on that list can light a surface outside its cone. Replacing it with an extra spotlight draw can darken the surface even when the mesh and texture loaded correctly.

Opt in only if the same ordered lights serve every affected renderer throughout the scene. Account for prefab instances, range, layer masks, light priority and animation. If a draw needs a different list or a separate per-pixel light, leave the option off. A global keyword value cannot establish the original per-draw selection.

Check which program ran before interpreting its constant buffer. Unity can leave values in the four-light rows when the active variant reads only ambient and directional inputs. Compare the instructions and the rows they read on two meshes with different light coverage. Repeat across the animation that changes the active lights.

The [variant check](../ShaderConversion/Bundles/BundleConverter.FourLightVariants.cs) requires matching vertex executables and bindings, actual reads of the eight light rows and compatible fragment metadata across the selected stereo variants. The bundle must contain one to four realtime point or spot lights using Auto or Force Vertex, all layers and no cookies. These settings alone cannot prove which lights reach the renderer. A failed match leaves the ordinary forward conversion available.

When either four-light count is positive, supply rows 24–31 of the [directional buffer](../ShaderConversion/Bundles/BundleConverter.DirectionalLighting.cs). Rows 24–27 hold world X, Y, Z and attenuation, one light per lane. Rows 28–31 hold one color per light. Zero the inactive colors. Keep `VERTEXLIGHT_ON` off. Both features use the existing stereo selector and share these rows.

#### Per-object light selection

Use this option only when Unity supplies valid `UnityPerDraw` light counts and indices. The [converted program](../ShaderConversion.Core/Conversion/D3D11CurrentUrpForwardAdapter.PerObjectLights.cs) reads `unity_LightData.y` and `unity_LightIndices[0]` per mesh fragment or billboard vertex. It gathers the corresponding positions, attenuation and colors for the original four-light calculation. This adds shader work without an extra draw. Keep object instancing and the global `VERTEXLIGHT_ON` keyword off.

The billboard path needs a [qualified particle pass family](../ShaderConversion/Bundles/BundleConverter.ParticlePasses.cs) and an authored stereo vertex-light variant. The renderer must own a single billboard body with default streams, no shadow or probe inputs and no trail slot. A missing program pair, conflicting light input or active capture prevents this conversion. The shared billboard path has separate requirements.

When `PerObjectLightShaders` is positive, allocate the reported `ByteSize` of 1,280 bytes, even if only billboards use it. Keep the original 48 rows intact. Write world positions with attenuation in W to rows 48–62 and matching colors to rows 64–78. Use Unity's actual index order after culling and remapping. Fill unused entries and the fallback pair at 63 and 79 with `(0, 0, 0, 1)` and black. Inactive or out-of-range indices select that pair. Test two objects whose light lists differ.

The [binding check](../ShaderConversion/Bundles/BundleConverter.PerObjectLights.cs) takes priority over shared fragment selection when both options are enabled. Enable both only when the host can also satisfy every draw left on shared selection. The library leaves camera culling and URP limits unchanged. Slots 0–14 are a storage limit. A culled light cannot be recovered by the shader.

The 1.47 adapter reports this route as degraded. Unity can include a directional light in the first four indices. Its entry stays dark to avoid counting it twice. A local light pushed beyond those four slots then loses its contribution.

- **At setup**, the adapter requires disabled main and additional light modes, no rendering layers, zero pixel lights and `VERTEXLIGHT_ON` off. It checks the whole chart for conflicting writes. A `SetRenderingSettings` event that sets `qualitySettings.pixelLightCount`, even late in the level, leaves the separate additive path available where supported.
- **For each eligible camera**, the existing lighting pass requires Forward rendering with per-object light data, no selected main light, and no active additional lights, light layers or shadow inputs. It requests light indices, fills a reusable 32-row buffer in culling order and restores the flag if it changed it. If the view fails these checks, the local rows stay dark. An already converted shader cannot switch back to a separate additive pass for that view.

#### Offscreen mesh lighting

A single-slice render texture selects a different shader variant from a stereo headset. Offer `StereoRenderingInputs.OffscreenLighting` only if the host can supply the same indexed light data for those camera draws. The converter checks the target, camera culling masks, renderer layers and compiled fragment variants. An overlapping camera without that binding, an unknown mesh layer or an incomplete variant family prevents the optional mono rewrite. A valid stereo conversion can still proceed.

When the plan requests this input, [register the prefab targets](../Integrations/Vivify/BSLOP/LegacyCameraTargets.cs) during setup. The adapter brackets draws to those 2D targets with its existing light passes and clears the registrations on disposal. Dynamically reassigned targets and unrelated cameras need their own ownership check. One camera-wide directional light cannot reproduce independently animated lighting for several disjoint receiver layers.

Realtime reflection probes render each cubemap face with mono variants too. A host offering
`ReflectionLighting` must supply the prepared lighting for reflection cameras whose culling mask
intersects `ReflectionLightingLayers`. The [adapter](../ShaderConversion.URP/StereoSceneInputs.cs)
reuses the light passes and skips scene color feedback for these cameras. A baked probe,
an unknown receiver layer or an unserved overlapping camera cannot establish this path.
Check the reflected surface and the cubemap face separately. Missing fog depth and stripped
shadow variants can still affect the image.

#### Offscreen self-sampling

In a direct D3D11 render, sampling the active color attachment can yield an unbound input. Rendering into an intermediate can expose the previous frame instead, feeding the image back into itself. Offer `OffscreenSelfSampling` only for targets with no independent history owner.

The [feedback check](../ShaderConversion/Bundles/BundleConverter.OffscreenFeedback.cs) follows a unique full-clear perspective camera target through material references, renderer layers and compiled mono texture reads. Resolve `SelfSampledColorTargets` to the actual textures during setup. For an eligible mono camera rendering into an intermediate, the adapter clears only the old destination before rendering. The completed image stays available to later cameras and both eyes. This is a **degraded** approximation of an unbound read. Shared writers, partial viewports and cameras preserving color keep their original behavior.

One camera in a prefab can create several live writers. Supply a `feedbackWriter` predicate to [`StereoSceneCompatibility`](../ShaderConversion/Contracts/StereoBlit.cs) to check this during preparation. The converter follows the camera's transform parents and passes the unique root asset address to the predicate. It declines ambiguous addresses. The Vivify adapter requires exactly one spawn and rules out pooled use. Hosts that omit the predicate must ensure one live writer themselves.

#### Dedicated camera layers

If the host renderer excludes a layer used only by an auxiliary camera and its geometry, pass a `StereoSceneCompatibility` with a reserved visible destination. The stock 1.47 adapter offers layer 1 for layer 17. The [layer check](../ShaderConversion/Bundles/BundleConverter.DedicatedLayer.cs) moves the camera mask and the complete group in the private bundle together. It declines the change if the destination is occupied, another mask distinguishes the two layers, or an object has an unsupported component. `RemappedLayerObjects` counts moved objects. The host’s global layer settings stay unchanged.

#### Ordered light-record cameras

Some effects use an orthographic camera to build a texture of light records. A clear pass and a series of depth-tested stencil passes initialize the rows before geometry writes the records. Selecting only the first pass can leave a valid texture full of zeroes.

With `OrderedLightRecordCamera`, the [converter](../ShaderConversion/Bundles/BundleConverter.OrderedLightRecords.cs) creates private shader and material copies, orders their slots and extends the affected preload lists. The original camera, texture and compiled programs stay intact. `OrderedLightRecordEmitters` counts redirected writer slots. This needs no new camera callback.

The stock URP adapter supplies a `LightRecordCameraFilter` at preparation time. It accepts one untransformed, non-pooled producer instantiated by the start of the chart on the isolated layer. The producer must remain active through the last receiver. Duplicate spawns, ambiguous destruction, culling overrides or a conflicting camera leave the original passes in place. The converter separately verifies the prefab address, camera order, single-submesh clear mesh, writer slots and [projection and stencil sequence](../ShaderConversion/Bundles/BundleConverter.OrderedLightRecordPrograms.cs). The adapter also recognizes the target player's built-in quad.

If the chart destroys the producer, each receiver needs its own unambiguous destruction time. Vivify's `DestroyObject` consumes a screen texture before a prefab with the same ID. A texture collision or a reused receiver ID therefore cannot establish that every receiver has retired.

A different host must establish the same ownership and lifetime guarantees before opting in. Verify the original Float32 and depth/stencil resolve, record order and values, and the receiving draw in both eyes. A successful load alone cannot establish any of these.

### Particle renderers

**Particles that sample the scene.** An opaque copy can omit most of the background behind a transparent particle. For a named capture with proven particle ownership, [the converter](../ShaderConversion/Bundles/BundleConverter.ParticleColor.cs) checks renderer order and excludes known later slots. The [adapter](../ShaderConversion.URP/TransientParticles.cs) draws only the tagged readers after ordinary transparents. It first looks for a compatible image already published by the game. If that image disappears it can copy a suitable intermediate target or use the earlier fallback. It never samples the active destination in place. This is degraded because a shared image cannot reproduce every distance tie within the transparent queue.

An active particle system can simulate correctly while its renderer writes no visible color. Check the body material and the trail material independently. The [pass analysis](../ShaderConversion/Bundles/BundleConverter.ParticlePasses.cs) starts from a material used by a particle renderer. The host must support `UnlitForwardBase`, `NativeForwardVariants` and `NativeParticlePasses`.

| Compiled layout | How the converter handles it |
| --- | --- |
| Two or three untagged or `Always` passes, with a colorless or alpha-only pass before RGB or RGBA | Match the stereo vertex, fragment and any geometry programs across the pass family. Assign `SRPDefaultUnlit`, `UniversalForward` and, when needed, `UniversalForwardOnly` in source order. Preserve the programs, blend state and write masks. |
| Unlit `ForwardBase` with procedural instancing | Verify the ordinary and procedural variants and [Unity's particle binding layout](../ShaderConversion/Programs/UnityBindings.cs). The instanced path uses the original 56-byte `unity_ParticleInstanceData` records. Unity owns instance data, mesh colors and UV shifts. |
| Transparent lit particle surface on a mesh or billboard | With `UnshadowedMeshForwardFallback`, use the ordinary stereo forward variant only when all owners, blend states and material keywords qualify. Check emission and reflection inputs. If a selected variant samples depth, verify its eye index and require `NativeTransparentDepth` from the host. Local lighting can still differ. |
| Mesh shader used as a billboard's trail | Check the second material slot independently. A two-slot billboard with default streams and no shadow or probe inputs can use the unshadowed mesh path for its trail. The first slot keeps its own shader and material. |
| Textured billboard or trail with only mono programs | On a shared viewport, verify each [texture transform and camera read](../ShaderConversion/Bundles/BundleConverter.MonoTextureParticle.cs) before adding a stereo selector. Keep the original mono programs. |
| One [untagged transparent pass](../ShaderConversion/Bundles/BundleConverter.MonoUnlit.cs) shared by meshes, billboards or trails | Verify fixed alpha blending, native position, color and UV channels, ordinary materials and default particle streams. Add stereo projection and eye routing to the vertex program. Keep the fragment bytecode and renderer slots unchanged. |

A trail can also inherit a shader queue above 5000, outside URP's normal draw range. The [queue check](../ShaderConversion/Bundles/BundleConverter.SceneColor.cs) can move one private material to 5000 when every owner uses it in the second slot of a two-material particle renderer and that queue is free in the bundle. It leaves valid queues, explicit material overrides and ambiguous ownership unchanged. `BoundedTrailMaterials` reports this ordering approximation. Other content in the scene can still draw at 5000.

Unity still controls emission, trails, visibility and native submission. These rules cannot produce missing geometry or solve arbitrary lit, deferred or custom-buffer layouts. A shader that needs a live screen copy requires separate capture support. For verification, isolate the active renderers at an authored cue and compare both eyes with and without their contribution.

### TextMeshPro fonts

A legacy font can contain the right atlas and still trigger Vivify's fallback. Older `TMP_FontAsset` data stores the default material in `material`. The target player reads `m_Material`. An empty reference can make a complete font look unusable to the loader.

1. The stock 1.47 adapter requests serialized field upgrades during the same write as shader conversion. The [converter](../ShaderConversion/Bundles/BundleConverter.FontMaterial.cs) follows the local MonoScript and checks each top-level field against the embedded type tree. It preserves the font, atlas, material and component payloads. The older `LegacyTextMeshProMaterial` option remains available for font material pointers alone.
2. Legacy shaders read signed distance scale from `UV1.y`. The current TextMeshPro mesh writes it to `UV0.w`. With `LegacyTextScale`, the [vertex rewrite](../ShaderConversion.Core/Conversion/DxbcTextScale.cs) checks the sign comparison and multiplication by `_GradientScale` in every variant and redirects those reads to `UV0.w`. On the new mesh, `UV1.y` varies across the corners and can split a letter into triangles.
3. Add `UnpackedTextMapping` when the producer also supplies face and outline coordinates in `UV1.xy`. The converter can replace the legacy four-instruction unpack from `UV1.x` with a direct read. It checks the constants, component order and lifetime of intermediate values. The original atlas coordinates, texture transforms and fragment programs stay intact.
4. On the verified 1.47 player, [the text adapter](../Integrations/Vivify/BSLOP/LegacyTextMaterials.cs) keeps supported shaders carrying the converted subshader tag `BSLOP_TEXT_UV=1`. It fills a missing shared slot from the font while preserving styled overrides. For a legacy stock shader it can use a compatible player shader if the primary atlas, property layout and pass count agree. Missing fonts or glyphs still need a fallback.

A corrected glyph layout can still lack an instanced stereo pass. With `repairStaticEyes`, `sharedViewport` and `NativeForwardVariants`, the converter can add SPI variants to a single vertex and fragment pass with matching mono and double-wide selectors. It uses the corrected text vertices and keeps the atlas and other declared 2D material textures. An unsupported stereo layout leaves the independent glyph repair in place. `RetargetedTextShaders` counts layout repairs. Check `RepairedEyeShaders` and the resulting selectors separately for stereo coverage.

Unity lists [`FormerlySerializedAs` as an Editor-only migration](https://docs.unity.com/en-us/engine/6000.3/manual/programming-environment/code-reload-serialization/script-serialization/how-unity-uses). The player can lose a reference even when the original font and texture survived. Use `StereoSceneCompatibility` with `upgradeSerializedFields: true` for chart conversion, or [`BundleUpdater`](../ShaderConversion/README.md#bundle-preparation) for ordinary bundles.

| Serialized owner | Eligible change | Required evidence |
| --- | --- | --- |
| `TMP_FontAsset` | `material` → `m_Material` | A single material pointer with a 32-bit file ID and 64-bit path ID. |
| `TMP_SpriteAsset` | The same material rename and `m_SpriteGlyphTable` → `m_GlyphTable` | Both fields must have compatible layouts, including each metric, rectangle and sprite reference in the 64-byte glyph. A mismatched list prevents a partial repair. |
| `TextMeshPro`, `TextMeshProUGUI` or the supported `HMUI.CurvedTextMeshPro` | `m_enableWordWrapping` → `m_TextWrappingMode` | An aligned legacy byte with the original false/true mapping to NoWrap/Normal. |

Missing or external script identities, ambiguous names and incompatible layouts leave the affected definition unchanged. `RemappedSerializedFields` counts field definitions across all eligible types. `RemappedFontMaterialTypes` counts the font subset. Neither counts instances.

The [ownership check](../ShaderConversion/Bundles/BundleConverter.TextScale.cs) requires a local TextMeshPro font or component for every material. Each mesh renderer needs a matching component on the same object. An unrelated owner or an unsupported variant excludes the whole shader. `RetargetedTextShaders` counts successful conversions. Leave both layout options off for legacy mesh producers.

For a font's default material, the converter follows typed world-space text references through the font and its fallback fonts. The text component and the sole mesh renderer must agree on the material. Both slots may be empty when the font supplies the default. A missing cached renderer reference is acceptable when the object's components establish ownership. UI use, ambiguous ownership or an incompatible atlas prevents the non-emissive fallback.

**Comparing fonts.** Check the reference player's log for `Repairing broken TMPro component on prefab`. A loader can replace a missing font material with the game's default font. This changes glyph widths, alignment and bloom even at identical transforms. Compare the live font, atlas, material and mesh bounds before diagnosing a projection error. If the reference uses a substitute, it cannot establish the appearance of the authored font.

**Bloom and opacity.** Beat Saber can use camera alpha as an emission signal. Plain letters can then wash out even when their RGB and atlas are correct. With both layout options, `NonEmissiveText` can change the source alpha factor of a premultiplied text pass from One to Zero. The destination factor stays OneMinusSrcAlpha, so letters cover background bloom without adding their own. RGB blending is unchanged. The loader reports this approximation as degraded and the result exposes `NonEmissiveTextShaders`.

Enable it only on a certified bloom target. A transparent intermediate can need glyph opacity. The converter retains alpha for UI, keyword-bearing materials, custom blend states and bundles with cameras, reflection probes or render textures. The 1.47 adapter also declines the option for declared targets, camera events, material or global overrides, and blits with explicit routing. A host that changes targets or enables glow dynamically should leave it off.

### A transparent draw before refraction

If the refracting surface itself is missing, find its mesh draw first. A packed player shader can need both a [compatible pass tag](CONVERSION.md#a-transparent-mesh-after-an-anonymous-grabpass) and the correct camera image. Check `NativeTransparentDepth` in the plan when the fragment program samples camera depth. Verify the depth and color slices for each eye before changing timing or queues.

First identify what the capture should include. A foreground note or saber can appear again inside glass if the sampled image already contains it. A later capture can restore an omitted background and also include unwanted foreground geometry. Moving the copy earlier can reverse both effects.

Use the [standalone scene-color control](../verification/StandaloneUnity/README.md#isolate-an-effect) to inspect the opaque input and final image with and without the foreground. Preserve the authored queues during diagnosis. Compare the material override, shader default, pass order, depth state and capture point in the game. A queue change affects other draws too. Treat any required ordering approximation as degraded and verify an unaffected stack.

A transparent shader can draw correctly and then disappear when a refracting surface overwrites it. Check the scene color bound to the second draw. [URP’s opaque texture](https://docs.unity3d.com/Packages/com.unity.render-pipelines.universal@17.3/manual/universalrp-asset.html) normally excludes both draws. A blend or a current-pixel framebuffer read cannot recover a sample displaced by a distortion map.

For an explicit group, pass an `OpaqueColorPrefix` to the extended `PrepareStereoRenderingWithRepairs` overload. Supply the exact addresses of one producer and the named capture reader, followed by any other producers.

Each producer must have its own single-slot mesh renderer. All producers must share one shader and render queue and precede the reader. A missing member, another owner or conflicting state declines the entire group. The application must still verify which draws coexist. Bundle metadata alone cannot establish that.

- The [converter](../ShaderConversion/Bundles/BundleConverter.OpaqueColorPrefix.cs) checks ownership, the capture binding, queue order and render state. It clones the converted producer shader once, changes the private pass tag and updates only the selected materials and their preload references. The original material objects, animated properties, queue and shared shader remain available.
- When `DrawBeforeOpaqueCopy` is true, create one reusable URP `RenderObjectsPass` for `OpaqueColorPrefix.LightMode`, with transparent filtering, no overrides and `RenderPassEvent.AfterRenderingSkybox`. Enqueue it on every applicable camera. [Unity 6.3 calls this event before Copy Color](https://github.com/Unity-Technologies/Graphics/blob/6000.3/staging/Packages/com.unity.render-pipelines.universal/Runtime/UniversalRendererRenderGraph.cs#L1135-L1145). Keep the existing publication and retirement of the named texture. No second copy is needed. A missing pass hides the selected objects.
- The host must guarantee the draw order, layer and stencil filtering, shader inputs, reserved tag and absence of other consumers needing the earlier snapshot. Include dynamically created cameras in that decision. Shared meshes, adjacent queues or a common prefab alone cannot establish the order. The host can decline the option if the scene changes these assumptions.

The 1.47 adapter also opts into [automatic selection](../ShaderConversion/Bundles/BundleConverter.LayeredSceneColor.cs) with `StereoRenderingInputs.LayeredSceneColor` on eligible charts. A single alpha-blended mesh and a later refracting sibling establish the order. Other stacks must match the mesh, shader, layer and initial queue. A tied stack requires the same centered mesh, a common prefab root and no unrelated transparent draws. The converter checks every renderer of a repeated material. An independent opaque-texture consumer, another camera in the bundle or conflicting chart assignments disable automatic selection.

For separate prefabs the host can also supply `StereoSceneCompatibility.WithCaptureBackground`. Its resolver receives the exact reader address. Return the only earlier background address or `null`. The [Vivify resolver](../Integrations/Vivify/BSLOP/PrefabBackground.cs) requires two single-use instances, no other overlapping prefab throughout the background's lifetime and a shared retirement time. Another prefab can end at the start boundary or begin at retirement.

This extends an existing route only. A lone reader must use the same capture shader. All transparent background renderers must match the proven producer shader, layer and queue, although their meshes can differ. The converter checks private ownership and preload coverage before relinking materials to the same derived shader. A shared owner, an ambiguous lifetime or an incomplete additional preload leaves the original sibling route intact. The extension adds no pass, copy or queue shift.

The adapter reports this path as degraded. The copy retains URP downsampling. Sorting among tied objects, overlapping prefabs and draws that occur later can differ from a built-in capture.

### Keeping foreground objects out of refraction

The camera already owns names such as `_CameraOpaqueTexture` and `_CameraDepthTexture`. Publishing a grab under the same name can replace the game's value and leave a later stock reader sampling a fallback. The [binding check](../ShaderConversion/Bundles/BundleConverter.SceneColor.cs) rejects reserved texture and size names, including collisions introduced by a second capture. Use a distinct binding and verify its producer and lifetime.

A note or saber can appear in glass when the camera copy includes a draw that originally followed the glass. To preserve the material queues, offer `StereoRenderingInputs.OpaqueCaptureOrder` alongside `deferOpaqueReaders`. Pass the private saber prefabs as `foregroundPrefabs` and declare any additional foreground roles with `StereoSceneCompatibility.WithOpaqueForeground`. An empty collection limits this route to the original set.

The [converter](../ShaderConversion/Bundles/BundleConverter.OpaqueCaptureOrder.cs) checks the named capture, all early readers, each material's renderer owners, pass state, queues and preload ranges. It isolates the qualifying color passes with `StereoBlitResult.AfterOpaqueCopyLightMode`. If bit 4096 is present in `RequiredInputs`, publish the existing opaque image, then submit that tag once using the camera's opaque layer mask, depth attachment and opaque sorting before transparents. The authored queues still order the glass and foreground within this list. The host must keep those roles and camera settings stable.

Treat the result as degraded. A single resolved copy can have lower resolution and different depth or skybox timing than the original named grab. A later transparent effect can share the same image even in frames where the early reader is invisible.

**Queue fallback.** When ordered submission cannot be established, the [legacy path](../ShaderConversion/Bundles/BundleConverter.Foreground.cs) can defer early readers to consecutive queues starting at 2501. Only eligible private `foregroundPrefabs` can follow them into that list. Additional roles never authorize a queue change. Check `DeferredCaptureMaterials` and `DeferredForegroundMaterials` separately. A zero count alone cannot tell you whether ordered submission was selected.

### Enclosing skies

A fading shell can write depth even at zero opacity. When an opaque sky sphere is sorted behind that shell, its moon or sky texture can disappear. [Enclosing sky ordering](../ShaderConversion/Bundles/BundleConverter.EnclosingSky.cs) requires a verified pair of nested spheres, compatible material state and a host check on prefab placement. It sets the outer renderer's sorting order to `-1` in the converted copy and preserves both material queues. Check `OrderedEnclosingSky` and report the adjustment as degraded. Inspect the fully transparent, transition and opaque intervals.

### Anonymous sprite backgrounds

A title and its overlay can share the transparent draw list. Reading the earlier opaque image in the overlay can erase the title even at zero opacity. With `UnlitForwardBase`, `NativeForwardVariants`, a shared viewport and the explicit `SpriteDestinationBlend` repair, the [converter](../ShaderConversion/Bundles/BundleConverter.SpriteBlend.cs) can use the color already at the destination. This is a **degraded** result.

* The serialized shader must have a single anonymous capture and a compatible transparent, unlit pass. Every material must belong exclusively to qualified local, simple sprite renderers. A named or shared capture, different geometry, an incompatible write mask or a conflicting blend animation disqualifies the repair.
* Both the mono and stereo programs must prove the same calculation and sampling roles. The [program check](../ShaderConversion/Programs/SpriteBackgroundBlend.cs) verifies the linked screen projection, the sprite texture, scalar opacity, tint and exact interpolation against the sampled background. The original sample and destination must use matching upright, full-eye coordinates.
* The replacement outputs tinted sprite RGB and uses sprite alpha times opacity as the source weight. Hardware blends RGB with `SrcAlpha` and `OneMinusSrcAlpha`. Separate zero factors retain the authored zero alpha output. Depth, stencil and sorting stay with Unity. This path needs no extra copy or per-frame binding for that capture.

Check every name in `SpriteBlendControls` against the entire chart before loading. The Vivify adapter retries preparation from the original bytes without this flag when a chart may overwrite a protected input. It checks names conservatively across materials. Animation curves on the live tint and opacity may continue. A host that cannot establish ownership should leave the flag off.

A per-draw snapshot and live blending can differ at multisampled edges, with overlapping fragments in one draw, or when runtime opacity leaves the unit interval. Do not treat the degraded report as proof of visual parity.

## During rendering

The [Vivify adapter](../Integrations/Vivify/BSLOP/SceneInputs.cs) enqueues [stereo scene inputs](../ShaderConversion.URP/StereoSceneInputs.cs) for game cameras with active single-pass XR, two views and a two-slice texture array target. Mono offscreen cameras can request lighting or feedback handling on their own registered targets. Each camera must meet those conditions independently. A working headset view alone tells you little about a mirror or a camera created by the chart.

```mermaid
sequenceDiagram
    participant V as Vivify
    participant R as URP Render Graph
    participant S as Prepared scene
    participant E as Fullscreen effects
    V->>R: Enqueue the level's required inputs for this view
    opt Directional lighting requested
        R->>S: Publish directional light and ambient probe
    end
    opt Scene or active fullscreen draw needs caster depth
        R->>S: Draw depth into a private two-slice texture
    end
    R->>S: Normal opaque rendering
    opt Compatible additional lights
        R->>S: Draw tagged point and spot passes
    end
    opt Scene color requested
        R->>S: Publish the two-slice opaque texture before transparents
    end
    R->>S: Draw transparent objects
    opt Scene color requested
        R->>S: Retire aliases after transparents
    end
    loop Each occupied Vivify effect stage at its authored position
        V->>E: Resolve source and destination for this camera
        opt Reader uses private caster depth
            R->>E: Keep this view's depth array live through the draw
        end
        R->>E: Bind quad projection and requested scene eye inputs
        E->>R: Submit the requested pass and restore the view
    end
    R->>S: Release camera bindings after rendering
    V->>R: Dispose level resources on exit
```

The effect stages can occur before or after other scene work. Vivify keeps their authored positions. The graph holds the input owner captured at recording time. A later level cannot substitute a new owner's buffers when an old graph executes.

- [Scene color](../ShaderConversion.URP/SceneColor.cs) publishes the camera's existing resolved, two-layer opaque texture and requested texel sizes. It replaces aliases with a compatible neutral texture before the graph resource expires. Only a [selected transparent background](#a-transparent-draw-before-refraction) draws before that copy. `ApproximatedPerObjectCapture`, `ApproximatedInterleavedCapture`, `DeferredCaptureMaterials` and `DeferredForegroundMaterials` identify further ordering changes.
- [Fullscreen and directional inputs](../ShaderConversion.URP/StereoSceneInputs.cs) keep fullscreen quad placement separate from eye projection, inverse projection, camera-to-world matrices and eye origins. The camera bank is 1,088 bytes. The base lighting route uses one realtime direction and uniform spherical harmonics. Local probes, mixed lighting and legacy shadow fidelity are outside that approximation.
- [Additive lighting](../ShaderConversion.URP/PunctualPass.cs) records one renderer list per selected point or spot light after culling and layer checks. Only tagged opaque passes participate. The [per-object route](#per-object-light-selection) instead evaluates local lights in the base pass, avoiding extra draws for those contributions.
- When a material enables object instancing, the [converter](../ShaderConversion/Bundles/BundleConverter.PunctualLighting.cs) requires matching plain and instanced stereo vertex and fragment programs for each light type. It keeps both selectors in the same new pass. If either pair is missing or ambiguous, it leaves that light type out and evaluates the base pass independently.
- The additive passes are unshadowed. They skip lights with custom cookies. They also skip a shadow-casting light with positive shadow strength and visible caster bounds when URP supports additional light shadows and supplies a non-default shadow texture. Without that producer, the light can still illuminate the surface through an unshadowed pass. A preserved `ShadowCaster` program alone cannot supply a shadow map.
- The camera controller distinguishes active two-eye XR from mere device capability and binds only current-generation secondary captures.
- Timed blits use the incoming song clock before Beat Saber dispatches that update's chart events. Vivify records each end time using the BPM at dispatch and removes expired entries before a same-beat texture replacement or destruction. The level has one clock subscription. Until the next deadline, the callback only compares timestamps. A zero-duration blit still belongs to its callback frame.
- Each camera resolves live screen texture declarations when it prepares the render pass. A declaration received after Unity's `Update` is available to a one-frame blit in that same frame. Reusing the same declaration preserves per-eye history and scratch storage. Replacing a declaration under the same name retires its old textures and clears only global bindings the camera still owns.
- [LegacyCameraTargets](../Integrations/Vivify/BSLOP/LegacyCameraTargets.cs) checks cameras on Windows 2021 prefab templates during setup. For an uncreated color target with no depth format, it requests the platform's default depth and stencil format on that same texture. This preserves references and avoids a URP fallback warning on every render. A live target is left intact.
- Render Graph pass data retains temporary handle capacity. Each recording tracks its active count separately and clears the recorded entries after use.

### Verification limits

The [standalone players](../verification/StandaloneUnity/README.md) can isolate an engine upgrade, a missing serialized reference or a difference in draw inputs. They do not run the chart or supply Beat Saber components. If the converted font, atlas and mesh survive there, inspect the live material slot after the consuming mod activates the object before changing the bundle again.

The CRC checks the original input against the chart. A successful menu load can verify that Unity accepts the selected bytes and resolves the materials and prefabs. Spawning, event timing, audio response and the final image still need a gameplay check.

Validate each requested effect at its authored time using both source and destination eye slices. A stable center sample can occur with a no-op effect, a masked area or an unchanged center. Check the scene separately, and record ambiguous simultaneous events separately from individually identified draws.
