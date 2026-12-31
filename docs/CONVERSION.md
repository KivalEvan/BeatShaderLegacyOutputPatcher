# Conversion pipeline

[Overview](../README.md) · [Coverage and limitations](COVERAGE.md) · [Architecture](ARCHITECTURE.md) · [Rendering](RENDERING.md) · [CLI](DEVELOPMENT.md#convert-from-the-command-line)

A conversion is a transaction on an input archive. A rule may propose new compiled programs and serialized metadata. The converter returns bytes only after it has read the result back and checked the parts that must survive unchanged. No Unity objects or cameras are involved.

## Choosing an entry point

Start with the original UnityFS bytes. Pick one row according to what your caller can do after conversion.

| Caller capability | Operation | Contract |
| --- | --- | --- |
| Inspect errors or support the resulting input requirements | `BundleConverter.Convert` or `ConvertAsync` | Requires every Shader to convert by default. The report lists the work still required in the player. |
| Load only complete, service-free results | `BundleConverter.ConvertForDirectLoad` | Tries a narrow standalone route. Stops at the first non-direct Shader. Partial conversion is an invalid option. |
| Decide separately which independent Shader reports to accept | `BundleConverter.ConvertIndependentShaders` | Enables partial conversion. Return `null` from `rejectShader` to accept a candidate, or a reason to keep its original bytes. A local dependency closure needs joint admission and is held on this route. |
| Upgrade serialized fields, process shader-free bundles or remove scripts | `BundleUpdater.Update` or `UpdateAsync` | Field upgrades and script removal are opt-in. Set `ConvertShaders = false` to preserve all shader payloads. |
| Bind live inputs or isolate individual groups in a mod | [Prepare a standalone asset](RENDERING.md#prepare-before-loading) | With `UrpCompatible` and the default conversion options, this call includes [static mesh scene analysis](RENDERING.md#static-mesh-scene-inputs). Load the final archive with its matching object addresses. |
| Supply live scene inputs from a custom mod | [Stereo scene plan and shared URP library](../ShaderConversion.URP/README.md) | Use the original bytes and the actual fullscreen draws. An empty draw list still permits mesh, lighting and scene-color analysis. |
| Own a chart's fullscreen draws and camera passes | [Prepare stereo rendering](VIVIFY.md) | Pass the original archive and the actual material addresses and pass indices. Retain the returned binding requirements with the prepared bytes. |

`DirectLoadUnavailable` describes the direct route. A mod with runtime services can retry the **original** input through preparation. A direct rejection can occur before the converter examines the rest of the archive.

## From bytes to a verified archive

```mermaid
flowchart TD
    Read["Read members and local references"] --> Rules{"Shader decision"}
    Rules -->|Accepted| Stage["Stage new programs"]
    Rules -->|Held in partial mode| Preserve["Keep original payload"]
    Rules -->|Rejected in strict mode| Stop["Diagnostics only"]
    Stage --> Write["Write in archive order"]
    Preserve --> Write
    Write --> Verify{"Reopen and verify"}
    Verify -->|Mismatch| Stop
    Verify -->|Passed| Return["Bytes, reports and inputs"]
```

The diagram follows the general converter. It requires at least one accepted Shader. A damaged archive or failed preservation check stops publication even in partial mode.

### 1. Establish the input and its limits

[BundleConverter](../ShaderConversion/Bundles/BundleConverter.cs) snapshots the options and input array. `ConvertAsync` performs this copy before it returns the task, then queues the conversion on a worker. Do not mutate the array during the snapshot. The default limits are 256 MiB of source data and 512 MiB of decompressed bundle data. They must be positive. Oversized input is rejected before a second large array is allocated. These limits do not cap total process memory.

On 64-bit hosts, [NativeLzma](../ShaderConversion/Bundles/NativeLzma.cs) can stream a single LZMA data block through liblzma 5. The dependency reader also uses it for eligible individual blocks. The host can supply a native library resolvable as `liblzma` (for example, `liblzma.dll` or `liblzma.so`). The managed decoder remains available when the library is missing or the block uses unsupported properties. Set `AppContext.SetSwitch("BSLOP.DisableNativeLzma", true)` before first use to force managed decoding. A malformed block rejected during native decoding fails the conversion. The measurement counter `decompression.lzma.native-blocks` counts completed native decodes.

If the asset declares a Unity checksum, [check the original bytes](../ShaderConversion/README.md#bundles-with-a-declared-unity-checksum) before making any changes. The converter verifies rewritten objects and preserved data separately. Never pass the source CRC to Unity when loading the converted bytes.

By default [BundleUpdater](../ShaderConversion/Bundles/BundleUpdater.cs) retains scripts. With `StripScripts` it removes MonoScript and MonoBehaviour objects and repairs supported references first. This loses script-driven effects. A later rejection withholds the intermediate output. Preservation checks start from the input after any requested stripping.

`UpgradeSerializedFields` checks retained [text definitions](VIVIFY.md#textmeshpro-fonts) during the same bundle write as shader conversion. It can also run on its own. Use [bundle preparation](../ShaderConversion/README.md#bundle-preparation) for the options, external reference rules and separate mesh-schema API.

### 2. Resolve original identities

The reader records member order, serialized metadata, object identities and payload spans. A Shader is class ID 48. Its address is the serialized member plus the object's PathID. Keep the source digest with this address when comparing multiple bundles. Names alone can collide.

For serialized file format 16 and later, the shader and Animator readers can reuse a type template within one member by its type index. Each object still gets its own values. Script types, replacement objects and older formats use the original lookup path. Verification reads the output with a fresh set of templates.

A member containing Shaders needs the supported serialized type tree. The [dependency scope](../ShaderConversion/Bundles/OriginalShaderDependencyClosure.cs) follows local Shader references inside that member. It rejects cycles, missing roots and roots that cannot convert. It limits the number of direct roots and the pending traversal depth to 4,096 each. A qualified dependency group uses the structural closure rule and keeps its original reference identities. A foreign reference never causes a directory search or a guess by shader name. For a caller-supplied graph, see [original dependency packaging](../ShaderConversion/README.md#experimental-offline-original-dependency-packaging).

### 3. Choose a rule from the serialized evidence

The [standalone dispatcher](../ShaderConversion/Rules/Legacy/LegacyUnlitRule.cs) reads the storage schema, engine version, keyword tables, stage records and compiled programs. A failed attempt cannot leave edits in the tree used by the next rule.

Each [structural attempt](../ShaderConversion/Rules/Structural/StructuralShaderRule.cs) owns its name list, editable tags and stage arrays. Pass snapshots share read-only state and original records. Appended compatibility records copy the branches they edit, including affected buffer parameters. Native merging uses private copies of complete records. The recorded source position includes foreign and repeated entries, even when conversion selects only some variants. The authored-primary retry can clear dependencies and the fallback name on private branches before dispatch. Player and tessellation retries keep independent trees.

For a standalone Shader, reading and rewriting share a bounded DXBC parsing scope. The converter releases it before walking local dependencies. Reusing structural validation for identical bytes still requires independent checks of buffer accesses, Unity bindings, stage links and the current conversion plan.

During rule selection, the converter can reuse a completed [layout check](../ShaderConversion/Serialization/ShaderInputValidation.cs) for a copy of the current Shader. The Unity version, templates, ordered children and field values must still match the original. Changed candidates, preservation-only checks and checks with a separately decoded layout run independently. The measurement counter `conversion.shader-layout.validation-hits` records reuse. Each rule still checks its own eligibility and stage links.

| Observed layout | Selection |
| --- | --- |
| Player storage | Unity `2021.3.16f1` first qualifies for a compact Single Pass Instanced (SPI) append. The standalone source route handles other recognized layouts and can be preferred during preparation where it qualifies. |
| Editor storage from `2019.4.40f1` or `2019.4.41f2` | Uses the MONO-to-SPI rule for these layouts. The direct-load route declines them. |
| Other recognized editor storage | Keeps an existing service-free legacy conversion first. Otherwise tries native URP camera bindings where eligible, then structural conversion and MONO-to-SPI. A qualified original SPI capture can be retained when tags are off. Retaining object instancing requires an original `INSTANCING_ON` selection. |
| Ordinary standalone attempts rejected | The dependency scope can try a qualified native stereo repair. A preparation caller may also supply a conditional authored-primary selection for a shader with the required declarations. |
| Direct load | Accepts a complete legacy direct or native URP camera conversion with zero runtime requirements and zero runtime buffer plans. |

MONO here means a shader variant for one view. SPI draws both eyes using instance information. A program that already uses instance IDs for object data must preserve that addressing when it selects an eye. This is why adding a stereo keyword or a pipeline tag by itself cannot establish compatibility.

#### Double-wide and instanced stereo

An older shader can store a plain program and a `UNITY_SINGLE_PASS_STEREO` program that packs both views side by side. Reusing the packed program with an array texture would apply its horizontal image transform to a full eye. [Stereo preparation](../ShaderConversion/Rules/MonoToSpi/StereoBlitRule.cs) preserves both sets. For many fullscreen and scene-color passes it can derive `STEREO_INSTANCING_ON` from the plain programs. That approach can lose a camera calculation that exists only in the stereo variant.

For eligible meshes and named scene captures, the [double-wide rule](../ShaderConversion/Rules/MonoToSpi/StereoBlitRule.DoubleWide.cs) can use the compiled stereo variant instead. It replaces the dedicated eye scalar with the physical eye and preserves the shader’s camera calculations. A full-eye target needs no horizontal packing. The [projection check](../ShaderConversion.Core/Analysis/DxbcPackedCaptureProjection.cs) traces the scale, offset and clip W before removing that transform. A shader that uses the offset for another calculation cannot take this path.

1. Match the stage, shader model, hardware tier and global and local keywords. When a packed set exists, require a matching plain variant for each packed variant and the same source usage. A feature can affect just one stage. Check every reachable vertex and fragment combination before appending each new program once.
2. Keep ordinary material textures and existing array reads intact. Promote a verified camera-color read to an array sample using the physical eye. A scene material can have other variants that never sample the capture. Those variants keep their bindings.
3. Keep object indexing separate from eye selection. For qualified instanced draws the low instance bit selects the eye. The remaining bits select the logical instance before the original base is added. A supported particle transform keeps its original structured buffer, record stride and loads. The caller still supplies the paired draw and particle records.
4. Verify the actual linked layer and each capture sample. A saved eye index can cross a branch or loop only if it is initialized at entry and never overwritten. When the rasterizer's `SV_IsFrontFace` input occupies the new layer slot, the converter can exchange two isolated scalar registers and preserve the front-face test.

For a static `ForwardBase` pass, the [MONO rule](../ShaderConversion/Rules/MonoToSpi/MonoToSpiNativeFieldsRule.cs) also handles a vertex-only `VERTEXLIGHT_ON` toggle alongside independent fragment-local features. It matches the shared selectors and verifies every reachable original and converted link. The converter preserves the stage-specific keywords. The host still controls feature selection and supplies the reported inputs.

A single untagged color pass can coexist with a separate `ShadowCaster` in either order. The converter adds selectors to the qualified unlit color pass and leaves the caster and both pass indices in place. A second untagged draw requires its own ordering proof.

For an untagged particle pass, the [structured buffer check](../ShaderConversion.Core/Analysis/DxbcProceduralParticleProof.cs) verifies the vertex transform at bytes 0–47 of each 56-byte record. It checks the ordinary instancing and procedural variants independently. This path requires an unchanged Int32 base, four transform loads and a fragment stage that does not consume a particle ID. A shader reading particle color or animation data needs a separate layout proof.

The mesh path requires a renderer and compatible material owners. It checks the light variants separately. A vertex-light or screen-shadow sibling needs its own lighting or receiver proof before it can supply a draw. A named scene capture must also pass the forward and texture checks before the converter publishes the combined shader.

Incomplete variant sets, ambiguous stage links and unproved buffer indices stop this route. The caller must still supply any requested camera image at the required time and verify rendering in both eyes.

#### Which passes run

Count the draws required by the consumer. A shader can retain every compiled program while a draw goes missing. The render queue sorts materials. The renderer selects passes separately.

| Consumer | How to verify it |
| --- | --- |
| Scene mesh or particle | Check the selected [URP pass tags](https://docs.unity3d.com/6000.3/Documentation/Manual/urp/urp-shaders/urp-shaderlab-pass-tags.html). The [forward adapter](../ShaderConversion/Bundles/BundleConverter.DirectionalLighting.cs) can assign up to three distinct tags to compatible color draws in source order. Untagged passes compete for `SRPDefaultUnlit`. |
| Fullscreen effect | Follow the [chart's material and pass indices](VIVIFY.md#before-the-level). The host can repeat, omit or reorder draws and bind different textures between them. |
| Depth, shadow or light pass | Check the responsible renderer event and its inputs. An additive light pass depends on light selection. A shadow caster writes a different target. |
| Scene-color capture | Compare the [snapshot and its consumer](VIVIFY.md#a-transparent-draw-before-refraction). Earlier draws must be present and later draws excluded at the moment of capture. |

These rules cover specific pass relationships. An arbitrary sequence of compiled passes has no automatic replay guarantee.

##### A transparent mesh after an anonymous GrabPass

A packed player shader can contain a `GrabPass` followed by one transparent `ForwardBase` draw. Supplying the camera image solves only the first step. URP skips the draw if it still carries the legacy `LightMode`.

The [scene-color planner](../ShaderConversion/Bundles/BundleConverter.SceneColor.cs) checks that the draw actually samples the anonymous capture in stereo. The [forward adapter](../ShaderConversion/Bundles/BundleConverter.UnlitForward.cs) can then select `SRPDefaultUnlit` for a non-instanced mesh draw. Every material must have a compatible mesh owner. The selected programs must agree on their bindings, and removing `VERTEXLIGHT_ON` or `SHADOWS_SCREEN` from a selector must leave equivalent code and bindings. The program table and render queues stay intact.

The host must supply [the requested camera inputs](../ShaderConversion.URP/README.md). A verified depth read adds `NativeTransparentDepth`. A reflection probe still needs its own cubemap and sampler. Report `ApproximatedPerObjectCapture` as degraded even when the surface is visible. The opaque copy can be lower resolution and omit earlier transparent draws.

##### Other mesh pass combinations

An eligible opaque outline keeps both draws in authored order. The [pass rule](../ShaderConversion/Bundles/BundleConverter.OrderedOpaquePair.cs) accepts either order of opposing cull modes on two mesh passes, or a two-sided body followed by a front-culled shell. Both passes must write depth, replace color and leave stencil unchanged. The second draw gets a distinct URP slot. A material queue override keeps its sorting position. A separate shadow caster keeps its original role.

For a [tessellated unlit mesh](../ShaderConversion/Bundles/BundleConverter.TessellatedUnlit.cs) with one pass, the converter checks the actual combinations of stereo, GPU instancing and bloom fog in all five stages. Every stage must have the same complete set. Stereo rendering works without ordinary GPU instancing when no material requests it. A material that enables GPU instancing still needs the matching programs.

A separate case covers an opaque tessellated color pass followed by a shadow caster. The color pass itself must qualify for the optional point-output repair. The converter compares each stage's stereo programs, including their bindings and compiled code. It can remove redundant lighting selectors only if every variant of that stage agrees after selector normalization. It checks the linked stages and camera reads, then appends a native color pass. The original programs and the caster's role remain available. Point output can change the density and placement of generated geometry.

The [mesh pair rule](../ShaderConversion/Bundles/BundleConverter.OrderedOpaquePair.cs) also handles two geometry passes in the transparent queue. URP can select only one of two untagged draws. The converter leaves the first untagged and assigns `UniversalForward` to the second. It retains the authored culling, depth, blend and queue settings.

- For two alpha-blended faces, the unnamed passes must share their vertex, geometry and fragment programs. The stereo repair checks both selectors and the geometry output layer.
- In a packed player shader, a front-culled shell can write color without writing depth, followed by a back-culled face that writes both. These draws can use different programs. Each draw needs linked vertex, geometry and fragment stages, complete mono and stereo selectors, matching instancing variants when requested and a stereo array-layer output. Only the second pass tag changes. An optional shadow caster stays separate.

A [color and alpha pair](../ShaderConversion/Bundles/BundleConverter.OrderedColorAlphaPair.cs) uses two different URP slots when the first draw supplies color and the second writes only alpha. Both selectors must preserve the authored order, depth test, blend state and material ownership. The second draw can change the result of later composition even if its RGB contribution is zero.

A [geometry pass](../ShaderConversion/Bundles/BundleConverter.StaticGeometry.cs) can use an existing stereo family when the compiler stored equivalent records under several selectors. The rule checks the program bytes, stage metadata and bindings before treating the records as interchangeable. The converted geometry must route each emitted vertex to its eye. A different declaration or shader requirement prevents that reuse.

For [packed point lighting](../ShaderConversion/Bundles/BundleConverter.PackedPoint.cs), the converter checks shader and material state, actual mesh owners, stereo layer output and buffer layouts. The [program proof](../ShaderConversion/Programs/PunctualLightProgram.cs) follows the light coordinates to the radial lookup. An additional read of an intermediate before overwrite rules out that rewrite. The host must opt in to approximate attenuation and provide the punctual draw and light data.

#### Camera inputs and ownership

Check which pass reads the resource and when its producer runs. A fullscreen depth read can need the opaque casters even if later transparent draws have already replaced their depth. The [array check](../ShaderConversion.Core/Analysis/D3D11CaptureDepthArrayContract.cs) follows the eye value through the declared signature, conversions and supported control flow. Every reachable read must use the correct slice. An ambiguous merge, incompatible declaration or missing producer excludes that route.

The [host plan](VIVIFY.md#what-the-host-supplies) identifies the runtime work the caller must provide. Protect player texture names and their size uniforms when resolving a named capture. Check camera ownership again when bindings change. Only a converted draw that needs the private input should use it.

#### Native directional shadow receivers

During stereo preparation a host can opt into [native main-light shadows](VIVIFY.md#native-directional-shadows). The [DXBC adapter](../ShaderConversion.Core/Conversion/D3D11CurrentUrpForwardAdapter.MainLightReceiver.cs) follows the original screen-shadow read, fade and attenuation. It verifies that the vertex and fragment programs agree on world position, perspective interpolation and the eye used for projection. It rejects shared samplers and intermediate values that escape the recognized calculation.

For compatible meshes, the new variant transforms the fragment's world position into the shadow atlas, makes a comparison sample and applies URP strength and distance fade. The original programs stay in the bundle. The converter publishes the new selector family only after all required pairs pass. If one material has a renderer with shadow reception disabled, the shared shader keeps its ordinary lighting path.

#### Native camera and frame inputs

`BundleConversionOptions.PreferNativeUrp` defaults to `true`. The [structural rule](../ShaderConversion/Rules/Structural/StructuralShaderRule.cs) checks the pass, every selected stage and the compiled reads. For a supported single color pass it places a URP subshader first and retains the authored subshader behind it. A qualifying `ForwardBase` becomes `UniversalForwardOnly`. The [camera layout code](../ShaderConversion/Rules/Structural/NativeCameraGlobals.cs) maps verified values from `UnityPerCamera` and `UnityPerFrame` into native globals, updates the serialized bindings and remaps the corresponding DXBC operands. Ambiguous field widths, unsupported per-eye inputs or a competing selection owner leave this route unavailable. General conversion can still try its other rules.

The [fog layout check](../ShaderConversion/Rules/Legacy/LegacyFogLayoutProfile.cs) recognizes either or both Float32 vectors in a 32-byte `UnityFog` buffer. It expects `unity_FogColor` at byte 0 and `unity_FogParams` at byte 16. Only declared rows are readable. A material property with the same name disqualifies the mapping. The original fog arithmetic uses the target scene's values.

An unexposed user scalar in `$Globals` can be preserved as an Int32 runtime requirement. The converter keeps the exact name and type and leaves the input unresolved. A similarly spelled material property cannot supply it.

Inspect `ShaderConversionReport.NativeUrpCamera` for the rewritten shader digest, the number of converted buffer occurrences and whether the pass was rerouted. The report covers the selected subshader. Eligibility for a camera's draw list depends on the renderer layer and material queue at binding. Include both native options in conversion cache keys. Set `PreferNativeUrp = false` to compare against the earlier rule selection.

`AllowNativeUrpCameraDepth` defaults to `false`. Enabling it during general conversion permits a qualifying transparent pass with literal depth writes disabled to keep an explicit camera-depth requirement. When `RequiresPreTransparentDepth` is set, register the material through the [stock camera service](../ShaderConversion.Unity/Runtime/LegacyShaderRuntimeHost.cs) before drawing and retain the registration while its copies are in use. This opt-in cannot authorize direct loading.

### 4. Preserve the original programs

The [program reader](../ShaderConversion/Programs/) maps stage records to bytecode. The [Core library](../ShaderConversion.Core/Bytecode/) inspects Direct3D bytecode (DXBC), including declarations and operands. Eligible rules can append derived programs, adjust the records that select them and describe required inputs. The original program bytes remain in their original slots. `AddUrpTags` requests the supported metadata changes described under [tags and preservation](../ShaderConversion/README.md#tags-and-preservation).

The reader checks program ranges and rejects overlaps before exposing read-only views into the decoded table. Sparse tables compact into a single buffer to avoid retaining large gaps. Callers that need mutable program arrays receive them on demand. DXBC instructions, operands and literal values share the decoded word buffer. Rewriters copy words before editing them.

A report ties the decision back to the serialized object. Stage occurrences distinguish a shared program from the passes that use it. A rejected Shader records ordered `RuleAttempts` where the dispatcher tried multiple alternatives.

On multicore systems, `Convert`, `ConvertAsync` and eligible expanded preparation can overlap HC9 compression with work on subsequent Shaders in the same member. This requires multiple Shaders and single-platform program tables of at least 64 KiB. Each conversion queues at most two encodes with a combined limit of 64 MiB of uncompressed table data. The writer applies the results in archive order and copies unchanged object payloads directly.

Complete standalone preparation can keep a verified expanded image for later stages. A partial preparation uses a verified packed predecessor to identify the exact objects it must hold.

The standalone archive writer uses fast LZ4 for 128 KiB data blocks. It retains high compression when the configured output limit might require it. Shader tables and the archive directory still use high compression. Fast compression can increase the packed size.

### 5. Reopen and verify

The converter compares the output with the captured source before exposing it to the caller.

- Member order, names, flags and resource payloads must match.
- Serialized versions, platform, endianness, external references and ordered object identities must survive. Type trees must match the originals except for the exact staged field renames.
- Unchanged objects and every held Shader must have byte-identical payloads.
- Each rewritten program table must match the staged result and retain its original prefix. Player and mixed-backend routes also check the relevant source layout and untouched backends.

For a recognized little-endian editor Shader with one nonempty D3D11 table, the [verification reader](../ShaderConversion/Serialization/ShaderVerificationReader.cs) walks the serialized pass data to check lengths and alignment without rebuilding the pass objects. The converter still decodes the table and compares each program. Player, mixed-backend and empty-table checks use the full value tree.

A mismatch returns `PreservationFailure` without bytes. Archive compression and the changed objects can make the whole output digest different from the input digest.

## Interpret a result

The table describes `BundleConversionResult` from the ordinary conversion API. For a chart, [`StereoBlitResult`](VIVIFY.md#read-the-result) has a separate contract. Check `InputBlocker` and `SceneColorBlocker` first. With both clear, a null `BundleBytes` means to load the original archive. Keep the returned plan even then. A fullscreen decision applies only to the requested material and pass.

| `Success` | `HasOutput` | `IsPartial` | Meaning for the caller |
| --- | --- | --- | --- |
| true | true | false | Conversion completed. Inspect the runtime requirements before selecting a load path. |
| false | true | true | Some Shaders converted and others remain original. Isolate affected renderers and any shared dependencies before drawing. |
| false | false | false | No publishable output. Reports can still explain what was attempted. |

For example, consider two unrelated shaders. One qualifies and the other uses an unsupported stage. The default call returns no archive. With `AllowPartialConversion`, the converter can return the first shader's report and preserve the second shader byte for byte. The caller must still keep the second shader out of any unsupported draw. When all shaders qualify, enabling partial mode can still produce a complete result.

The explicit [local recovery route](RENDERING.md#prepare-before-loading) can retain a large unsupported program table after a separate integrity check. Its preservation allowance is limited to eligible D3D11 editor layouts without dependencies, with eight-byte entries and an oversized vertex or fragment stage. The ordinary stage limit is 1,024 records. The preservation check allows up to 8,192 program entries and 8,192 total stage records per Shader, still subject to decoded-byte and index checks. This never authorizes execution of an oversized stage.

## Follow a diagnostic

1. Match `SourceSha256`, `SerializedFile` and `ShaderPathId`. Keep `OutputSha256` with the exact returned bytes.
2. Read `Diagnostics` and ordered `RuleAttempts`. `UnsupportedShader` identifies a rejected candidate. `ConsumerShaderHeld` records a policy decision or a dependency requiring joint admission.
3. Check `RuntimeRequirements` for texture, camera, lighting, fallback and dependency obligations. For buffers, inspect `RuntimeBufferPlanOccurrences`, `RuntimeBufferPlanGroups` and `RuntimeBufferPlanConflicts`. The short `RuntimeBufferPlans` summary can collapse distinct schemas with the same name.
4. Resolve those summaries during loading. Some aggregate properties construct collections on access. Cache the decision for the lifetime of the relevant binding.
5. If conversion succeeds and an effect is missing, [trace one renderer](RENDERING.md#trace-one-renderer) from the actual loaded Material to its draw.

[Result types](../ShaderConversion/Bundles/BundleConversionResult.cs) · [Layout reference](../ShaderConversion/README.md#supported-serialization-and-shader-layouts) · [Full diagnostic reference](../ShaderConversion/README.md#diagnostics)
