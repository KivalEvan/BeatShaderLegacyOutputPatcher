# Vivify stereo rendering

[Overview](../README.md) · [Install or build Vivify](../Integrations/Vivify/README.md) · [Supported cases and limits](COVERAGE.md) · [Public types](../ShaderConversion/Contracts/StereoBlit.cs) · [Converter](../ShaderConversion/Bundles/BundleConverter.StereoBlit.cs)

Vivify owns a timeline of fullscreen draws, cameras, named textures and scene objects. BSLOP can inspect the exact material and pass each event requests before Unity loads an archive. A scene can need a texture at draw time even when every program already has a stereo variant.

## Read the setup log

In the game log, search for `[BSLOP] Vivify source=`. The [loader](../Integrations/Vivify/BSLOP/BlitBundleLoader.cs) prints the setup line after Unity accepts the bundle. Use these fields to compare the selected content and required inputs with the plan.

| Field | How to read it |
| --- | --- |
| `source`, `result`, `bytes` | Unity content CRCs of the selected file and the loaded archive, followed by the loaded byte count. The original map file stays intact. |
| `inputs` | A bit mask. 1 means fullscreen camera data, 2 directional lighting, 4 punctual lights, 8 stock bloom and fog, and 16 transparent depth. Punctual lights require the directional base, so those two flags together give 6. |
| `captures` | Number of scene-color texture names. A nonzero count can require the opaque camera image even when `inputs` is zero. Several names can share one image. |
| `eyes`, `layers` | Number of shaders with a static eye repair and programs with a layer parity repair, respectively. The [fullscreen link repair](#select-program-repairs-explicitly) has its own API counter, `AlignedFullscreenLayers`, which this line omits. |
| `bounds`, `topology`, `physical`, `implicitGlobals` | Bounded camera reads, point-output programs, physical-eye camera lookups and passes retaining optional globals. |

If the line is missing, check which bundle Vivify selected. The conversion path requires the normal Windows 2021 loader, Direct3D 11 and active Single Pass Instanced XR. Heck debug mode bypasses it. Look for `[BlitSetup] Rejected Windows 2021 input` or `[BlitSetup] Cannot supply this camera capture` for a preparation failure.

A separate `[BSLOP] Vivify degraded` line identifies the [sprite blend approximation](#anonymous-sprite-backgrounds). A successful load establishes that Unity accepted the selected bytes. To investigate a missing effect, record the difficulty, song time, camera and affected eye, then [compare the input and output of that draw](../verification/release-cases.md#fullscreen-effects-and-dynamically-created-cameras).

## Before the level

```mermaid
flowchart TD
    S["Select the original Windows 2021 bundle"] --> C["Verify its Unity content CRC"]
    E["Read chart events"] --> D["Collect distinct material addresses and submitted pass indices"]
    C --> A["Inspect serialized objects, selected programs and resource reads"]
    D --> A
    A --> K{"Can the host supply the required inputs?"}
    K -->|No| X["Report the blocker and skip this load"]
    K -->|Yes| P["Prepare needed changes and record draw decisions"]
    P --> O{"Did archive bytes change?"}
    O -->|No| F["Load the original file with its CRC"]
    O -->|Yes| B["Load the checked private copy with its own CRC"]
    F --> R["Keep the matching input plan for this level"]
    B --> R
```

During scene setup, the loader obtains the selected file's `_windows2021` checksum. It gathers one request per distinct material address and pass from Blit events with a material, defaults missing or negative pass indices to zero and uses `_MainTex` as the source. Material-free copies still participate in [history analysis](#fullscreen-sources-and-history). The adapter prepares each level load without a cross-level bundle cache.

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

// Confirm global ownership, report per-draw decisions and retain the plan before loading.
byte[] image = plan.BundleBytes ?? source;
uint crc = plan.BundleBytes == null ? originalCrc : BundleContentChecksum.ComputeCrc32(image);
if (crc == 0) throw new InvalidDataException("A zero CRC disables the Unity checksum check.");
```

The example assumes two eyes with the same viewport, scissor and depth convention. Deferring opaque readers can change queue ordering. Opt in only where those conditions hold. Supply a verified `MissingAuxiliaryShadowProfile` or pass `null`. The Vivify host checks Unity's version and the built-in resource digest once before allowing a missing trailing shadow pass to be omitted.

A null `BundleBytes` means that no private archive was produced. Always check the blockers first. A cache must retain the plan and its exact image together. Its key must account for original bytes, draw requests, chart writers and history order, target profile, converter build, input capabilities and policies. Reprocess the original bytes when these change.

Two difficulties can select different passes of the same material. Pass every distinct draw request to a single preparation call so ownership checks see the whole chart. Preparing only the first event can miss a later stereo repair.

### Fullscreen sources and history

Unity's full-source blit supplies `_MainTex_ST = (1, 1, 0, 0)`. A mesh draw can instead inherit the saved texture scale and offset. A scale of zero on X repeats a single column across the display, even when the shader samples the right eye slice. For XR, the integration sets the transform, source and texel size on the draw's reusable property block. It clears the block after recording the command. This leaves the saved material and its use on scene objects untouched.

For a packed stereo shader, a two-dimensional source and a two-slice camera texture need different sampling instructions. [PackedFullscreen](../Integrations/Vivify/BSLOP/PackedFullscreen.cs) analyzes chart usage once. A material must be used by camera-to-camera draws on pass zero. The converter checks the actual shader reads before returning private source and optional history aliases in `PackedArrays`.

For a history reader, the chart must declare the named texture once, no later than the first copy. Each reader needs exactly one material-free copy from the camera to that texture with the same start, positive duration and stage. Vivify runs higher priorities first. Even the highest writer priority for that texture must be strictly lower than the reader's, so each reader sees the preceding image.

A conflicting writer, early destroy or override of the reader's history property can invalidate that order. The loader retries from the original bytes with the affected requests excluded from packed conversion. The other requests remain eligible. Two difficulties using the same bundle can therefore need different plans.

During rendering, the integration uses the original SPI eye selector and binds the current arrays for this draw only. The history reader waits for the first write after allocation or resize. Unsupported views, missing bindings and unwritten history skip the affected packed draw. A skipped draw leaves the preceding camera color available to later effects.

### Read the result

`Status` has one entry per request, including duplicates. It is independent of the scene-level result.

| Decision | Meaning |
| --- | --- |
| `Added` | A compatible stereo route was added. The original selectors remain available. |
| `PreservedStereoSelectors` | The existing stereo route declares an array input. Its selector can point to a corrected program. Check `PackedArrays` and the repair counters even when this status stays the same. |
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

The adapter selects capabilities during bundle preparation. They can be combined with stereo repairs. They add no per-object update loop. The host must uphold the selected capabilities for the lifetime of every draw that uses the prepared bundle.

| Flag | What changes | What the host must supply |
| --- | --- | --- |
| `UnlitForwardBase` | Qualifying legacy base passes become selectable in URP. The plan validates the material, renderer and linked vertex and fragment programs before retagging. | A compatible native draw list. Check `RequiredInputs` and the capture bindings separately. |
| `NativeForwardVariants` | A verified family can use `SRPDefaultUnlit`, `UniversalForward` and `UniversalForwardOnly` once each in authored order. The converter checks the relevant material keywords, probe choices, instance banks and stereo reads together. | Matching tag order, native instance data where used, and any directional inputs the result requests. This path assumes realtime, unshadowed draws outside proxy volumes. |
| `PreserveUnlitGlobals` | With `UnlitForwardBase` and `NativeForwardVariants`, a single unlit base pass can keep undeclared user Float32 scalars and vectors. A pixel shader may also keep the optional `_AudioTexture` after a direct float Texture2D read is verified. | Accept Unity’s defaults when no producer is present. Supply a compatible global to drive the effect. `PreservedGlobalPasses` counts these passes. |
| `RangeRelativeFalloff` | Converted point and spot programs approximate the legacy attenuation curve from squared distance relative to range. The outer 20 percent of the radius fades to zero. | The punctual input and pass contract. The spotlight cone still uses URP data. |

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

`StereoRenderingInputs.NativeBloomFog` is a host capability. The Beat Saber 1.47 gameplay camera publishes the bloom prepass and fog parameters. The adapter withholds this capability when the chart declares a culling camera or competes for those bindings. `NativeBloomFogPasses` counts the unlit passes using this producer. This capability alone requires no additional camera hook or texture copy. Other hosts should opt in only when the same inputs exist before the draw.

With `StereoRenderingInputs.NativeTransparentDepth`, the host can supply stock URP depth for an eligible **named** capture with one unlit transparent base pass. The route needs `UnlitForwardBase`, `NativeForwardVariants` and a shared viewport. The existing scene-color pass requests depth alongside color before transparents, with two eye slices. A chart that writes the depth inputs cannot use this route. An opaque camera copy can still miss earlier transparent draws.

### Particle renderers

An active particle system can simulate correctly while its renderer writes no visible color. Check the body material and the trail material independently. The [pass analysis](../ShaderConversion/Bundles/BundleConverter.ParticlePasses.cs) starts from a material used by a particle renderer. The host must support `UnlitForwardBase`, `NativeForwardVariants` and `NativeParticlePasses`.

| Compiled layout | How the converter handles it |
| --- | --- |
| Two or three untagged or `Always` passes, with a colorless or alpha-only pass before RGB or RGBA | Match the stereo vertex, fragment and any geometry programs across the pass family. Assign `SRPDefaultUnlit`, `UniversalForward` and, when needed, `UniversalForwardOnly` in source order. Preserve the programs, blend state and write masks. |
| Unlit `ForwardBase` with procedural instancing | Verify the ordinary and procedural variants and [Unity's particle binding layout](../ShaderConversion/Programs/UnityBindings.cs). The instanced path uses the original 56-byte `unity_ParticleInstanceData` records. Unity owns instance data, mesh colors and UV shifts. |

Unity still controls emission, trails, visibility and native submission. These rules cannot produce missing geometry or solve arbitrary lit, deferred or custom-buffer layouts. A shader that needs a live screen copy requires separate capture support. For verification, isolate the active renderers at an authored cue and compare both eyes with and without their contribution.

### TextMeshPro fonts

A legacy font can contain the right atlas and still trigger Vivify's fallback. Older `TMP_FontAsset` data stores the default material in `material`. The target player reads `m_Material`. An empty reference can make a complete font look unusable to the loader.

1. With `LegacyTextMeshProMaterial`, the [converter](../ShaderConversion/Bundles/BundleConverter.FontMaterial.cs) verifies the local `TMPro.TMP_FontAsset` script in `Unity.TextMeshPro.dll`. It renames one unambiguous top-level material pointer in the type tree only when the current field is absent. The font, atlas and material object bytes stay intact. `RemappedFontMaterialTypes` counts type definitions. Several components can use one definition.
2. When a type changes, [the loader](../Integrations/Vivify/BSLOP/BlitBundleLoader.cs) finds supported stock distance-field shaders on fonts already loaded by the game, before loading the bundle. A name shared by different shader instances is ambiguous.
3. During prefab setup, [the text adapter](../Integrations/Vivify/BSLOP/LegacyTextMaterials.cs) keeps the authored material override or fills an empty slot from the font. It checks the primary atlas, shader family, pass count and property layout before switching a legacy stock shader to its compatible player equivalent. It preserves the material's render queue.

The shader change matters because the legacy distance-field shader reads scale from `UV1.y` while the target text mesh supplies it in `UV0.w`. The wrong channel can split a glyph along its triangles. Custom text shaders remain outside this substitution. The original fallback still applies when the font or its material is unusable. Missing atlas pixels and glyphs need their original source.

The Vivify loader enables the particle and font options only for the verified Beat Saber `1.47.0_38915` and Unity `6000.3.19f1` profile. Both decisions happen during setup.

### Anonymous sprite backgrounds

A title and its overlay can share the transparent draw list. Reading the earlier opaque image in the overlay can erase the title even at zero opacity. With `UnlitForwardBase`, `NativeForwardVariants`, a shared viewport and the explicit `SpriteDestinationBlend` repair, the [converter](../ShaderConversion/Bundles/BundleConverter.SpriteBlend.cs) can use the color already at the destination. This is a **degraded** result.

* The serialized shader must have a single anonymous capture and a compatible transparent, unlit pass. Every material must belong exclusively to qualified local, simple sprite renderers. A named or shared capture, different geometry, an incompatible write mask or a conflicting blend animation disqualifies the repair.
* Both the mono and stereo programs must prove the same calculation and sampling roles. The [program check](../ShaderConversion/Programs/SpriteBackgroundBlend.cs) verifies the linked screen projection, the sprite texture, scalar opacity, tint and exact interpolation against the sampled background. The original sample and destination must use matching upright, full-eye coordinates.
* The replacement outputs tinted sprite RGB and uses sprite alpha times opacity as the source weight. Hardware blends RGB with `SrcAlpha` and `OneMinusSrcAlpha`. Separate zero factors retain the authored zero alpha output. Depth, stencil and sorting stay with Unity. This path needs no extra copy or per-frame binding for that capture.

Check every name in `SpriteBlendControls` against the entire chart before loading. The Vivify adapter retries preparation from the original bytes without this flag when a chart may overwrite a protected input. It checks names conservatively across materials. Animation curves on the live tint and opacity may continue. A host that cannot establish ownership should leave the flag off.

A per-draw snapshot and live blending can differ at multisampled edges, with overlapping fragments in one draw, or when runtime opacity leaves the unit interval. Do not treat the degraded report as proof of visual parity.

## During rendering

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
        R->>E: Bind quad projection and requested scene eye inputs
        E->>R: Submit the requested pass and restore the view
    end
    R->>S: Release camera bindings after rendering
    V->>R: Dispose level resources on exit
```

The effect stages can occur before or after other scene work. Vivify keeps their authored positions. The graph holds the input owner captured at recording time. A later level cannot substitute a new owner's buffers when an old graph executes.

- [Scene color](../Integrations/Vivify/BSLOP/SceneColor.cs) publishes the camera's existing resolved, two-layer opaque texture and requested texel sizes. It replaces aliases with a compatible neutral texture before the graph resource expires. A single opaque snapshot excludes earlier transparent draws. `ApproximatedPerObjectCapture`, `ApproximatedInterleavedCapture` and `DeferredCaptureMaterials` identify further ordering changes.
- [Fullscreen and directional inputs](../Integrations/Vivify/BSLOP/SceneInputs.cs) keep fullscreen quad placement separate from eye projection, inverse projection, camera-to-world matrices and eye origins. The camera bank is 1,088 bytes. The base lighting route uses one realtime direction and uniform spherical harmonics. Local probes, mixed lighting and legacy shadow fidelity are outside that approximation.
- [Punctual lights](../Integrations/Vivify/BSLOP/PunctualPass.cs) use visible light data, culling and rendering layers, the selected attenuation policy, URP's spot cone calculation and private additive renderer lists. Only selected opaque passes participate. When a material enables object instancing, the [converter](../ShaderConversion/Bundles/BundleConverter.PunctualLighting.cs) requires matching plain and instanced stereo vertex and fragment programs for each light type. It keeps both selectors in the same new pass. If either pair is missing or ambiguous, it leaves that light type out and evaluates the base pass independently. Cookies and active shadow-casting contributions can be skipped. Extra lists add real draw work.
- The camera controller distinguishes active two-eye XR from mere device capability and binds only current-generation secondary captures.
- Timed blits use the incoming song clock before Beat Saber dispatches that update's chart events. Vivify records each end time using the BPM at dispatch and removes expired entries before a same-beat texture replacement or destruction. The level has one clock subscription. Until the next deadline, the callback only compares timestamps. A zero-duration blit still belongs to its callback frame.
- Each camera resolves live screen texture declarations when it prepares the render pass. A declaration received after Unity's `Update` is available to a one-frame blit in that same frame. Reusing the same declaration preserves per-eye history and scratch storage. Replacing a declaration under the same name retires its old textures and clears only global bindings the camera still owns.
- [LegacyCameraTargets](../Integrations/Vivify/BSLOP/LegacyCameraTargets.cs) checks cameras on Windows 2021 prefab templates during setup. For an uncreated color target with no depth format, it requests the platform's default depth and stencil format on that same texture. This preserves references and avoids a URP fallback warning on every render. A live target is left intact.
- Render Graph pass data retains temporary handle capacity. Each recording tracks its active count separately and clears the recorded entries after use.

### Verification limits

A valid CRC proves archive integrity under Unity's checksum contract. A successful load does not guarantee every draw was visible. Validate each requested effect at its authored time using both source and destination eye slices. A stable center sample can occur with a no-op effect, a masked area or an unchanged center. Check the scene separately, and record ambiguous simultaneous events separately from individually identified draws. A menu load can verify that the real loader accepts the bundle and resolves its materials and prefabs without an audio track. It cannot verify spawning, event timing, audio response or the final image.
