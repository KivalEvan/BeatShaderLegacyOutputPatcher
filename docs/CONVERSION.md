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
| Process shader-free bundles or remove scripts | `BundleUpdater.Update` or `UpdateAsync` | Can pass through a bundle with no Shaders. `StripScripts` defaults to `false`. Diagnostics identify the input, script or shader stage. |
| Bind live inputs or isolate individual groups in a mod | [Prepare a standalone asset](RENDERING.md#prepare-before-loading) | This entry point runs conversion itself. It can prepare a different native load image and additional object addresses. |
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

If the asset declares a Unity checksum, [check the original bytes](../ShaderConversion/README.md#bundles-with-a-declared-unity-checksum) before making any changes. The original checksum generally cannot validate a rewritten archive.

When requested, [BundleUpdater](../ShaderConversion/Bundles/BundleUpdater.cs) strips MonoScript and MonoBehaviour objects and repairs supported references before shader conversion. Script-driven effects are lost. The updater withholds this intermediate output on shader failure. The preservation checks below are relative to the input of the **shader stage**. See [bundle preparation](../ShaderConversion/README.md#bundle-preparation) for the separate mesh-schema API and external reference rules.

### 2. Resolve original identities

The reader records member order, serialized metadata, object identities and payload spans. A Shader is class ID 48. Its address is the serialized member plus the object's PathID. Keep the source digest with this address when comparing multiple bundles. Names alone can collide.

A member containing Shaders needs the supported serialized type tree. The [dependency scope](../ShaderConversion/Bundles/OriginalShaderDependencyClosure.cs) follows local Shader references inside that member. It rejects cycles, missing roots and roots that cannot convert. It limits the number of direct roots and the pending traversal depth to 4,096 each. A qualified dependency group uses the structural closure rule and keeps its original reference identities. A foreign reference never causes a directory search or a guess by shader name. For a caller-supplied graph, see [original dependency packaging](../ShaderConversion/README.md#experimental-offline-original-dependency-packaging).

### 3. Choose a rule from the serialized evidence

The [standalone dispatcher](../ShaderConversion/Rules/Legacy/LegacyUnlitRule.cs) reads the storage schema, engine version, keyword tables, stage records and compiled programs. A failed attempt cannot leave edits in the tree used by the next rule.

| Observed layout | Selection |
| --- | --- |
| Player storage | Unity `2021.3.16f1` first qualifies for a compact Single Pass Instanced (SPI) append. The standalone source route handles other recognized layouts and can be preferred during preparation where it qualifies. |
| Editor storage from `2019.4.40f1` or `2019.4.41f2` | Uses the MONO-to-SPI rule for these layouts. The direct-load route declines them. |
| Other recognized editor storage | Keeps an existing service-free legacy conversion first. Otherwise tries native URP camera bindings where eligible, then structural conversion and MONO-to-SPI. A qualified original SPI capture can be retained when tags are off. Retaining object instancing requires an original `INSTANCING_ON` selection. |
| Ordinary standalone attempts rejected | The dependency scope can try a qualified native stereo repair. A preparation caller may also supply a conditional authored-primary selection for a shader with the required declarations. |
| Direct load | Accepts a complete legacy direct or native URP camera conversion with zero runtime requirements and zero runtime buffer plans. |

MONO here means a shader variant for one view. SPI draws both eyes using instance information. A program that already uses instance IDs for object data must preserve that addressing when it selects an eye. This is why adding a stereo keyword or a pipeline tag by itself cannot establish compatibility.

#### Native camera and frame inputs

`BundleConversionOptions.PreferNativeUrp` defaults to `true`. The [structural rule](../ShaderConversion/Rules/Structural/StructuralShaderRule.cs) checks the pass, every selected stage and the compiled reads. For a supported single color pass it places a URP subshader first and retains the authored subshader behind it. A qualifying `ForwardBase` becomes `UniversalForwardOnly`. The [camera layout code](../ShaderConversion/Rules/Structural/NativeCameraGlobals.cs) maps verified values from `UnityPerCamera` and `UnityPerFrame` into native globals, updates the serialized bindings and remaps the corresponding DXBC operands. Ambiguous field widths, unsupported per-eye inputs or a competing selection owner leave this route unavailable. General conversion can still try its other rules.

Inspect `ShaderConversionReport.NativeUrpCamera` for the rewritten shader digest, the number of converted buffer occurrences and whether the pass was rerouted. The report covers the selected subshader. Eligibility for a camera's draw list depends on the renderer layer and material queue at binding. Include both native options in conversion cache keys. Set `PreferNativeUrp = false` to compare against the earlier rule selection.

`AllowNativeUrpCameraDepth` defaults to `false`. Enabling it during general conversion permits a qualifying transparent pass with literal depth writes disabled to keep an explicit camera-depth requirement. When `RequiresPreTransparentDepth` is set, register the material through the [stock camera service](../ShaderConversion.Unity/Runtime/LegacyShaderRuntimeHost.cs) before drawing and retain the registration while its copies are in use. This opt-in cannot authorize direct loading.

### 4. Preserve the original programs

The [program reader](../ShaderConversion/Programs/) maps stage records to bytecode. The [Core library](../ShaderConversion.Core/Bytecode/) inspects Direct3D bytecode (DXBC), including declarations and operands. Eligible rules can append derived programs, adjust the records that select them and describe required inputs. The original program bytes remain in their original slots. `AddUrpTags` requests the supported metadata changes described under [tags and preservation](../ShaderConversion/README.md#tags-and-preservation).

A report ties the decision back to the serialized object. Stage occurrences distinguish a shared program from the passes that use it. A rejected Shader records ordered `RuleAttempts` where the dispatcher tried multiple alternatives.

For an eligible expanded preparation, up to two shader tables can be compressed concurrently. The writer applies the results in archive order and copies unchanged object payloads directly. Complete standalone preparation can keep a verified expanded image for later stages. A partial preparation uses a verified packed predecessor to identify the exact objects it must hold.

### 5. Reopen and verify

The converter compares the output with the captured source before exposing it to the caller.

- Member order, names, flags and resource payloads must match.
- Serialized versions, platform, endianness, type trees, external references and ordered object identities must survive.
- Unchanged objects and every held Shader must have byte-identical payloads.
- Each rewritten program table must match the staged result and retain its original prefix. Player and mixed-backend routes also check the relevant source layout and untouched backends.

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
