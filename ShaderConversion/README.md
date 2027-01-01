# BSLOP conversion guide

Beat Shader Legacy Output Patcher (BSLOP) provides the `ShaderConversion` library. Version 0.1.0 prepares supported compiled D3D11 shaders in UnityFS AssetBundles for Unity 6000.3, URP 17.3 and Single Pass Instanced rendering. The Beat Saber 1.47.0_38915 runtime uses Unity 6000.3.19f1. The converter runs on managed bundle bytes and returns a new archive with diagnostics and any outstanding rendering requirements.

- [Start here](#start-here) for the C# API and direct loading.
- [Stereo scenes and fullscreen draws](../docs/VIVIFY.md) for an owned draw list, camera inputs, lighting, scene color and optional program repairs.
- [Conversion pipeline](#conversion-pipeline) for validation, program rewriting and archive verification.
- [Bundle preparation](#bundle-preparation) for script removal and mesh-schema updates.
- [Serialized layouts](#supported-serialization-and-shader-layouts) and [diagnostics](#diagnostics) for input qualification and reported rejections.
- [Partial conversion](#opt-in-to-partial-bundle-conversion), [tags and preservation](#tags-and-preservation), and [runtime compatibility](#runtime-compatibility) for decisions the consuming mod owns.
- [Original SPI](#original-spi-program-api), [original Unity 2021 SPI](#bounded-unity-2021-original-spi-append), and [MONO-to-SPI](#bounded-mono-to-spi-program-api) for compiled-program APIs.
- [Dependency packaging](#experimental-offline-original-dependency-packaging), [preparation](#experimental-original-dependency-preparation), and [graph conversion](#experimental-offline-dependency-aware-conversion) for explicitly supplied original dependencies.
- [Library builds](#build-the-library), [CLI](#command-line-tool-and-external-preview), and [measurements](#optional-conversion-measurements) for development and diagnostics.

## Start here

Reference `ShaderConversion.dll` and `ShaderConversion.Core.dll` in the consuming project.
Both target .NET Standard 2.0 and support compatible .NET Framework 4.7.2 consumers.
Resolve the package dependencies through the mod loader and reuse compatible game-provided DLLs.
The XML files supply editor help. The converter runs without Python, the Unity Editor or Unity API calls.

Pass the original bundle bytes to `BundleConverter.ConvertAsync`. The default requires every shader to convert.

```csharp
using ShaderConversion;

BundleConversionResult conversion = await BundleConverter.ConvertAsync(bundleBytes);
if (!conversion.Success)
{
    foreach (BundleDiagnostic diagnostic in conversion.Diagnostics)
        logger.Warn($"{diagnostic.Code}: {diagnostic.Message}");
    return;
}

byte[] convertedBytes = conversion.BundleBytes;
// Use conversion.RuntimeRequirements and conversion.RuntimeBufferPlans to prepare your runtime integration.
```

`Success` establishes conversion and preservation. Check the reported requirements and qualify the result in the target player before you rely on it for rendering. Load the returned bytes and instantiate assets on Unity's main thread. Your mod owns asset selection and object lifetime. The optional Unity adapter supplies a bounded set of runtime services and can share a host across mod clients. See the [Unity runtime guide](../ShaderConversion.Unity/README.md#consumer-integration).

`ConvertAsync` snapshots the input and options before returning the task. The synchronous `Convert` entry point runs on the caller's thread. Both can compress eligible shader program tables on up to two workers per invocation. Each invocation owns its readers and state, applies results in archive order and joins its workers before returning a result. Cancellation is checked between stages and can wait for running compression calls to finish. Both entry points use bundle contents to select conversion. A loaded Unity `Shader` lacks the necessary serialized records.

### Converting a batch

When several bundles share shaders, reuse a caller-owned cache for the batch. The default is no cache.

```csharp
using var cache = new ShaderProgramCompressionCache();
var options = new BundleConversionOptions { ProgramCompressionCache = cache };
foreach (byte[] source in bundles)
{
    var result = await BundleConverter.ConvertAsync(source, options);
    HandleResult(result);
}
```

Only byte-identical serialized program tables can reuse HC9 output. Every conversion still performs its own validation and owns its output. The cache accepts tables from 16 KiB through 4 MiB and retains at most 128 entries and 32 MiB of combined raw and compressed data. Concurrent calls can share it. Disposal releases the entries and turns subsequent accesses into uncached compression.

### Direct loading

Call `BundleConverter.ConvertForDirectLoad` on your preparation worker if your mod only accepts complete conversions with no extra shader runtime services. It verifies the complete output archive and preserves non-Shader objects. For a conversion admitted by this route, the returned bytes match ordinary conversion for the same route. The caller still owns native loading and rendering verification.

`DirectLoadUnavailable` returns no archive and may stop before inspecting the rest of the input. Treat the original as unqualified. Use general preparation when your mod can supply the reported runtime services. `ConvertForDirectLoad` requires strict conversion.

### Partial output

Set `BundleConversionOptions.AllowPartialConversion` only if you have a policy for unsupported shaders. `HasOutput` is true for complete and partial output. `IsPartial` identifies output containing preserved unsupported Shader objects and `Success` is false for that output. See [partial conversion](#opt-in-to-partial-bundle-conversion) for fatal validation and preservation rules.

### Bundles with a declared Unity checksum

Apply a manifest's Unity CRC to the original bundle. For stereo preparation, pass the declared
value as `expectedContentCrc32` so the converter checks it during decoding. For APIs without this
argument, compare `BundleContentChecksum.ComputeCrc32(sourceBytes)` with the manifest value before
converting. Reject a mismatch. The checksum follows expanded member ranges, so changing only
compression leaves it unchanged.

The converter verifies a rewritten archive against its expected changes. A mod handing the
verified bytes directly to Unity can use `AssetBundle.LoadFromMemory(bytes)` without a second
checksum pass. Keep the source file and manifest intact.

Checksum computation is synchronous and works without Unity. Run it during preparation, with the
same immutable source bytes that conversion reads. It supports the dependency-graph reader's
UnityFS 6–8 storage layouts, up to 4,096 directory members and a default 512 MiB expanded data
limit. A checksum match does not establish shader compatibility or authenticity.

## Conversion pipeline

1. **Read the archive.** Apply input and expanded-size limits, validate UnityFS storage and open serialized members. Standalone conversion defaults to 256 MiB of input and 512 MiB of expanded data. Shader conversion needs embedded Shader type trees.
2. **Qualify each Shader.** Discover objects by serialized class and identify their storage from the type tree. Decode the recognized D3D11 tables and validate envelopes, selectors, DXBC instructions, signatures and resource bindings. Local Shader dependencies qualify in dependency order. External resources require an explicit dependency graph or a route that leaves their obligations in the report.
3. **Rewrite the qualified programs.** Select a route based on the stored layout and compiled operations. The route applies its own stage and link rules, preserves authored programs and selectors where it appends variants, and records compatibility program identities, runtime requirements and buffer plans.
4. **Verify and publish.** Reopen the rebuilt archive and check its member, object and program preservation. A rejected strict request returns diagnostics without output. Partial conversion can preserve unsupported shaders but still rejects malformed known data and preservation failures.

When `StructuralStageOccurrences.FormatVersion` is `1`, each entry identifies an added program by subshader, pass, stage, original and added program and record indices, and encoded-record hashes. `StageConversions` identifies the corresponding bytecode. Multiple passes can reference one original program. An absent or unknown occurrence format supplies no stage-occurrence proof. Runtime selection and data delivery require their own checks.

## Bundle preparation

Use `BundleUpdater.Update` or `UpdateAsync` to combine verified serialized field upgrades with shader conversion. Each stage has its own diagnostics. The caller owns file access and all Unity work.

```csharp
using ShaderConversion;

var update = await BundleUpdater.UpdateAsync(bundleBytes,
    new BundleUpdateOptions {
        UpgradeSerializedFields = true,
        ShaderOptions = new BundleConversionOptions { AllowPartialConversion = false }
    }, cancellationToken);

if (!update.HasOutput)
{
    foreach (var diagnostic in update.Diagnostics)
        logger.Warn($"{diagnostic.Stage}: {diagnostic.Message}");
    return;
}

// Check update.ShaderConversion.RuntimeRequirements and update.ShaderConversion.RuntimeBufferPlans.
// Then load update.BundleBytes on Unity's main thread.
```

The defaults preserve scripts, leave field names alone and convert shaders. Enable
`UpgradeSerializedFields` for a target that reads the current [TextMeshPro fields](../docs/VIVIFY.md#textmeshpro-fonts).
For a compatible renderer that only needs the field repairs, also set `ConvertShaders = false`.
This leaves shader payloads intact and returns a null `ShaderConversion` report.
`RemappedSerializedFields` counts renamed fields per serialized type definition. It can be zero
even for an old bundle. The updater requires an embedded type tree, the matching local script
identity and an unambiguous, compatible layout. It never infers a migration from a filename.

Set `StripScripts` explicitly for script-free copies. This removes MonoScript/MonoBehaviour objects,
their GameObject component entries, script metadata and references to removed objects.
This loses script-driven behavior and removes the definitions needed for the text repairs.

`BundleScriptStripper.StripForShaderProjection` also prepares a script-free copy for consumers
that deliberately omit UI. It can remove an empty `CanvasRenderer` only when the input has one
serialized member, its GameObject owns the matching renderer, a `RectTransform` and at least
one MonoBehaviour being removed. It may also own one `MeshRenderer` and one `MeshFilter`.
Both siblings are retained. Any other sibling, a reference from a surviving object outside
the component and bundle preload lists, or a public address for the sink prevents removal.
The report lists omitted CanvasRenderers separately. The ordinary `Strip` and `BundleUpdater`
routes keep their existing behavior. Only use this projection for a consumer that will not
provide Canvas mesh or material data later, and report the resulting UI loss as degraded.

The overload with `out IReadOnlyList<BundleScriptStripper.WorldText>` extracts bounded
fixed-size world-space TextMeshPro labels before stripping. The result identifies a root by
serialized path ID and its children by Transform order. Match the owner and renderer
layout again before baking a mesh. The consumer supplies a live font, retains its
material and atlas for the entire use, and releases its own meshes on teardown.
Use `Text` with rich text disabled. For a source label that enabled rich text,
`FormattedText` can instead supply a checked subset of bold, italic, underline,
font weight, point size and color tags. Enable TMP rich text only for that value.
Unsupported markup skips the label. Font, sprite and material tags are excluded.
No script, font asset or animated color is reconstructed. Treat this as a
degraded text projection. The overload without this result skips label extraction.

For a graph consumer that can isolate unsupported renderers, the separate
`OriginalDependencyConversionOptions.HoldProgramlessMaterialShaders` option
records a local hold for an empty D3D11 shader referenced only through local Material
shader slots and bundle preloads. The shader must have one ordinary pass, no stage
records, no stored program and no fallback or dependency. This does not establish
that the pass discards its fragments. Keep the original bytes and exclude the
affected owners from the load projection. Consumers without renderer isolation
should leave this option disabled.

The same managed stripping implementation is used by the preview mod and by other consumers.
`BundleScriptStripper.Strip` also exposes stripping alone; `StripSerialized` handles a separately
prepared serialized dependency. These APIs require embedded type trees in supported formats 17–22.
Caller-proven external removed-script IDs can be supplied through `RemovedExternalScripts`, keyed
by the exact original external-table path. The library does not discover external files or guess targets.
Protected Shader, mesh, Material and texture payloads cannot be rewritten to remove script references;
such a conflict rejects rather than weakening preservation checks.

`BundleUpdateResult.ScriptStripping` records removals and preservation separately from
`ShaderConversion`. Its top-level `SourceSha256` identifies original input; the shader result's source
hash identifies the prepared intermediate. `BundleBytes` is released only after all requested stages
pass. A later shader rejection does not release a script-stripped intermediate as a successful update.
`AllowPartialConversion` remains an explicit shader policy: partial updates have output and
`IsPartial == true`, while `Success` remains false. Valid bundles without Shader objects can still
receive requested field upgrades. The shader-only `BundleConverter` retains its existing no-shader
rejection. Input/options are snapshotted before background work, cancellation
propagates, and concurrent calls have independent state. Byte budgets apply to preparation too.

`BundleMeshSchemaUpdater.Update(bytes, actualPlayerVersion, maximumExpandedBytes, cancellationToken)`
is a separate opt-in preprocessing stage for the verified `6000.3.19f1` player. Call it after any
script stripping and before shader or dependency-graph conversion. It upgrades each qualified
Unity 2018.4 Mesh v9 and Unity 2019.3/2019.4 and 2021.3 Mesh v10 to the witnessed native v12 layout, using the complete stored
schema rather than asset names or sizes. The 2018.4 and 2019 profiles require StreamingInfo v1 with a 32-bit
offset; the 2021.3 profile requires StreamingInfo v2 with a 64-bit offset. The 2018.4 profile requires
VertexData v2, embedded uncompressed contiguous streams, and either no skin channels or fixed-four
Float32 weights/UInt32 indices with all four index slots inside the binding-matrix array. It checks
finite skin/blend-shape values and every blend-shape vertex/frame/channel range. Other layouts stay
unchanged. Its historical format descriptors map through `f <= 2 ? f : f - 1`; stream/offset/dimension,
raw vertex payload bytes and their decoded values stay unchanged. Empty target bone-bound and
variable-weight arrays preserve the target's lazy fixed-weight path. All other common fields,
geometry and blend shapes stay byte-exact. Legacy stream offsets retain their values when widened; existing
64-bit stream fields stay byte-exact. Added cooking and single-level LOD fields use
the target player's legacy-read defaults. Unqualified v9/v10 profiles pass through with skipped-type
receipts and gain no runtime-admission claim. Malformed qualified objects and preservation failures reject
atomically. Cache subsequent work by the returned `OutputSha256`; the result also records original
and output object/type hashes. This stage does not change original-dependency preparation's
preservation contract or establish native rendering by itself.

Mods that repeatedly prepare the same bytes can explicitly create a session-owned
`BundleMeshSchemaUpdateCache(maximumRetainedBytes)` and call its `Update` method with the same
arguments. It retains at most one successful preparation and returns an independent output array
on every call. Complete input bytes, target player version and expanded-byte limit select reuse;
the updater, embedded schemas and Core build remain fixed for that cache instance. A different
input evicts the prior entry before preparation. The budget includes retained key/output bytes
and conservative immutable receipt/string accounting; it does not bound in-flight allocations or
caller-owned outputs. Results exceeding the budget still return normally without retention.
Cancellation and failed updates publish no entry. `Clear` evicts the entry; `Dispose` also rejects
future calls. Both prevent an already-running miss from restoring an invalidated entry without
waiting for its compression to finish. Callers must keep input bytes stable until `Update` returns.
No cache is enabled by the ordinary updater, and this helper performs no file export, shader
conversion, native loading or runtime admission. Current native owners and rendering inputs still
need their usual validation.

The complete Unity 2018.1 Mesh v8 profile is supported by an additive completion. It retains Mesh
v8, VertexData v2, the original producer type hash, every original field, and native legacy skin,
vertex-format and physics conversion. It inserts seven fields absent from this profile with the
matched player's legacy-read defaults: empty bone-bound and variable-weight arrays, cooking flags 30,
UV-distribution metrics 1/1, empty StreamingInfo, and one zero LOD range per original submesh. This
prevents missing-field searches from scanning preceding mesh buffers. All original vertex, index,
legacy skin, blend-shape, collision and bounds bytes stay exact. The updater does not relabel this
profile as native v12. Completed copies pass through unchanged on subsequent calls; unqualified
v8 layouts pass through with skipped-type evidence. This remains an offline transformation; native
load and render admission require separate evidence for the returned output hash.

Bundle updates do not relabel serialized Unity versions, rebuild arbitrary classes from source,
discover dependencies, replace host Materials, or provide runtime shader inputs. Existing explicit
dependency-graph APIs remain separate and retain their runtime-admission restrictions. The optional
`ShaderConversion.Unity` adapter supplies its documented runtime services. Preview limitations and
broken authored assets must be reported separately from conversion defects.

`BundleConverter.Convert` and `ConvertAsync` retain their default preservation policy.
Script loading, execution and recovery remain outside shader acceptance.
Ordinary shader conversion preserves script and font data. An explicit
[stereo preparation option](../docs/VIVIFY.md#textmeshpro-fonts) can remap a legacy
TextMeshPro material field for a host that supports it. This leaves the font data intact.

## Supported serialization and shader layouts

Shader serialization is recognized from the complete embedded type-tree shape, including numeric types, nesting and alignment, rather than an Editor patch-version label.
Equivalent recognized shapes use the same table-width, keyword and capability handling across versions. Unknown shapes remain unsupported.
The supported storage families are older global-keyword records without a procedural capability flag, global-keyword records with that flag, local-keyword records, and player records with separate program/parameter entries.
The global-keyword families use eight-byte table entries and self-identifying `201609010`, `201708220` or `201802150` program envelopes; the local-keyword family uses twelve-byte entries and `201806140` envelopes.
The player family retains its twelve-byte program/parameter table and `202012090` program envelopes. Recognized player descriptors distinguish pass-owned masks from independent UInt16 stage-owned keyword masks, and whether pass compiler-platform lists are stored. The original masks, ordered selector occurrences, common/variant parameter links, editor metadata and root identifiers remain intact. Appended local compatibility markers extend only participating stage masks. Duplicate or out-of-range mask indices and selectors outside their stage mask reject. Native Unity writer fixtures verify stage-only feature masks, local flags and repeated program/parameter occurrences.
Every envelope must parse and round-trip, match the serialized selectors and bindings, and pass the existing compiled-program checks. Recognizing a shape does not prove an original native producer or enable a shader feature.

The static typed native-field MONO route accepts the complete local-keyword storage shape with `201806140` envelopes and recognized eight-byte global-keyword storage with `201708220` envelopes. The global route retains its single selector array and supports the exact 160-byte UnityPerDraw prefix; the local route keeps its existing 176-byte contract. Field ownership, native layouts, executable reads, program links, selectors and every preservation check still apply. Other global envelopes remain unsupported on this route. The extended original-bank route retains its separate version-specific semantics. Required-graph conversion also tries this typed proof for an independent owner with an unresolved named fallback before retaining opaque original banks. The fallback and runtime obligations remain unchanged.

Mixed Material buffers require separate whole-group native retention only when they contain an otherwise unowned field. A field already recognized by the typed native-input layout keeps that input contract; it does not become an unexposed Material producer. Complete original declarations, bindings, programs, selectors and opaque source-bank obligations remain retained. This classification does not supply native values or qualify rendering.

`_GrabPass1` is a game-supplied native texture. Its original Texture2D or Texture2DArray declaration, sampler and source-eye coordinates remain unchanged. Conversion does not create a replacement capture or substitute a default texture. A separately authored capture pass retains its own scheduling requirement; the texture name alone neither creates nor fulfils that pass.

That typed route can retain original inline sampler descriptors `1` and `2`. The serialized slot and descriptor must agree with the unchanged Unity envelope binding, and Core must prove the exact compiled sampler declaration. Slots stay within `0..15`; duplicate entries are malformed, unknown descriptors remain unsupported, and a typed inline sampler cannot also claim a texture-owned sampler slot. No filter or address state is decoded, guessed or replaced. `StaticMonoOriginalInlineSampler` records the retained native-state obligation; source conversion does not itself provide native loading or runtime admission. The original-bank route keeps its separate unfulfilled paired-state requirement.

For ForwardBase, fragment-only local keywords can be excluded from the stage-link key only when they are absent from every original vertex program. Every fragment occurrence must have one projected vertex producer, distinct full fragment selectors must remain distinct, and every original and generated pair must pass its compiled link proof. The original keyword arrays and every stored variant stay unchanged; no missing feature combination is synthesized. Runtime selection still requires the actual Material/global keyword state and exact stage-specific domains. Non-ForwardBase, missing-producer and ambiguous projections remain unsupported.

An otherwise unclassified scalar/vector vertex field can pass source planning when `D3D11ProgramRetargeter.ValidateUnobservableVertexField` proves its complete byte range affects neither a rasterizer system output nor any fragment-consumed semantic. The ordinary typed static MONO route checks every stored fragment occurrence against both the original and generated vertex program. This uses executable operand masks and semantic links, without a field-name or asset allowlist. Unknown control flow, candidate-buffer relative addressing and observable dependencies still reject; malformed data and resource limits remain fatal. The original bytes, metadata, selectors and field requirements remain present. `StaticMonoUnobservableField` records this proof and supplies no value, provider or runtime admission. Direct fragment reads retain their independent field qualification. The Core API alone does not prove typed ownership, complete selector closure or native rendering support.

`ShaderSerializationSchema.TryRead(tree, out schema)` exposes the immutable storage descriptor to consumers without modifying or retaining the supplied tree.
It returns false for an unknown complete shape, throws `InvalidDataException` for malformed required fields, and throws `ArgumentNullException` for a null tree.
`SupportsEnvelope(identifier)` checks only the storage-family join; callers must still parse and validate the program and its metadata association. `HasStageKeywordMasks` identifies the mask owner, and `HasPassCompilerPlatforms` describes pass metadata independently of root platform tables. Exact older descriptors can omit structure, multisampling or procedural metadata only when the complete stored subshape declares no such field; declared-but-missing values reject. Qualified mixed D3D9/D3D11 storage preserves foreign tables and compressed bytes with platform-local selector validation; D3D9 code is not converted.

Version-specific shader semantics remain separately qualified. The exact late `2019.4.40f1` and `2019.4.41f2` profiles retain their bounded original-MONO route except for the separately qualified non-fog Standard family.
The existing D3D11-only, mixed-backend, empty-table, input-count and output-count policies also remain in place; serialization equivalence does not widen them.
Source lighting, material interpretation, native delivery and execution guards still apply. Original envelopes, headers, fields and capabilities remain preserved.

The converter appends qualified compatibility programs. It does not rebuild original assets from source or replace their Shaders.
Earlier game usability does not qualify a stored layout for this converter or prove its SPI output in the target runtime.

Other layouts return diagnostics rather than replacement shaders.
The Unity `2021.3` decoder can inspect and round-trip the supplied newer envelopes.
Native fixtures establish keyword flags and positional associations between programs and parameters.
An exact `2021.3.16f1` rule can emit bounded SPI-only structural candidates, described below.
Native shared-buffer delivery and compiled-program selection remain unproved. The unchanged Unity adapter rejects these candidates before registration.
Core supports a bounded original-SPI vertex rewrite. This bundle rule copies eligible original fragment code unchanged and does not support object instancing.

The bytecode path supports bounded SM4.0 stages and metadata-verified SM5.0 vertex/pixel stages.
It preserves the original model and code chunk. A supported model does not admit unknown instructions or resource layouts.
Structured `SWITCH` control flow supports verified scalar selectors, unique case labels, and at most one default label.
Consecutive empty labels can share a body. A nonempty body cannot fall through to another label.
`BREAK` exits the nearest enclosing loop or switch. Switch branches do not establish buffer-index bounds.
An undeclared, unread `SV_VertexID` signature can remain unchanged. Consumed draw-generated IDs still need a separate contract.
An undeclared, unread pixel `SV_RenderTargetArrayIndex` signature can also remain unchanged. Declared or consumed pixel-layer inputs remain unsupported.
An undeclared float vertex output can remain unchanged when its signature marks every component as never written.
This rule accepts only user-defined semantics and one signature entry per undeclared register.
It adds no declaration, output value, or vertex attribute, and executable writes still reject.
The zero-base stereo matrix path requires one proved eye-derived index and bounded reads from every affected matrix bank.
Unknown arithmetic, control flow, clobbers, and nonzero pure-relative target bases still reject.
Native mixed-property buffers also permit indexed reads inside a proved integer loop.
The proof requires immediate initialization, a constant upper bound, an immediate conditional exit, and a terminal increment of one.
The loop body cannot change the counter or contain unproved control flow. The bounded raw-source proof also accepts an adjacent FTOI of a float induction lane only when initialization, guard and increment establish exact nonnegative integer values throughout the loop. Each reached row and component must remain inside declared readable fields. Qualified instance-bank addressing composes that bounded source index with the already-proved logical-instance stride; casts and declarations alone establish no range.
Every reachable row and component must match the original buffer metadata. Array declarations alone do not establish an index bound.
Pixel programs can also use bounded `SAMPLE_B` instructions for biased texture sampling.
The converter preserves their scalar bias and supports verified stereo-array coordinate edits without admitting new extension chains.
This removes an instruction restriction, not the lighting and dependency blockers in Television Notes.
Pixel programs also support `DERIV_RTX` and `DERIV_RTY`, which measure changes between neighboring pixels.
The converter preserves these GPU instructions, source modifiers, and result saturation.
The existing stage, operand, buffer, and stereo rules still apply. This support adds no rendering service.
The metadata-driven path also preserves bounded `IEQ`, `ILT`, `IMAD`, `IMAX`, low-result `IMUL`, `INE`, `INEG`, `ISHR`, `UDIV`, and `XOR` instructions.
These integer instructions retain their original GPU arithmetic, including wrap and divide-by-zero behavior.
`INE` compares integer components for inequality and preserves the original instruction words, destination mask, and source swizzles.
It rejects source modifiers and saturation. Its results cannot establish an eye index or a buffer-read bound.
`UDIV` has quotient and remainder destinations. Both writes participate in register, source-mask, and index-safety checks.
`IMUL` requires a canonical NULL high destination and a retained low destination. Retained high results remain unsupported, not invalid D3D instructions.
`ISHR` preserves signed right shifts, sign extension, and the low-five-bit count rule without host arithmetic.
This extension permits integer source negation only for `IMAD`, `IMAX`, and `IMUL`. Other source modifiers and instruction controls remain unsupported.

The metadata-driven path preserves direct `LD` reads from ordinary Float32 Texture2D resources.
Integer coordinates use unmodified registers or four original literal words. Read validation includes x/y and the w mip index independently of the result mask.
The converter preserves coordinates, resource selection and instruction words. Texture arrays, multisampling and unsupported modifiers remain rejected by this path.

The metadata-driven path supports bounded `DCL_INDEXABLE_TEMP` declarations for shader-local arrays.
Array accesses require `MOV`, declared components, and supported 32-bit indices. Direct temporaries and array elements share a 4,096-register budget.
The converter preserves dynamic indices and their GPU behavior. Out-of-bounds dynamic access remains undefined, not a guaranteed zero read or ignored write.
Array loads cannot establish an eye value or a loop bound. Static out-of-bounds access, nested array indices, and other array arithmetic remain unsupported.
The older vertex-only converter rejects these declarations. This instruction support does not remove lighting, geometry, or dependency restrictions.

## Diagnostics

`BundleDiagnostic.RuleAttempts` retains the available rejected conversion routes in selection order.
Each `ShaderRuleAttempt` has a route name, its rejection message and nested `Attempts`.
Graph diagnostics also retain ordered nested `RuleAttempts` with immutable operation `Location` information.
`BundleUpdateDiagnostic.RuleAttempts` preserves the converter's existing attempt chain. Rejected graph
attempts publish no successful reports or artifacts. Preview native-load diagnostics distinguish script-strip
output, schema output and the final selected consumer/shared artifacts, with links to transformation receipts
and runtime obligations.
An empty list means no structured alternatives were attempted or retained for that diagnostic;
it is not a complete feature inventory. Shader identities remain in `SerializedFile` and `ShaderPathId`.
Use the diagnostic `Code` and structured fields instead of matching the full message text.
Only an unsupported route permits another route. Malformed input, resource limits, preservation
failures, cancellation and unexpected exceptions keep their fatal handling. Rejected MONO attempts
restore their candidate fields while retaining the graph-bound root object.

## Build the library

From the repository root, build the converter with the .NET 10 SDK. This also builds `ShaderConversion.Core`.

```fish
dotnet build ShaderConversion/ShaderConversion.csproj -c Release
```

Consumers must reference the converter, Core and their dependencies from compatible builds. Use `BundleConverter` directly for portable conversion. The optional Unity adapter handles live camera inputs for a prepared prefab.

The original project code uses the [MIT License](../LICENSE). Keep the [dependency notices](DEPENDENCY-LICENSES.txt) and [third-party notices](../ShaderConversion.Core/THIRD-PARTY-NOTICES.txt) when redistributing the corresponding components. Their own license terms apply.

## Opt in to partial bundle conversion

Partial conversion converts supported shaders and preserves unsupported Shader objects byte-for-byte.
It does not convert selected programs inside an unsupported shader.
The default remains strict: one unsupported shader prevents all output.

```csharp
BundleConversionResult conversion = await BundleConverter.ConvertAsync(bundleBytes,
    new BundleConversionOptions { AllowPartialConversion = true });

foreach (BundleDiagnostic diagnostic in conversion.Diagnostics)
    logger.Warn(diagnostic.Message);

if (!conversion.HasOutput)
    return;

// IsPartial identifies mixed output. Success remains false for that output.
// Apply the consumer's explicit partial-output policy before loading these bytes.
```

The result distinguishes complete output, partial output, and rejection:

- `Success` is true only for complete output. Existing consumers retain their strict behavior.
- `HasOutput` is true when `BundleBytes` is not null, including partial output.
- `IsPartial` is true when output contains preserved unsupported shaders.
- `PreservedUnconvertedShaders` counts unsupported Shader objects verified byte-identical in the output. It is zero on rejection.
- `Shaders` contains reports only for shaders whose conversion rule succeeded. Reports alone do not mean that output exists.
- `Diagnostics` retains each unsupported shader's first rejection, serialized member, and original object ID, including on partial output.

If no shader converts, the converter returns no output. Partial conversion is not a no-op success.
Bundle-wide parsing, resource-limit, and preservation failures still prevent output.
Malformed structures in known shader schemas also prevent output, even when another shader can convert.
These checks include blob ranges and compression, program tables, metadata indices, decoded envelopes, and known DXBC structures.
Partial mode inspects these structures before a rule can reject a shader for unsupported lighting or dependencies.
Fatal validation failures cannot enter the fallback between conversion rules.
Diagnostics use `InvalidBundle` for malformed data, `UnsupportedBundle` for resource limits, and `PreservationFailure` for failed preservation checks.

Unknown schemas, envelope versions, and unsupported layouts remain opaque.
The converter does not interpret those contents with a different schema or certify their validity.
Only genuine feature or layout rejections remain `UnsupportedShader` and can preserve a Shader object in partial output.
`ConvertAsync` copies the partial-conversion option before it schedules work.
`AllowPartialConversion` and `AddUrpTags` are independent options.

Partial output is only a structural candidate. It does not establish Unity loading, correct rendering, or headset compatibility.
Unsupported shaders retain their original programs, tags, dependencies, and references. They can still fail in the target runtime.
The runtime requirements describe converted shaders only. Their absence does not establish that a preserved unsupported shader works.
Consumers must not identify native shaders by name, substitute generic shaders, or enable compatibility programs on unsupported shaders.
Keep runtime acceptance separate from the decision to emit partial bytes.

Pixel-stage conversion preserves bounded `SV_IsFrontFace` inputs, which report whether a triangle faces the camera.
The accepted forms are a scalar `UINT32` input used as an unmodified `MOVC` condition, direct `AND` source, or direct scalar-x `UTOF` into one temporary lane, and an unused signature entry. The `UTOF` form retains the original unsigned conversion and arithmetic; extensions, control bits, source modifiers, vector destinations and output-register destinations reject. See the [D3D11 UTOF instruction](https://learn.microsoft.com/en-us/windows/win32/direct3dhlsl/utof--sm4---asm-).
The incoming face word and bitwise instructions remain unchanged; conversion does not infer or replace the rasterizer's value.
The converter keeps the original face declaration, calculations, and culling state.
It also preserves integer `NEG` on scalar-x eye reads consumed by `IADD`.
Other eye modifiers remain rejected.
These rules do not supply legacy lighting, shadows, or shader dependencies.
Dependency diagnostics include the source Unity version, original reference IDs, parsed links, and fallback labels.
Labels explain the rejection. They never select replacement shaders or establish native object identity.

The metadata-driven rule also accepts bounded SM5.0 pixel programs when Unity metadata type `18` matches the original DXBC stage and model.
It retains the original `SHEX` code chunk and model token.
The supported sample extension retains its resource dimension and FLOAT return types.
Other models, instructions, extension chains, and resource contracts remain subject to the existing rejection rules.
Native Unity loading and rendering for this path remain unverified.

The bounded FLOAT `RESINFO` form preserves queries of an unchanged ordinary Texture2D view.
It retains the original mip operand, result swizzle, view dimensions, mip count and out-of-range behavior.
SM5 also supports the exact resource-dimension/four-FLOAT extension for unchanged Texture2D or TextureCube views when the extension and resource declaration agree. Query dimensions are not retargeted.
UINT, reciprocal, UAV, unextended Cube and stereo-array query forms remain unsupported; the converter supplies no inferred texture size.

## Original SPI program API

`ShaderConversion.Core.D3D11OriginalSpiRetargeter.Convert(originalProgram, verifiedPlan)` handles an already-instanced vertex program.
It preserves the original instance input, eye calculation, layer output, signatures, arithmetic, and instruction order.
It relocates proved stereo-buffer reads into the 66-row `UnityStereoViewBuffer` layout.
The rule accepts straight-line SM4.0/SM5.0 programs without texture resources or object-buffer indexing.

Build the `ProgramRetargetingPlan` from the original serialized binding and keyword metadata.
The caller must establish stereo instancing, not object or procedural instancing.
Each relative read must stay within its declared matrix or camera-position bank for both eyes.
Retain the original program, append the returned bytes, and update the appended program's binding metadata.
This API does not choose Unity variants, edit bundle metadata, or supply runtime buffers.
It rejects nonempty `SignedScalarInputRanges`, non-null `PerEyeScalarTail`, and non-null `ObjectInstancing` with `Unsupported` and no output.
These features belong to the metadata-driven retargeter below. Original-SPI relocation cannot silently ignore them.

Checks cover 76 real vertex records with 33 distinct bytecodes from nine shaders.
Their original and converted programs passed 198 offline disassembly, compilation, and SPIR-V checks.
These checks do not prove native program selection, buffer delivery, or rendering.
The Unity 2021 runtime guard remains in place until those integration contracts are established.

Core results expose `RejectionKind` separately from diagnostic text.
`InvalidData` and `ResourceLimit` are fatal when assembling a partial bundle.
`Unsupported` means the decoder cannot establish support, not that opaque data is valid.
`D3D11ProgramValidator.Validate` checks understood structures without converting a program or selecting runtime bindings.
It also checks understood constant-buffer declarations, direct row bounds, and declared indexing modes.
For completely decoded SM4 programs, it rejects missing, duplicate, or invalid texture and sampler declarations used by the program.
These checks do not prove relative index values, original draw counts, native resource ownership, or runtime delivery.

The metadata-driven `D3D11ProgramRetargeter` accepts an optional `PerEyeScalarTailMapping` through a separate `ProgramRetargetingPlan` constructor overload.
The original constructor remains available. The mapping expands one defined scalar in the buffer's final row into two eye-indexed rows.
A row occupies 16 bytes. Eye 0 reads the original row, and eye 1 reads the added row at the same component.
The caller must supply each eye's exact source-equivalent scalar bits and update the appended program's binding metadata.
This changes addressing, not the original arithmetic. It supplies no runtime values.

The mapping requires an SPI vertex stage, exact declarations, explicit component masks, and direct original accesses to that buffer.
It cannot share the eye-index or `UnityStereoGlobals` buffer. Undefined components remain unread.
`D3D11ProgramRetargeter.ValidateConstantBufferAccesses` provides a separate, bounded declaration and read-range check without conversion.
It can detect known buffer errors alongside length-delimited unsupported instructions.
The bounded class-3 `CUSTOMDATA` immediate constant buffer uses its second DWORD as the total block length.
One declaration may contain 1..4096 raw vec4 rows; its complete payload and every original read operand remain unchanged.
Reads require one direct UInt32 row or an unmodified scalar temporary, optionally added to a direct UInt32 base.
Dynamic reads retain the original D3D constant-buffer indexing and out-of-bounds zero behavior; no range, value producer, native CB slot or runtime admission is inferred.
Other custom-data classes, mixed or duplicate declarations, malformed lengths and unqualified operand shapes remain rejected.
The check does not establish general program validity, shader-model validity, relative-index safety, or conversion eligibility.

`umin` preserves component-wise UInt32 minimum with unmodified integer sources. `continue` is retained as the original transfer to the innermost enclosing LOOP, including across IF/SWITCH; malformed controls, operands, unbalanced flow and placement outside LOOP reject. Native induction/range proofs reject a body containing CONTINUE, which could bypass the proved increment. No new loop bounds or source range are inferred.

`imin` retains signed Int32 component-wise minimum and optional source two's-complement NEG, including the original destination mask and source swizzles. Float ABS/ABSNEG, saturation, reserved controls and unqualified source kinds reject. This adds decoding and preservation only; it supplies no source value, index clamp, range proof or CPU arithmetic replacement.

SM5.0 pixel `deriv_rtx_coarse` and `deriv_rty_coarse` retain their original component-wise float source swizzle, NEG/ABS modifiers and optional saturation. Other models/stages, reserved controls and unqualified derivative opcodes reject. The original native rasterizer, 2×2 pixel-quad placement, helper invocations and sampling footprint remain necessary source obligations; no CPU derivative or host footprint is substituted.

`ProgramRetargetingPlan` also accepts `SignedScalarInputRange` descriptors for exact original buffer components.
Each descriptor defines an inclusive signed Int32 range for the entire draw, separate from the readable-component masks.
Registers are 0..14, rows are 0..4095, and components are 0..3. Each row contains 16 bytes, and each component contains four bytes.
The constructor rejects invalid locations or inverted ranges. Older plan constructors use an empty range list.

The caller must establish the original non-array Int32 metadata field and enforce its range without changing the stored value.
The converter does not supply values, convert them to floats, or enforce the range at runtime.
`D3D11ProgramRetargeter` requires each range to participate in a bounded relative-read proof through a direct, unmodified scalar loop bound.
It rejects unused ranges, duplicate locations, unreadable or undeclared components, and overlaps with rewritten stereo fields.

The proof supports a nonnegative initial counter, signed `IGE` exit, and unconditional unit increment without overflow.
Qualified `IF`/`ELSE`/`ENDIF` blocks must remain inside the guarded body and cannot change the counter.
Nested range-qualified loops and unsupported control transfers remain rejected. Negative and zero bounds retain the original skipped-loop behavior.
This support preserves original instructions and calculations. It establishes safety only under the stated input conditions, not a native producer guarantee.

`D3D11ProgramRetargeter` checks every relocated stereo-buffer read against its original declared rows and the matching source and target banks.
These checks also apply when the plan omits readable-component masks. Unproved or out-of-bank accesses return no converted program.
Relative indices need a direct matching eye binding or an unmodified `MOV`/`ISHL` chain that proves both source eyes, zero and one.
The proof follows individual temporary components and invalidates a value when any instruction in a structured block writes that component.
It does not infer values from one branch, floating-point calculations, or unknown temporary loads.

The proof retains UInt32 shift behavior and uses widened address sums, so addresses cannot wrap into a permitted bank.
When masks exist, both eyes must read only reported components. The original pure-relative row-zero rule retains its separate, stricter restrictions.
Previously accepted unmasked reads can now reject when their index cannot be proved within the banks.
These are structural checks, not proof of native eye values, matrix delivery, shadow views, or target-layer assignment.

The metadata-driven retargeter also preserves qualified scalar `SV_Depth` pixel outputs.
It requires the matching signature, one unindexed depth-output declaration, and original scalar `MOV` writes.
Depth is a special output, not a numbered color register. Reads from it, vector-source writes, and unsupported depth forms remain rejected.
`oDepthGE`, `oDepthLE`, and coverage outputs are not admitted by this extension.

`StageConversionReport.WritesFragmentDepth` records this validated pixel-depth contract.
This additive property appears as `false` in existing serialized stage reports that do not write depth.
The retargeter preserves the original depth writes, calculations, conditional paths, and discard instructions.
It does not substitute interpolated position depth or change the original pass state.

## Bounded Unity 2021 original-SPI append

The bundle rule requires exact Unity `2021.3.16f1` metadata, one standalone D3D11 pass, and tier-independent SM4.0 MONO/SPI pairs.
The original vertex must use a shared object-to-world matrix and a separate, variant-owned `unity_StereoMatrixVP[2]` bank.
The rule also qualifies the measured static camera layout that reads the first stored eye without producing instance-eye or layer output.
That layout receives separate eye selection and layer output, with per-eye VP and camera reads; its original position, normal and camera-direction calculations remain intact.
The fragment resources must contain only supported material fields, Texture2D properties and the qualified original native-time group.
The rule binds every fragment declaration and read to composed metadata through a no-edit Core conversion.
It requires byte-identical output and discards the checker's copy. Overlapping shared and variant fields are invalid.
Other feature families, stages, object instancing, dependencies, shared stereo groups, and optional tag insertion remain unsupported.

The rule retains every original table entry and reference. It appends one parameter entry, one retargeted vertex, and one unchanged fragment-program copy.
The appended vertex parameters rename `UnityStereoGlobals` to `UnityStereoViewBuffer` at the same slot, with 1056 bytes and the matrix bank at byte 512.
Qualified camera fields retain byte 1024 and gain per-eye addressing. Qualified native-time fields retain their original bits through a private binding alias.
The source bank stays at byte 384 in its original 1088-byte group. Original common blocks, requirements, name indices, tags, and object references stay unchanged.
The marker is a new local keyword. Existing global/local flags and indices remain unchanged.
Program counts exclude standalone parameter entries; each qualified pair appends two programs and one parameter entry to its retained mixed table.

Every candidate reports `Unity2021OriginalSpiNativeBinding`. The unchanged adapter rejects this requirement before registration, even though offline conversion returns output.
Native selection, shared and variant buffer delivery, and original eye/layer behavior still require proof on the pinned runtime.
The rule adds no SPS program or compatibility MONO variant. Do not enable the marker for MONO or waive the runtime requirement.
Strict and partial conversion remain atomic per Shader. Unsupported shaders can remain unchanged only in partial output, with at least one converted Shader.

`BundleConverter.ConvertIndependentShaders` is the opt-in for a consumer that supports only some of
an archive's shader requirements. Return a hold reason for a rejected report. Its original Shader
object stays byte-identical, and the existing `IsPartial` and `ConsumerShaderHeld` diagnostics report
the gap. The callback receives exact report identities, not Material or renderer ownership. Local
converted dependency closures still require the graph APIs. A consumer that mounts the returned archive
must bind only its admitted shaders, keep normal native safety checks, and report partial coverage.
`ConvertedShaderAddressCatalog.CreateForConvertedSubset` provides exact addresses for the converted
objects in such an archive. The ordinary catalog API still requires a complete result.
For an explicitly accepted partial result with local Material-to-Shader pointers, use
`CreateForConvertedSubsetWithLocalMaterialHolds` to add both address sets in one derivative.
Load the converted Shaders from `Entries` and the retained Shader's Materials from `HeldMaterials`
in that exact derivative. The Material addresses are ownership evidence, not a native rendering plan.
The consumer must still hold or replace the affected slots before they can render, respect complete
material arrays and shared dependencies, and report the result as partial. A positive external Shader
reference can be left untouched when its file ordinal, resource type, path and reserved GUID identify
Unity's built-in resources unambiguously. A virtual alias or a conflicting local member prevents
that exemption. This establishes only that the reference cannot target a held local Shader. Other
non-null external Shader references still prevent local recovery.

Animator proof capture resolves local path IDs through the validated source snapshot.
For mesh filters, mesh renderers, skinned mesh renderers, particle systems and their
renderers, an ownership check can read just the leading `m_GameObject` pointer after
validating the entire component layout. Other layouts use the full reader. Later
checks that need more fields read the full component and count its bytes only once
against the member budget.

Each prefab can have up to 128 independent Animator proofs. A clip object is bounded
to 64 MiB by its typed read; its streamed UInt32 curve words share that same 64 MiB
byte budget (16,777,216 words). Dense clip curves, streamed payloads over the budget
and malformed or truncated streams stay held. Animators on childless
Transforms can share verified Transform clips from the same local controller when
they have no Avatar or root motion. Each keeps its own identity, hierarchy path,
settings and missing-target checks. The shared work budget counts up to 4,096
additional instance, clip slot and binding records combined. Receivers and
non-leaf hierarchies still require independent validation.

An Animator with a verified local Avatar, Transform hierarchy and no controller may report
`AnimatorTransformAnimatorProof.HasPassiveLocalAvatar`. Its strict `Qualified` flag stays false.
A consumer opting in must preserve the Avatar and serialized settings, including root motion,
on the source and each clone. Stop using that route if the Avatar changes or disappears, a
controller is attached or a playable is bound. Animators with controllers still need their own
animation proof.

For Unity 2017.3 and 2017.4, only the passive local Avatar route accepts an Animator
without either serialized keep-state field. In that case the expected value is false.
Verify the loaded value on the original and its clones. Later supported layouts still
require exactly one recognized keep-state field.

An Animator with `HasGenericLocalAvatar` has a local generic rig and a verified
controller. This is a separate opt-in. `Qualified` and the other opt-in flags
remain false. The clips can drive Transforms and retained renderer properties.
Humanoid mappings, root motion, missing targets and activation curves stay outside
this route. On the inactive source and cache clones, require a valid nonhuman
Avatar, a matching controller and clip set, and no bound playable. Apply the
renderer checks below to every non-Transform binding. When handing off a live
instance, compare its Avatar and controller references with the prepared copy
and verify the component path and settings. The controller may already be playing.
Rebuild the decision if the rig, controller, hierarchy or targets change.

Outside a Canvas hierarchy, a RectTransform can own an Animator or receive
inherited Transform curves. Keep the original RectTransform and validate the
actual binding type and channel. UI layout properties remain unsupported.

An Animator with `HasNativeRendererCurves` has a structurally verified controller and
clip table. Its Transform-only `Qualified` flag remains false. Each non-Transform binding
resolves to one local mesh or skinned mesh renderer. The consuming mod must check the
retained property before publishing the prefab. Use the binding's child-index path relative
to its Animator and verify the exact component mapping on the inactive clone.

* For material bindings (custom type 22), the low 28 bits identify the property by Unity
  animation hash. The upper nibble selects vector channels 0–3, color channels 4–7 or
  scalar 8. Check the actual shader declarations across the renderer's material slots.
  Include texture scale and offset vectors where supported. Reject absent, incompatible
  or ambiguous matches.
* For blend shapes (custom type 20), retain the identical shared mesh and weights on
  the skinned renderer. Match the full shape name hash and reject ambiguous matches.
  A removed shape can stay unbound if the channel is absent on both sides and the
  graph cannot replace the mesh. Never redirect it to another shape by index.

`HasUnboundNativeOutputs` is a separate opt-in for a native graph without activation
curves. It may contain an event within the finite clip interval with no function, payload,
reference or options. Events with any of these fields populated stay unsupported. A clip can address
a renderer on one Animator and have no receiver on another.
For each `IsUnboundMaterial` binding the source target has only a Transform and possibly
an Animator. Retain the complete controller, clip and component mapping. Check that the
original and every clone still have no renderer there. Never redirect the curve or add a
renderer to that target. Check all other bindings as above. Consumers that cannot preserve
these conditions must decline the graph.

A shared clip may also refer to a path that does not exist below this Animator.
`HasMissingTargetPaths` requires an explicit opt-in covering the whole graph.
For each `IsMissingTargetPath` binding, verify the nonzero path hash has no receiver
on the source or any clone. Never interpret its empty index list as the Animator root.
Retain the original curves and their order. Validate every other binding, including
activation subtrees and unbound materials, under the same rules as above. Report
missing outputs as degraded and decline the graph if the hierarchy changes.

Keep the native Animator and its targets together. A replacement material that drops
an animated property cannot own the affected group. Leave independent groups eligible.
Unity evaluates the curves during playback. A structural match alone cannot establish
that the effect is visible or that a particular camera path can render it.

`HasNativeVisualActivation` is a separate opt-in for graphs that animate
`GameObject.m_IsActive` on visual descendants. The proof checks the entire affected
subtree, including inactive nodes. It permits Transforms, mesh filters, mesh or skinned
renderers and particle systems with their renderers. A subtree containing a
`MeshCollider` also carries the `MeshCollider` component contract below. An Animator
cannot toggle itself or a subtree containing a script, audio source, camera or
unsupported physics component.

Consumers must keep every target beneath its bound owner and check the exact mapped
parent and initial local activation state on the inactive clone. Validate any renderer
curves in the same graph as described above. This flag leaves both `Qualified` and
`HasNativeRendererCurves` false so older consumers cannot opt into activation by
accident. Prepare live draw ownership for geometry that can wake. A renderer deferred
on the assumption that it stays inactive cannot service an activation curve.

`RequiredComponents` is an exclusive opt-in for a graph that also needs native
component support. `None` grants no permission on its own. When flags are present,
all older opt-ins stay false. Reject unknown flags and validate the complete set on
the source and inactive clone before permitting playback. Preserve the activation
and missing-path checks above when their flags are set. The other requirements are

- `OneShotAudio` preserves local non-looping clips, routing and settings. A curve
  for enabled state, volume or play-on-awake needs exactly one matching source.
- `NestedAnimator` requires every affected Animator to pass its own proof and
  preserve its controller, hierarchy, settings and clips.
- `SpriteRenderer` requires the matching sprite, renderer and materials.
- `RendererVisibility` preserves the initial enabled state of the mapped mesh,
  skinned or line renderer. Prepare draw ownership before a curve can enable it.
- `LineRenderer` retains the line on the same object, including geometry,
  materials and width settings. For native width curves, custom type 29 must
  identify `m_Parameters.widthMultiplier`. Line material curves follow the
  existing material-property checks.
- `MeshCollider` covers an enabled-state curve targeting one resolved mesh
  collider and any `MeshCollider` inside an activated visual subtree. Preserve the
  native component, mesh, initial state and ownership. The saber consumer requires
  a resolved mesh and no attached rigidbody. Both routes carry the `MeshCollider`
  required-component obligation.
- `TrailRenderer` covers activation of native trails with auto-destruction
  disabled. Preserve their component, lifetime, emission and material settings.
  This flag does not supply a draw path.
- `MaterialReference` identifies native MeshRenderer material slot curves
  (custom type 21). Each key selects a local material from the clip mapping
  table. The binding attribute is the zero-based slot on the resolved renderer.
  Preserve the clip and pass each affected renderer and slot to the runtime
  compatibility plan. Even repeated references to one material can restore a
  borrowed object over an instance's private color copy.
- `ParticleParameters` covers native particle scalar curves (custom type 27) for
  emission rate over time, noise strength, trail width over trail and shape scale.
  For each resolved target, preserve its unique system and paired renderer on the
  same object, including module settings, references, materials and streams. Keep
  the native clips intact. Unity evaluates them during playback.

An Animator still cannot activate itself. Scripts, rigidbodies and other
unsupported components in an activated subtree still prevent admission. These flags describe
the graph only. Evaluate shader and material compatibility independently.

For a local AnimatorController, `ClipPathIds` and `Clips` preserve the serialized slot
order and count, including repeated references. Packed motion indices must be in bounds
and cover every distinct clip in the table. Several motions may use the first slot for
the same clip. The converter verifies each clip once per Animator because its Transform
paths depend on that Animator's hierarchy. Null, external and missing clip references
remain unsupported. Consumers comparing the loaded clip list must preserve multiplicity.

A model-only host can opt into `BundleConverter.TryDetachScreenOverlay`
after preparation when an independent screen-space overlay blocks the body.
Pass the immutable original archive and its `AnimatorTransformProof`. A null
result leaves the existing route unchanged. This operation supports a single
proven prefab with a separate screen overlay containing UI components and
Animators. It rejects shared incoming references, world-space UI and ancestor
Animators. The private result detaches the overlay without removing its objects.
Prepare this copy again and use its own proof for native loading. Keep the input
hash separately for cache identity and report the missing overlay as degraded.
This is optional for model consumers and does not apply to map effects.

A prefab can have legacy `Animation` components without any `Animator` components.
`LegacyTransformAnimations` lists only components whose sole local default clip
has uncompressed Transform curves on uniquely resolved descendants. Events,
material or activation curves, object references and missing targets exclude
that component. Resolve each entry by child ordinals and component index on the
exact imported root. Check the native clip and playback settings before retaining
the source and clone. An empty list gives no permission to retain legacy animation.

For one local AnimatorOverrideController over a local AnimatorController,
`ControllerPathId` identifies the wrapper. The effective clips retain the base
slot order. Replacements are keyed by original clip and applied simultaneously.
A null replacement retains the original. Duplicate or unknown keys, external
references and nested overrides remain unsupported.

`NativeAnimationRequirements.ParticleForceField` requires explicit consumer
support for retaining a native ParticleSystemForceField and its particle influence
relationships. The proof excludes vector field textures. Consumers that cannot
preserve these components must hold the affected group.

`NativeActivationPeers` requires the consumer to preserve native physics and
text components on activated objects when cloning. `UnavailableScripts` requires
checking the inactive hierarchy for missing script slots. Reject a live script
on the animated target or activated subtree. Preserve the local controller and
check any generic Avatar independently, including when the clip also activates
objects. A missing script does not provide its authored behavior.

Mixed local and external shader references can use an independently compiled
authored primary when the parsed dependency list is empty. Local references
must resolve to shaders. The standalone forward load copy can omit a fallback
name when its single local target introduces a compatibility keyword and the
tagged primary has one complete vertex/fragment pass. Source declarations and
dependency pointers remain available for inspection. The runtime still checks
native pass selection and material ownership.

An empty clip table still requires a local controller with no motion references,
behaviours, IK, value channels or default outputs. The layer and machine tables
can both be empty. A machine without states must have a zero default index and
no Any State transitions. Preserve the controller reference and verify its
empty clip list on the loaded object and clone.

Malformed known data remains fatal in both modes.

The original dependency-graph entrypoint also has a separate last offline route for original player camera, Vertex, ShadowCaster and feature/object-instance cohorts. The older player shape retains its exact `2021.3.16f1` contract; recognized stage-mask shapes use their complete storage descriptor and compiled proofs. Genuine SPI-only cohorts can qualify without inventing MONO programs; static first-eye reconstruction still requires an actual matching MONO program. Authored SPS records remain untouched with their original raw input obligations. It retains every mixed-table program and parameter entry, common/variant descriptor, ordered root, original selector and authored subshader/pass association. Programless capture passes remain present with unfulfilled capture delivery. Appended SPI-only selectors reuse the exact source parameter entry; original native slots, resource declarations, arithmetic and relative addresses stay unchanged. Two-element structures retain their exact fields/stride, original base addition and physical `P=2*V+E` carrier. All compatible original VS/PS links are checked, including stage-specific keyword domains. Exactly repeated selector occurrences qualify only with matching original record, parameter, bucket and program associations. Native view/time/projection fields can compose across common and variant metadata only with exact typed offsets, original extents, nonoverlapping occupancy, binding agreement and compiled-read validation. A scalar instance carrier can remain unobserved only when every compatible complete fragment proves it unconsumed. Layer output follows an already-proved eye value with unit stride, including direct integer parity. A source VS without a layer output can gain only fresh `P&1`/layer mechanics after proving a paired original VP read; this requires unfulfilled D3D11 OPTIONS3 and same-eye dispatch obligations.

A separate static first-eye profile requires complete paired MONO/SPI signatures and arithmetic that differ only by proved native field extents and addresses. Its vertex path retains the canonical object/VP layout and appends per-eye VP indexing and layer routing. Its pixel path maps the canonical MONO camera-position field to the paired stereo field while retaining every complete non-eye group and resource identity. An unused source instance-signature tail can supply the vertex physical-eye input; an unused pixel layer-signature tail can supply the flat rasterizer eye. Each tail must be the last canonical scalar UInt32 input and have no original declaration or read. Consumed inputs, ambiguous pairs and other fixed-eye arithmetic reject. Both original stages remain unchanged, generated stage links must pass, and only vertex derivatives claim a new layer output. `Original2021StaticFirstEyeDraw` remains an unfulfilled native requirement. Variant texture validation checks stored declarations against bytecode; it does not supply camera capture or array-depth resources.

Original pixel programs can retain conditional early returns outside loops when every reachable return has definitely written each required output component. Returning arms do not contribute writes to continuing arms, and loop bodies establish no definite output writes. Every original buffer read still passes the existing index proof, which conservatively intersects both syntactic IF arms. Vertex programs retain their single final return; return-in-loop, switch and `RETC` instructions remain unsupported.

A readonly structured-source extension derives its actual byte stride from the original declaration and matching load extensions, with aligned strides from 4 through 2,048 bytes and every static load footprint inside that stride. Original logical-instance plus Int32 base addressing retains modulo-UInt32 behavior and unchanged SRV slots and record bits. `Original2021StagePlan.StructuredBufferRegister` and `StructuredBufferByteStride` retain that contract; the earlier constructor and particle-specific stride-56 wrapper keep their existing meaning. Resource view, capacity, out-of-bounds behavior and draw delivery remain unfulfilled.

Each appended stage reports mandatory `UnadmittedOriginalShaderData` with typed `Original2021Source`: every common and variant extent/field (including unread data and padding), original resource/sampler association, parameter index, paired source banks, instance stride and compiled links. `Plan.ContainsDraw` checks supplied original shader-entry units only: original two-element base `B` must be zero or one, `B+V<=1`, and SPI first/count must preserve complete eye pairs without overflow. It neither infers native first-instance semantics nor permits clamping, splitting or replacing source values. Native common/variant composition, stored-program selection, input producers, resource views, per-eye viewport/depth state and draw lifetime remain unverified. The unchanged default adapter rejects each mandatory stage obligation, even when preview mapping or a generic native provider is available. This graph-only route runs after existing rules reject; existing successful standalone and graph routes keep their ABI.

Ordinary constant-buffer address proofs follow reaching integer definitions across branches and loops. Constants, unsigned minimum/masks, bounded integer arithmetic, conditional selections and proved comparisons may establish a readable row interval. Joins include every reaching path; overflow and unconstrained native or floating-point inputs do not acquire bounds. Declared row counts and readable field masks still constrain bounded proofs. Existing explicit native-range preconditions remain separate and reported.

Unchanged vertex loops can qualify when complete native-index and exit-output proofs succeed. Loop writes invalidate prior eye/object index facts before the loop and cannot establish facts after it; an independently proved expression can reestablish them. Loop-only writes cannot prove that an output is initialized when the loop may run zero times. Early vertex returns and unqualified continuation shapes remain unsupported. This supplies no iteration count, native input value or runtime permission.

An unchanged original source can instead retain an ordinary buffer read under an explicit `Original2021Buffer.PreserveOriginalView` contract. Only reads that need this alternative appear in `Original2021Source.OriginalBufferViewReads` and the mandatory `OriginalConstantBufferViews` requirement; bounded sources add no such obligation. Each entry copies the exact source declaration and read words, consumed lanes and original instruction offset. The consumer must supply the exact original resource/view identity, visible origin and extent (including ranged bindings), binding/null state, every accessible bit including padding and storage beyond nominal metadata, producer timing, source draw/eye association and lifetime. Declaration or metadata size does not prove native view size. This route changes no address or value and supplies no provider. Relocated or duplicated banks, paired stereo fields and instance/base arrays retain their separate proofs. Offline preservation reproduces every reported occurrence; default admission and the diagnostic reader reject unfulfilled original-view contracts.

Flat nonplayer sources use the same contract after the strict source proof rejects an ordinary read. `OriginalSpiSource.OriginalBufferViewReads` identifies actual SPI occurrences; `PairedMonoBufferViews` separately identifies occurrences needed to qualify each retained MONO companion. Unused eligibility creates no obligation. Static-first-eye and camera correction proofs remain strict, and every adapted stage link still requires its complete independent proof. Preservation checks bind all reported occurrences to the original source program and pass.

Preservation also accepts standard NEG/ABS operand modifiers on shader-owned immediate constant buffers and FLOAT `RESINFO` queries on unchanged Texture2DArray declarations. Their original words and resource dimensions remain intact; unknown extension chains and mismatched declarations still reject. Ordinary UInt32 stage varyings may carry a proved eye value in a packed lane when every stage and emission writes that exact lane and pixel interpolation is flat. Static pixel pairs associate `SV_IsFrontFace` by its canonical rasterizer semantic when an unused layer occupies another lane, retaining the original SPI signature and all other interface checks.

`D3D11MonoToSpiRetargeter.ConvertStaticStereoCamera(program, fragmentProgram, plan)` exposes the separately qualified static native-stereo camera conversion through `MonoToSpiStaticStereoCameraVertexPlan`.
The caller must prove the original draw fields, first-eye VP/camera bank, complete source instructions and fragment producer links before constructing the plan.
The API adds eye/layer output and relocates VP/camera reads while preserving the original shading arithmetic. It supplies no native camera values or Unity variant selection.

## Bounded MONO-to-SPI program API

`D3D11MonoToSpiRetargeter.Convert(program, plan)` translates a narrow MONO vertex layout without replacing its arithmetic.
Build `MonoToSpiVertexPlan` from proved serialized bindings and the original program envelope.
The accepted buffers contain only `unity_ObjectToWorld` and `unity_MatrixVP` at the documented offsets.
The API preserves the object-to-world binding and repurposes the view-projection slot for the 1056-byte `UnityStereoViewBuffer`.
It adds instance-eye selection, indexed per-eye view-projection reads, and render-target layer output.

This API does not append Unity variants or change serialized bindings.
The caller must retain original programs and establish metadata selection, stereo-buffer delivery, and required D3D11 capability before runtime use.
Native Unity selection and rendered behavior require separate qualification.

The bundle converter also supports a bounded MONO-only path for the verified 2019.3 and exact qualified 2019.4 layouts with one vertex/pixel pass.
It requires those two vertex matrix bindings and material-only fragment resources.
Declared material Vector properties can use one through four compiled float components, with their original native offsets and widths.
Color properties require four components, while Float and Range properties require one. Missing properties and reads outside declared components remain unsupported.
It preserves the original MONO programs and appends separate SPI programs with `STEREO_INSTANCING_ON` and `ASSET_PIPELINE_COMPATIBILITY`.
The appended metadata and envelopes both replace scalar `unity_MatrixVP` at byte 272 with `unity_StereoMatrixVP[2]` at byte 512.
The target buffer is `UnityStereoViewBuffer`, with 1056 bytes at the original VP register. The native `UnityPerDraw` binding stays unchanged.
Global/local feature keywords, shader models, hardware tiers, original requirement bits, materials, and render states remain intact.

Every such candidate reports `MonoToSpiNativeBinding`. The current Unity adapter rejects this requirement before registration enables compatibility materials.
Do not enable the compatibility keyword until native selection, stereo-buffer delivery, and eye/layer behavior are established for the target runtime.
This path supplies no compatibility MONO variant or legacy MONO camera-buffer alias.
Private constant-buffer probes and successful bytecode compilation do not establish automatic URP/XR delivery.

The exact `2019.3.2f1` single-pair native-time cohort also retains the original fragment `UnityPerCamera`/144 binding at cb1 with Float32 `_Time` at byte zero.
Its authored scalar/vector material groups and Texture2D resources qualify through complete property ownership, offsets, widths and compiled reads; they do not require a fixed authored field list.
Native time, original unread words and padding, material override resolution and native selection remain separate unfulfilled obligations.

The additional exact `2019.3.2f1` native-time Trail profile qualifies one static SM4 vertex/fragment pair with original requirement bits 227, its 19 authored properties and five Texture2D bindings.
Its original `m_HasInstancingVariant` capability flag remains true; no executable object-instancing or procedural variant is inferred from that flag.
The original fragment arithmetic, pass states and two programs remain intact, and two SPI programs are appended.
`MonoToSpiNativeTimeTrailInstancingCapability` retains the unresolved native capability and selector obligation. Actual instancing/procedural selectors and buffer inputs remain unsupported by this profile.

The separate exact `2019.3.2f1` Trail2 profile retains both original static selectors, including `_USEVERTEXCOLOR_ON`, its 13 properties and three Texture2D bindings.
The rule retains the original programs and appends matching SPI programs. Original fragment bytecode, including the distinct vertex-colour consumption, stays exact.
The original instancing capability flag remains true and its native selection obligation remains unfulfilled.

The separately qualified exact `2019.3.2f1` and `2019.3.15f1` FireTrail rule retains both original ForwardBase and ShadowCaster passes.
It appends SPI viewer programs with paired-eye VP inputs. Its appended compatibility-only MONO shadow programs retain byte-identical light-projection and bias arithmetic, using private aliases for the complete original light/face/slice draw groups.
The shadow pass receives no viewer-eye projection. Original pass capability flags, all 17 material properties, selectors, fragments and dependencies remain intact; the mixed pass contract has no generic MONO-to-SPI descriptor.
Original shadow production, scheduling and runtime admission remain unfulfilled.

For a native `$Globals` group, the structural converter can preserve `_DirectionalLightRadii` as five unexposed Float32 scalars with one 16-byte slot per element. The shader metadata must agree with the program envelope. This remains a game-provided input on the original report. No value is baked into the shader or material.

The generic typed native-field rule also preserves an undeclared Texture2D with its exact Float32vec4 `_ST` declaration in `$Globals`. `StaticMonoNamedGlobalTextureTransform` records both original bindings as current named-global obligations. The rule does not derive a transform, map another texture property, choose missing-texture pixels or admit whole-source paired banks. The Unity adapter requires complete source/added regeneration and stored/native owner qualification before it can use its existing global/null-texture service. Capture, depth and bloom resources retain their separate contracts.

The separate exact `2019.3.2f1` private Trail profile qualifies the measured 31-property, four-texture, 224-byte material layout. It retains all 16 original programs, appends 12 SPI viewer stages and four compatibility-only MONO shadow stages, and preserves the original shadow and fragment bytecode. It retains native draw/frame/bias inputs and does not project the shadow pass through a viewer eye.

Additional closed screen-effect profiles retain their original projection, view, camera and time inputs. The exact `2019.3.15f1` four-program screen-space family appends four SPI stages; the exact `2019.3.2f1` twelve-program screen-space Fresnel family appends twelve. They retain ordinary Texture2D resources and original sampler pairings. Only the qualified view/projection/camera reads gain per-eye addressing; no clock or projection values are reconstructed. The exact `2019.3.2f1` captured-reflection profile also preserves its named capture pass, all 24 original programs, reflection textures, spherical-harmonic inputs and probe-volume data while appending 24 SPI stages.

The exact `2019.3.15f1` premultiplied transparent native-time family retains both original programs, all ten properties, native time, RGBA vertex colour, texture distortion and `One` / `OneMinusSrcAlpha` blending. The exact `2019.3.2f1` static additive particle family retains both original programs, packed UV/lifetime inputs, HSV colour arithmetic, all twelve properties and three texture/sampler bindings. Each appends two SPI stages. These profiles preserve their original native inputs and report separate unfulfilled delivery and draw obligations; conversion does not establish runtime admission or original appearance parity.

The separate exact `2019.3.2f1` authored native-time profile retains its 288-byte material group, both global colour selectors, three original local keywords and all four original programs. It appends four SPI stages while retaining original distortion, fade and time calculations. Its stored instancing capability flag is preserved; it does not establish an executable object-instancing variant or native delivery.

The existing advanced Fresnel profile also accepts the measured exact `2019.3.15f1` family with identical original compiled programs and stage layouts. This release requires the original transparent premultiplied blend, disabled depth write and measured dependency indices. All twelve original programs and their protected arithmetic remain intact; twelve SPI stages are appended through the same qualified view, projection and camera conversion.

`D3D11MonoToSpiRetargeter.ConvertLitGlow(program, fragmentProgram, plan)` supports the independently qualified exact `2019.3.2f1` camera/object/VP cohort.
`MonoToSpiLitGlowVertexPlan` describes cb0 camera xyz at 64, cb1 ObjectToWorld at 0 and WorldToObject at 64, and cb2 VP at 272.
The appended SPI vertex keeps all original position, normal DP3/RSQ and camera-direction calculations, including the output the fragment does not consume.
It moves camera reads to stereo xyz at 1024 with 16-byte eye stride and VP reads to 512 with 64-byte eye stride in the same 1056-byte buffer.
Original programs, fragment arithmetic, native camera/draw metadata, material properties and pass state remain intact.
`MonoToSpiLitGlowBindings` retains the original native values and same-eye camera/VP/layer obligations; runtime admission remains closed.

The separate exact `2019.3.2f1` and `2019.3.15f1` Metallic cohorts share this strictly qualified vertex layout while their original fragments consume camera direction and normals.
Its three original material properties, 48-byte fragment group and texture sampling remain intact.
`MonoToSpiMetallicBindings` keeps same-eye camera/VP/layer and native delivery requirements distinct from Lit Glow.
Its original fragment programs, native camera/draw groups, properties and pass state remain exact; the serialized added camera array retains byte offset 1024 and two elements.

`D3D11MonoToSpiRetargeter.ConvertDebris(program, fragmentProgram, plan)` supports the separate exact `2019.3.2f1` static SM4 Debris cohort through `MonoToSpiDebrisVertexPlan`.
Its three vertex bindings retain authored `_MainTex_ST` in `$Globals`/112 at cb0 and ObjectToWorld in `UnityPerDraw`/176 at cb1; VP moves from `UnityPerFrame`/368 at byte 272 to `UnityStereoViewBuffer`/1056 at byte 512.
The original fragment program remains byte-exact, including texture/color arithmetic, object-column normalization and active slice discard. Seven original properties, hidden slice vectors, UV/object-position links, texture/sampler bindings and opaque depth/pass state remain intact.
`MonoToSpiDebrisBindings` and `MonoToSpiDebrisPassScheduling` retain original draw/material/native delivery and discard/depth scheduling obligations. No runtime producer or admission is supplied.
Controlled fpfc captures use the original owning mesh and material, then a private material copy with opposite cut planes and a narrower slice width to exercise discard. Both clipped halves render with zero logged errors; the original material and installed files remain exact.

Repeated property declarations retain their complete serialized array and order. The shared rendering-equivalence rules below allow Inspector-only differences without assuming Unity property precedence. The description is an Inspector label; the property name identifies its rendering value, as documented in the [Unity 2019.3 property syntax](https://docs.unity3d.com/2019.3/Documentation/Manual/SL-Properties.html).

The unadmitted graph also has static SM4/SM5 MONO routes for exact `2019.3.2f1` and `2019.3.15f1` inputs after earlier rules reject. `D3D11MonoToSpiRetargeter.ConvertNativeFields` uses immutable `MonoNativeStereoField` mappings to move only independently qualified view, projection and camera reads into the paired-eye native bank. Every original group, field, resource and calculation remains present; original shadow programs stay MONO and retain their original light projection. Each original and generated vertex/fragment link is checked. Native values, source precedence, pass selection and scheduling remain unfulfilled, and these candidates do not gain runtime admission.

`ConvertOriginalBanks` instead takes one `MonoOriginalBufferBank` for every source constant buffer. A fresh target slot contains all original left-draw words followed by all original right-draw words, including unread fields and padding, without numeric conversion. The generated eye selects `eye * OriginalRows + originalRow`; original declarations, static addresses, arithmetic and resource instructions remain intact. Each original extent is at most 2,048 sixteen-byte rows so its doubled target fits the D3D11 limit. The graph requires exact source native VP qualification, static operands, every original stage link and identical paired original resources. Fragment-only local features require a unique original vertex producer and retain their original selection obligations. `UnadmittedOriginalPairedBuffer`, `UnadmittedOriginalPairedResource`, `UnadmittedOriginalPairedInlineSampler` and `UnadmittedOriginalFragmentLocalSelectors` remain mandatory and rejected by the default adapter.

After existing graph and original SPS source routes reject, exact `2019.3.15f1` MONO owners, including owners with completed local fallbacks, may reuse complete original banks. The additional measured native layouts retain occlusion weights at byte 736, light position/projection parameters at bytes 16/32, shadow strength/fade at bytes 384/400, inverse view at byte 208, inverse camera projection at byte 160 and four world-to-shadow matrices at byte 128 in their exact original groups and extents. Every field type, shape and address remains qualified; the original native VP profile and every compiled stage link still apply. These complete banks copy source-draw bits without deriving inverse matrices, shadow/light values, producers or runtime admission. The prior successful routes retain their output ABI.

The original-bank route also retains validated capture passes verbatim, with `UnadmittedOriginalPairedCapture` requiring their exact source side effects, resources, ordering and eye association. A ForwardBase fragment with no fragment-only local features may retain its authored baseline and VS-only `VERTEXLIGHT_ON` producers; both original and generated links are proved, and every original selector remains present. The measured native layouts include the 128-byte reflection-probe group and 112-byte probe-volume group at their original field offsets. Original Deferred passes retain every MRT output and calculation, with `UnadmittedOriginalDeferredTargets` requiring their original formats, encoding, blend/depth state, viewport and subsequent lighting interpretation. These obligations supply no capture implementation, URP GBuffer mapping or runtime admission.

The structural converter leaves an ordinary authored Texture2D's generated `_TexelSize` vector with the material when the same compiled stage has exactly one matching non-multisampled Texture2D declaration. The vector must be an aligned Float32x4 field in `$Globals`. Camera, capture, and known game textures keep their existing runtime input requirements. This classification preserves Unity's native binding and does not rewrite the program or calculate substitute dimensions. [Unity 6.3 texture properties](https://docs.unity3d.com/6000.3/Documentation/Manual/material-properties-texture-properties.html)

The exact `2019.3.15f1` structural path also retains native texture-size vectors for authored Texture2D properties whose matching compiled declaration is available elsewhere in the pass.
The field must be one Float32 vector4; absent properties, Any/Cube dimensions, arrays and incompatible compiled views reject.
The original mixed native group, all four words, signs/orientation, resource and material/renderer/global precedence remain required. No values or substitute reciprocals are generated.
This follows the version-matched [Unity texture-property contract](https://docs.unity3d.com/2019.3/Documentation/Manual/SL-PropertiesInPrograms.html).

The measured exact `2018.1.6f1` and `2019.3.15f1` StarNest layouts retain the external Float32 `_PostSat` word at its original native offset.
This field is distinct from the authored `_PostSaturation` property. `OriginalStarNestSaturation` requires its original value and resolution; no alias, default or value producer is supplied.
Complete graph conversion also requires each owner's Meta and lighting layouts.

The indirect specular profile retains the native Float32 `unity_IndirectSpecColor` vector at byte 64
in a 368-byte MONO or 96-byte SPS fragment bank. In addition to the existing version profiles,
a validated eight-byte global keyword schema with the `201802150` envelope can qualify by layout.
The fragment stage, hardware tier, requirements, field type, offset and read mask must all agree.
An authored property of the same name prevents admission.
Only the measured fragment read masks qualify. A distinct draw alias requires the complete original group, including unread words and padding; no value, encoding or ambient/probe selection is reconstructed.
`LegacyIndirectSpecularFrameProducer` keeps original assignment, override resolution and timing unfulfilled.

## Runtime compatibility

The SPS-derived metadata path retains the original programs and adds compatibility
MONO and SPI variants. The bounded MONO-only and Unity 2021 original-SPI paths above add SPI variants only.
Enable `ASSET_PIPELINE_COMPATIBILITY` only on consumer-owned
material copies. Do not enable it on original bundled materials.

Read every `RuntimeRequirement` before loading the candidate. A requirement may
refer to an exact legacy camera-buffer layout, the current camera's depth texture,
a native game-global binding, or an original pass that URP does not normally draw.
Setting a tag or supplying zero values does not fulfill these requirements.
Unknown or unavailable requirements must remain explicit failures. If the consuming
mod chooses the original bundle for inspection, label it unconverted.

Depth-writing candidates report an unfulfilled `FragmentDepthOutput` requirement through the structural, MONO-to-SPI, and Unity 2021 routes.
The legacy unmarked-copy path excludes special outputs and leaves qualified depth conversion to the structural path.
The consumer must preserve the original depth convention, attachment, SPI eye slice, viewport depth range, comparison/write state, conditions, and draw timing.
Default runtime admission and the experimental MONO profile reject these candidates. This extension supplies no depth-target service or shadow producer.

`BundleConversionResult.RuntimeBufferPlanOccurrences` retains every complete buffer schema and its
containing member, Shader and report/plan ordinal. `RuntimeBufferPlanGroups` groups only equal complete
schemas, including ordered fields, numeric types, strides and lifetime; `RuntimeBufferPlanConflicts`
exposes unequal schemas at the same binding. The graph result exposes the same APIs with graph
member/archive provenance. Equality does not authorize shared allocation or establish native ownership.
The older `RuntimeBufferPlans` property remains a first-plan-per-binding compatibility summary and can
omit differing requirements; use the additive APIs for complete reporting. CLI and preview JSON include
both forms. Existing runtime conflict and ownership checks still apply.

Buffer plans define the binding names, byte sizes, field offsets, numeric
types, and refresh lifetimes. Bind custom aliases, not URP's engine buffer names.
Matrix fields use column-major storage. A field with `Int32` numeric type needs
integer bits, not a converted floating-point value. Native binding descriptors
describe preserved engine/game globals; they are not custom constant-buffer plans.

`Bool32` describes qualified original Meta Boolean controls and declared Boolean vectors retained by the offline original-source buffer reader. Each component occupies four bytes and must retain its original bits.
Zero is false. Any set bit is true for the measured conditional moves.
Preserve declared unread components too. Do not normalize values, convert them to floats, or pack them as one-byte Boolean values.
This representation supplies no runtime writer or general support for arbitrary Boolean buffers.

The legacy cubemap camera profile uses eight-byte program table entries, global keywords and exact
camera field layouts. It pairs `STEREO_CUBEMAP_RENDER_ON` vertex and fragment variants across
MONO and SPS independently of the optional `SOFTPARTICLES_ON` selector.
Its original MONO buffer is 160 bytes. Its original SPS buffer is 144 bytes and differs from the ordinary 144-byte camera layout.
The ordinary 128/144-byte profiles remain unchanged. Cubemap conversion uses distinct 160-byte target aliases:
`_ShaderConversion_LegacyUnityPerCameraCubemapMono_160` and `_ShaderConversion_LegacyUnityPerCameraCubemapSpi_160`.

The MONO alias retains the original signed `unity_HalfStereoSeparation.x` at byte 144.
The SPI alias supplies the exact source-equivalent left-eye value at byte 128 and right-eye value at byte 144.
The values use scene world units, with left negative and right positive. The y/z/w components remain undefined and unread.
Converted SPI instructions select the row with their eye index. Original programs and arithmetic remain preserved.

Every cubemap profile reports an unfulfilled `StereoCubemapCamera` requirement for the original producer, camera, matrices, draw conditions, and timing.
Do not substitute target eye distance, target `stereoSeparation`, zero values, or reconstructed cubemap geometry.
The runtime rejects execution of cubemap variants without their producer.
The Unity adapter may project a separately proven ordinary view when all
matching non-cubemap variants and their inputs are available. This leaves
the cubemap programs in the source archive and never enables cubemap capture.

The conditional Unity `2018.3.10f1` Vertex profile describes the original directional, point, and spot families through exact metadata and compiled reads.
Its count is the signed Int32 x component of `unity_VertexLightParams`, at byte 96 in the original mixed `$Globals` buffer.
The required range is `[-2147483648, 8]`. A future provider must reject larger counts before drawing, without clamping or replacing them.
Eight array entries do not establish the native count range. Negative and zero counts retain zero loop iterations.

`LegacyVertexLightingRangeProducer` remains unfulfilled. It requires the original light selection, order, count, and array values for each renderer/camera/pass/draw.
The separate directional, point, and spot aliases retain the original 768-byte lighting layout and only permit reported component reads.
Original SPS light arrays remain shared. No URP selection rule or per-eye lighting array replaces them.
The mixed `$Globals` buffer retains authored material values and overrides alongside the original count.

`LegacyVertexFrameProducer` also remains unfulfilled. Its distinct aliases describe the original 368-byte MONO and 96-byte SPS frame layouts.
The ambient field requires the exact original Float32 bits consumed by the shader, not a guessed color-space or intensity transform.
The profile supplies no substitute from `RenderSettings.ambientLight`, ambient probes, SH coefficients, URP ambient values, or constants.
The SPS frame contains no matrices or eye index. Separate stereo bindings retain the existing SPI eye and matrix conversion.
Both frame and lighting aliases have draw lifetime and must not replace host engine buffers.

Default admission and the existing experimental runtime paths reject these producer requirements and aliases.
The conditional main-Vertex plans preserve all 24 programs in the two measured passes.
The qualified VertexLM and ShadowCaster profiles below complete offline conversion of both Shaders, without supplying runtime services.

The exact `2018.3.10f1` VertexLM profile preserves two independent transforms of the original secondary UV coordinates.
`unity_Lightmap_ST` remains in the mixed native `$Globals` group at byte 32, with authored material fields and override resolution unchanged.
`unity_LightmapST` occupies byte 0 of the separate 32-byte `UnityLightmaps` group and feeds the original lightmap sample.
Only that whole group receives the draw-lifetime alias `_ShaderConversion_LegacyVertexLightmaps_32`. Bytes 16..31 remain unread.
Both transforms multiply UV by xy and add zw. They are not composed, and their offsets use UV coordinates rather than texels.

`LegacyVertexLightmapProducer` and `LegacyVertexLightmapTexture` remain unfulfilled.
They require the original renderer assignment, mesh UVs, batching state, texture view, sampler, and stored values for each draw.
The measured fragments consume sampled RGB directly. The converter adds no `unity_Lightmap_HDR`, decoding operation, gamma transform, or intensity correction.
Neither a matching resource name nor `Renderer.lightmapScaleOffset` establishes the original producer mapping for either transform.
Missing resources or assignments cannot be replaced with defaults or rebaked textures. These requirements keep runtime admission closed.

The exact `2018.3.10f1` ShadowCaster profile preserves the measured `SHADOWS_DEPTH` and `SHADOWS_CUBE` families, including MONO and original SPS variants.
Both D3D11 families use rasterized depth. Their fragments retain zero color and the authored cutout discard behavior, without added `SV_Depth` writes.
The cube family uses the depth-texture branch, not radial-distance color encoding.
Original normal-offset, clip-depth bias, and near-plane calculations remain shader instructions. No CPU calculation or URP bias substitutes for them.

`LegacyShadowCasterDraw` remains unfulfilled. Distinct draw-lifetime aliases require the exact original light-position, bias, and shadow-view matrix bits.
The MONO view-projection matrix stays at byte 272. The two SPS matrices relocate from bytes 384/448 to bytes 512/576.
These are original shadow-draw matrices, not viewer-camera matrices. The SPI eye and target layer must correspond to the original shadow destination.
Eye layers do not select cube faces or cascades. Attachments, viewport, culling, clipping, depth convention, pass state, and scheduling remain original responsibilities.
`PassRouting` does not fulfill those responsibilities. The converter provides no shadow map, native producer, target allocation, or rendering proof.

Both measured Shaders retain all 24 original programs and append 24 compatibility programs each.
That increment left both containing bundles partial because other Shaders remained unsupported.
The later particle and Standard increments complete the platform and avatar bundles offline.
Neither increment establishes whole-asset recovery in the game.

The separately qualified `2019.4.28f1` VertexLit family retains all 32 original programs across Vertex, VertexLM, and ShadowCaster.
It appends 32 compatibility variants, including the eight original object-instancing stage records. It does not identify Shaders by name.
Exact metadata, selectors, program reads, and source version select this bounded family. The separate Diffuse profile below extends the qualified instancing scope.
Its original lighting, ambient, lightmap, shadow, and pass-scheduling requirements remain unfulfilled.

The 2019 VertexLM fragments retain their original `unity_Lightmap_HDR.xy` coefficients in mixed `$Globals` at byte zero.
They retain the original `LOG`/`EXP` alpha-power decode and RGB multiplications. No coefficient, CPU decode, or replacement texture is supplied.
The 2018 direct-RGB profile remains unchanged. Distinct 2019 aliases prevent the two source contracts from sharing an assumed producer.

### Conditional original object instancing

`ProgramRetargetingPlan.ObjectInstancing` accepts an immutable `OriginalObjectInstancingPlan`. Older constructor overloads leave it null.
The descriptor covers a genuine scalar UInt32 `SV_InstanceID`, an original Int32 base, and two interleaved constant-buffer elements.
Each element contains two Float32 matrices with a 128-byte element stride. This is not a structured GPU resource.
The original object buffer reports 256 bytes, but the bytecode declares only fifteen rows. The final row remains unread.

MONO conversion preserves the original instance input and DXBC bytes. Paired SPI requires physical input `P = 2*V + E` at shader entry.
`V` is the original logical instance input, and `E` is the original source eye, zero or one.
Added instructions derive `V = P >> 1` and `E = P & 1`. Only the proved input use changes.
The original base addition, row shift, matrix reads, and remaining arithmetic stay intact. No synthetic mesh stream or conflicting input declaration is added.

The original base `B` must remain zero or one. For each nonempty source sequence `S..S+N-1`, widened arithmetic must establish `S+N-1 <= 1-B`.
`S` and `N` are unsigned shader-entry start and count values. Zero instances perform no reads.
Paired dispatch requires physical start `2*S`, count `2*N`, no overflow, and both original eyes for each logical instance.
The two-element declaration is a flexible-size minimum, not proof of the native count or actual buffer extent.
`ContainsDraw` checks only this numeric relation. It does not establish native first-instance semantics, ownership, eye correspondence, or delivery.

`OriginalObjectInstancingDraw` and `OriginalObjectInstancingBuffer` carry the typed `ShaderRuntimeRequirement.ObjectInstancing` descriptor.
Their private aliases require every original buffer bit, including unread rows, lanes, and padding. The ordinary padding-zero buffer contract does not apply.
Missing original inputs or larger draws require rejection. Do not clamp, truncate, split, reset offsets, or select a non-instanced substitute.
Default admission, owned multipass, and the MONO pilot reject these requirements. A generic native-global provider cannot fulfill them.
Native rendering and whole-asset recovery require separate verification.

### Conditional original native instance arrays

Measured `2018.1.6f1` and `2019.3.15f1` ForwardBase families preserve two interleaved 128-byte matrix elements and two 112-byte SH elements.
The matrix profiles distinguish the original fifteen-row prefix from the sixteen-row prefix that also reads the fourth normal-transform row.
Vertex SH9 and fragment SH L0/L1 reads retain their original seven-vector layout, unread lanes and all native producer bits.
Exact global and local selectors qualify every original vertex/fragment link; compiled lighting branches and all original variants remain present.

The measured `2019.4.28f1` Sprite family additionally retains two 32-byte native SpriteRenderer elements: Color.rgba at byte 0 and Flip.xy at byte 16.
Its original `Q << 1` Sprite addresses, `Q << 3` matrix addresses, absent flat instance carrier, PixelSnap and external-alpha selectors remain intact.
Noninstanced native Color/Flip and `_EnableExternalAlpha` groups keep their original sizes and offsets.
Similarly named material properties do not provide these engine-owned values or their override precedence.
The numeric draw domain above still applies. Typed native producer, alias, selector and lifetime requirements keep runtime admission closed, including with a generic provider.

### Conditional original 2018 MatCap instancing

The exact `2018.1.6f1` profile qualifies one original ForwardBase pass with eight programs.
Both vertex and fragment stages must retain complete MONO/SPS pairs, with and without object instancing.
Qualification uses original metadata, buffer layouts, selectors, material ownership, compiled reads, and every allowed instance-stage link.
Shader names and program hashes do not select this profile. No original variant or instance flag is removed.

The instanced vertices retain the original 16-byte base buffer and 256-byte matrix buffer.
The matrix buffer contains two interleaved 128-byte elements. Its final 16-byte row remains unread but must retain its original bits.
The existing conditional draw domain above still applies. The two-element minimum does not prove native capacity or that an original draw fits this domain.
The fragment carrier remains the logical instance input, not the physical stereo input or the base-adjusted array index.
Its original unused state remains unchanged. The converter preserves the authored MatCap texture, sampler, color, and emission fields.

`OriginalInstanceStageRequirement.SourceVersion` reports `2018.1.6f1` for this profile, with distinct `_ShaderConversion_OriginalInstance2018_1_` aliases.
Existing `2019.4.28f1` reports retain their source version, aliases, values, order, and defaults. No public report field or numeric type changes.
Original draw ranges, matrix values, buffer lifetime, material precedence, stage dispatch, and source-eye correspondence remain unfulfilled.
Default, MONO pilot, and owned multipass admission remain closed, including requests with a generic native-resource provider.

Native loading, rendering and whole-asset recovery require separate verification.

### Conditional original 2018 UI Detail

The exact `2018.1.6f1` profile requires sixteen original programs in one non-instanced pass.
Both stages must retain all MONO/SPS pairs, with every clipping and alpha-clipping selector.
Qualification uses metadata, buffer layouts, material ownership, compiled reads and matched stage interfaces, not Shader names or program hashes.
The converter preserves original position, color, UV0 and UV1 streams. It supplies no missing mesh data.

`LegacyUiDetailNativeGlobals` reports the original 176-byte mixed native/material group through `RuntimeNativeBufferPlan`.
`_DetailTex_TexelSize` requires the original signed values for the effective detail texture, including its orientation and unread components.
The original code multiplies UV1 by the supplied xy values before the detail texture transform. No reciprocal-size formula or producer is established.
`_TextureSampleAdd` requires the original four-component value added to the main texture sample before tinting. Zero is not a proved default.
Clipped variants require `_ClipRect` in the original input-position coordinates, not a rectangle reconstructed from the viewport.

`LegacyUiDetailDraw` keeps the original texture identities, renderer overrides, stencil, GUI z-test, blending, clipping, scheduling and lifetimes as unfulfilled requirements.
The converter preserves both color multiplications, detail blending, alpha discard and every original selector.
These requirements also retain all native-buffer bits, including unread components and padding.
Default, MONO pilot and owned multipass admission remain closed, including requests with a generic native-resource provider.
No font reconstruction, native-value producer or replacement resource is supplied.

Complete offline conversion still requires native loading and rendering checks.

### Conditional original packed capture

The proved legacy packed capture profiles preserve one unnamed capture followed by a non-instanced executable pass.
Both vertex and fragment stages must retain their original MONO/SPS pair.
Where local keyword arrays are present, this non-glow profile requires empty lists.
The two-matrix `UnityPerDraw` layout can be 160 or 176 bytes, independent of keyword serialization. Both layouts keep the same matrix offsets and compiled read constraints. The original padding is retained.
Only the 2018 profile supports the glow variant, which requires all four MONO/SPS and `_GLOW` combinations in each stage, for eight original program records.
Missing or duplicate combinations reject the complete Shader. Identical vertex bytecode does not permit removing a record.
Qualification uses serialized layouts, selectors, material ownership and compiled interfaces, not Shader names or program hashes.

`OriginalPerObjectPackedCapture` requires the original screen capture for each object, at its original pass position.
The input remains a packed `Texture2D`, which stores both eye regions in one texture. Rendering output remains SPI.
The converter preserves all ten capture samples, displacement arithmetic and four `_GrabTexture_TexelSize` components.
It does not assume half-width regions, horizontal packing, eye order or identity scale and offset.
A texture array, opaque-scene copy or once-per-frame capture is not an equivalent replacement.
The Unity adapter can explicitly grade a compatible opaque-scene copy as degraded. The conversion report retains the original per-object requirement.

`_ShaderConversion_OriginalCaptureStereo_1056` is a private, draw-lifetime buffer binding described by `RuntimeBufferPlan`.
It requires exact original scale/offset, inverse-view matrix, view-projection matrix and camera-position words at the reported offsets.
`OriginalPackedCaptureSourceRetention` also requires the complete original 1088-byte `UnityStereoGlobals` group, including unread values and padding.
Only unlisted padding in the new 1056-byte buffer is zeroed. The original group remains intact.
This private binding must not overwrite host `UnityStereoViewBuffer` or global `UnityStereoGlobals` values.

`OriginalPackedCaptureNativeGlobals` retains the original 176-byte mixed native/material group and its property precedence.
`OriginalPackedCaptureBrdfResource` requires the original non-material lookup texture, sampler and lifetime. Its binding name does not prove resource identity.
`OriginalPackedCaptureDraw` keeps original streams, pass state, ordering and native inputs as separate obligations.
No capture scheduler, buffer producer or resource replacement is supplied. Default, MONO pilot and owned multipass admission remain closed.

The exact `2018.1.6f1` and `2019.3.15f1` named-capture cohort preserves one initial named capture and every following executable pass, with no additional capture or UsePass record.
The earlier unnamed-capture shape remains unchanged. `OriginalNamedCaptureDraw` retains original name, ordering, targets, pass states and scheduling as unfulfilled obligations.
The captured input remains the original packed Texture2D at its exact binding and sampler, with all four original texel-size words retained.
Its private `_ShaderConversion_OriginalNamedCaptureStereo_1056` alias relocates the declared view, inverse-view, VP and projection fields while preserving the original eye scale/offset at byte zero.
It never substitutes identity packing, changes the capture into a texture array, or reconstructs original projection values.
The complete original 1088-byte group, unread values and padding remain required. Capture and draw producers are not supplied.

The audit preserves 15,240 non-Shader payloads, 124 prior converted Shader payloads and reports, and all 51 original capture passes.
These results do not establish native loading, capture delivery, both-eye rendering or whole-asset recovery.

`OriginalPackedCaptureGlow` retains the authored keyword selection, `_GlowTex` material texture, sampler, UVs and RGB/alpha calculations.
The enabled fragment uses the sampled green component for target alpha. The disabled variant keeps its original alpha calculation and sampler layout.
The requirement supplies no glow value, replacement texture, native producer or runtime admission.
The existing four-program profile retains identical output and reports.

These eight completions are offline only. They do not establish original resource delivery or whole-asset recovery.

The release-sibling extension qualifies the measured eight-program owners from exact `2018.1.0f2` and `2018.1.9f2` through their complete two-pass shape, material declarations, MONO/SPS glow selectors, native layouts, resources and compiled stage links.
Each retains its original capture and all eight programs, then appends eight compatibility programs. The native draw, camera, capture and BRDF requirements retain the actual source version; matching compiled layouts do not establish matching producers.
Other capture layouts remain outside this contract.

### Conditional original 2019.3 bloom fog

The exact `2019.3.15f1` profile preserves the complete ForwardBase and ShadowCaster passes, including all original keyword combinations.
Qualification uses material ownership, buffer layouts, resource bindings, stage interfaces and compiled instructions. Shader names and payload hashes do not select this profile.

Beat Saber supplies `_BloomPrePassTexture`. This profile preserves that game-supplied input rather than creating bloom or replacing the texture.
The input remains a `Texture2D` at its original resource and sampler slots. Its name does not establish compatibility with the target game.
The native resource requirement retains its producer, contents, format, extent, orientation, eye correspondence, timing and lifetime.

The live bloom coordinate uses `TEXCOORD9`, with the original signed eye offset and `_CustomFogTextureToScreenRatio` calculation.
The separate packed `TEXCOORD8` coordinate is unused by the fragment. The converter proves this separation before changing its stereo scale and offset reads.
It does not infer the live coordinate from Unity stereo packing or texture dimensions.
The complete 1440-byte mixed native/material group must retain its original words and property precedence, including unread padding.

The original texture sample, fog calculations, RGB blend, discard and zero output alpha remain intact.
Native input delivery and target-game compatibility remain unfulfilled. No replacement texture, native producer, scheduler or runtime admission is supplied.
This offline result does not establish native rendering or whole-asset recovery.

The separate `2019.3.15f1` single-ForwardBase profile retains all 20 authored programs and their complete MONO/SPS and local height-fog/flicker selector cohort. It does not create a ShadowCaster pass. Its exact typed native/material group is 1120 bytes; native ratio and eye-offset values at bytes1104/1112 produce the live `TEXCOORD9` sample coordinate. Every matching vertex/fragment link and the compiled suffix must prove that changed Unity stereo packing affects only unused `TEXCOORD8`.

The single-pass profile also retains the original AudioTexture extent query and four integer loads, all native height-fog and user-color values, material fields and pass states. These inputs remain unfulfilled source-provider obligations, with no guessed fog values, host color aliases or texture replacement. The earlier two-pass layout and its ShadowCaster contract keep their existing guards.

The ordinary typed static MONO route also preserves known unexposed native fog, height-fog, light-array and user-colour fields at their metadata-derived locations. It records explicit `StaticMonoOriginalGameValue` obligations and typed original bloom/audio Texture2D requirements. Type/shape, envelope, selector and original-code checks still apply. This is preservation, not a value provider: unknown semantics remain unsupported, malformed metadata stays fatal, and missing runtime inputs cannot become zero or a default texture. The existing whole-field unobservability proof still applies first where valid; actively sampled fog coordinates do not become unused. The explicit Unity preview can retain ordinary declared mod globals through Unity's existing named values when ownership and exact typed metadata qualify; an identified writer is not required. This does not supply an absent external texture or change strict conversion defaults.

`D3D11ProgramRetargeter.ValidateLegacyBloomFogCoordinates` proves the original straight-line projected-UV expression from caller-supplied typed buffer locations, including its exact DP2 and negated scalar correction. `ValidateLegacyBloomFogSample` proves the linked Float32 varying.xy is used unchanged by every original ordinary Texture2D SAMPLE with the metadata sampler. Neither API rewrites instructions or establishes runtime camera, values, precedence or resource lifetime. The optional Unity current-bloom profile and its host-provider contract are documented in the [adapter guide](../ShaderConversion.Unity/README.md).

### Conditional original Diffuse lighting and instance forwarding

The exact `2019.4.28f1` Diffuse family preserves all 236 original programs and appends 236 compatibility programs.
It covers the measured ForwardBase, ForwardAdd, PrePassBase, PrePassFinal, and Deferred records, with their original MONO/SPS pairs.
Metadata, keywords, buffer layouts, resource bindings, and compiled reads qualify these records. Shader names, object IDs, and hashes do not select production behavior.
All 118 MONO DXBC outputs remain byte-exact. The original local dependency must also convert completely under the closure policy below.

`LegacyDiffuseLightingProducer` requires the original light, ambient, probe, lightmap, shadow-fade, and pass inputs.
`LegacyDiffuseNativeGlobals` retains mixed material/native ownership in the original `$Globals` layouts. Neither requirement supplies reconstructed values or replacement URP lighting.
`LegacyDiffuseLightResource` preserves the original cookie and radial-attenuation resources, coordinates, sampled channels, views, and samplers.
`LegacyDiffuseLightmapResource` retains the original lightmap, renderer assignment, transform, HDR coefficients, and compiled alpha-power decode.
`LegacyDiffuseScreenShadowResource` requires computed screen attenuation, not a depth map.
`LegacyDiffusePrepassResource` requires the original lighting accumulation buffer, its geometry inputs, attachments, encoding, and schedule.
Non-HDR prepass consumers retain negative `LOG2` decoding. HDR consumers retain direct RGB. Neither path adds CPU decoding or clamping.
SPI screen resources require separate original-eye slices. A matching dimension, host resource, or generic provider does not establish equivalence.

`ProgramRetargetingPlan.InstanceStage` accepts an immutable `OriginalInstanceStagePlan`. Older constructor overloads leave it null.
This is separate from the earlier ShadowCaster-only `ObjectInstancing` contract. The genuine OriginalSpi route rejects the new descriptor.
The plan describes original matrix arrays, spherical-harmonic ambient arrays, or lightmap-transform arrays, each with two elements.
Matrix elements retain their 128-byte stride and exact twelve- or fifteen-row declared prefix.
Ambient elements retain their 112-byte stride and fourteen declared rows. Lightmap-transform elements retain their sixteen-byte stride and two rows.
Every original buffer bit must survive, including unread lanes, rows, and padding. These are not ordinary padding-zero buffer plans.

The same bounded draw relation above applies: `P = 2*V + E`, unchanged `B` in `{0,1}`, and widened `S+N-1 <= 1-B` for nonempty draws.
The vertex rewrite recovers logical `V` and eye `E`. Both proved vertex input uses receive `V`.
The original flat UInt32 fragment carrier forwards `V`, never `P` or `V+B`. Fragments do not divide it by two.
The original base addition and index arithmetic remain intact. Matrix, ambient, and lightmap indices retain separate component-level lifetime proofs through acyclic branches.
Unknown writes, incompatible branch joins, wrong strides, and unsupported control flow reject conversion.

Whole-owner conversion proves every compatible producer/consumer link across the original pass, mode, tier, and keyword selections.
The measured family has 58 instanced vertices and fifty instanced fragments. Eight fragments read the carrier, and 42 leave it unused.
Missing producers or consumers reject the whole Shader as unsupported. Partial mode preserves that Shader unchanged, without appends or conversion credit.
Known metadata/envelope inconsistencies remain fatal before link qualification. An unused carrier does not excuse a missing stage link.

`ShaderRuntimeRequirement.InstanceStage` records each original program, its opposite-stage links, and its draw and buffer obligations.
The six new kinds cover draw delivery, stage linkage, the base buffer, object matrices, ambient/baked occlusion, and lightmap transforms.
`unity_SHCArray.w` contains original per-instance baked occlusion. Preserve its bits and compiled calculations without zeroing it or applying CPU occlusion again.
Preserve original renderer lightmap indices, UVs, and batching transforms together. Do not reconstruct or double-apply atlas transforms.
Default admission, owned multipass, and the MONO pilot reject these requirements, even with generic provider approval.

### Conditional original particle lighting and dependencies

The exact `2018.3.10f1` particle and cutout profiles preserve their original directional-light, ambient, occlusion, shadow, and material calculations.
They qualify metadata, keywords, layouts, resources, and compiled reads. Shader names and object IDs do not select these profiles.
`LegacyParticleLightingProducer` requires the original per-draw lighting values, including the original spherical-harmonic ambient coefficients.
The converter assigns private binding names to whole engine buffers. Mixed `$Globals` retains original native resolution and authored material overrides.
It supplies no replacement light, reconstructed ambient value, or guessed default.

`LegacyParticleLightingTexture` requires the original `unity_NHxRoughness` lookup, its contents, resource view, and sampler.
`LegacyParticleScreenShadow` requires the original screen-shadow attenuation, projection, sampling, fade values, and draw timing.
The SPI variant samples separate eye slices in a Texture2DArray. A depth array or approximate texture copy does not fulfill this requirement.
The 112-byte texture-alpha ShadowCaster profile reads the authored `_Cutoff` without requiring an unused `_Color` property.
The existing 80-byte color-multiplied cutout profile remains unchanged.

The additional measured `2019.3.1f1`, `2019.3.2f1` and `2019.3.15f1` dithered ShadowCaster families retain their complete depth/cube, MONO/SPS and local-selector cohorts.
Their 192-byte or 208-byte material/native groups preserve the original packing, normal-offset calculation, vertex streams, sampling and discard operations.
Only the declared SPS VP matrices acquire stereo aliases. Original shadow, dither-resource and draw producers remain required.
The separate receiver layout retains the original strength, fade, shadow-data and four-world-to-shadow groups; it does not qualify an absent shadow-map resource.

The separate authored-coverage dither profiles retain the original ordinary Float4 Texture3D mask and its exact sampler, sample/discard instructions and vertex UV producer.
The animated `2019.3.15f1` family keeps its authored line/noise texture and native time; the scalar `_AlphaGlow` family supports the measured `2019.3.1f1` and `2019.3.15f1` sources.
The converter supplies no dither texture, alpha reconstruction or draw producer.
The retained-camera role proof accepts the measured `OriginalAuthoredShadowDitherTexture` caster obligation without a bound native texture plan. Its authored mask statement remains an unfulfilled held requirement, so the private camera projection still withholds runtime admission and the complete caster.

A local dependency closure contains a Shader and every Shader reachable through its original references.
The bundle converter supports a bounded closure within one serialized member, only for exact `2018.1.6f1`, `2018.3.10f1`, `2019.3.15f1`, and `2019.4.28f1`.
Every reference must identify an original local class48 object through fileID zero. Parsed dependency links must be empty.
The converter preserves reference order, repeated references, signed path IDs, fallback labels, and object identities.
Repeated reachability is valid. Cycles and unsupported descendants prevent conversion of their owner.
Missing local objects, invalid references, and wrong object classes are malformed data, not partial-conversion exceptions.
Pending depth and each root list are limited to 4,096. Exceeding these limits prevents archive output.

The converter prepares private Shader copies before it accepts an owner. Each owner and reachable Shader must genuinely convert its complete target program set.
An unsupported owner remains byte-exact in partial mode. Independently converted descendants can still receive reports.
Standalone conversion rules retain their dependency rejection. External archives, host built-ins, and Shader-name lookup do not supply missing identities.

The separate `OriginalRequiredShaderGraphConverter.ConvertUnadmitted` entry can convert available stored programs while retaining an unresolved named fallback:

```csharp
var graph = OriginalRequiredShaderGraphConverter.ConvertUnadmitted(request,
    new OriginalDependencyConversionOptions
    {
        PreserveFontsExcluded = true,
        PreserveUnresolvedNamedFallbacks = true
    });
```

For independent owners in this graph API, a narrow legacy conversion with no typed stage or runtime metadata also attempts the existing complete structural conversion on a fresh source copy. A successful typed result preserves the original programs and selectors while exposing their complete associations to the existing readers. Unsupported structural input keeps the already prepared narrow output; malformed data and other failures still reject. Standalone conversion keeps its existing route and output.

`PreserveUnresolvedNamedFallbacks` defaults to false. This graph-only option applies to rootless owners with a nonempty original fallback name. Parsed dependency declarations additionally require the explicit policy described below.
All selected stored programs must still convert; malformed data, missing referenced objects, cycles, unsupported programs, and preservation failures still reject atomically.
The original literal fallback name and `m_DisableNoSubshadersMessage` flag remain unchanged. A literal `False` is not treated as `Fallback Off`.
`HasUnresolvedNamedFallbacks` identifies emitted graphs with this condition. Each affected owner reports `UnadmittedOriginalNamedFallback` with `OriginalNamedFallback`: its exact name, warning flag and original whole-owner payload hash.
`SelectedClosureComplete` covers the supplied serialized program closure; it does not mean the absent named fallback was recovered.
Original fallback selection and inherited shadow/depth passes remain mandatory unfulfilled runtime requirements. Default and mapped-preview admission reject them, including with a generic native provider.
Without a replacement opt-in, no stock URP shader or appearance equivalence is inferred.

To select the separate URP 17.3 approximation pack, use `UseStockUrpFallbackApproximations = true` instead of `PreserveUnresolvedNamedFallbacks`.
`Toon/Basic` selects an opaque base-color approximation with main-light, ambient and optional fog terms plus ShadowCaster and DepthOnly; `Transparent` selects straight-alpha unlit without shadow/depth backups; `Hidden/Shader Graph/FallbackError` selects a magenta diagnostic.
The color backups sample common `_MainTex`/`_Color` inputs. Other custom texture, tint, glow, distortion and reflection properties are not inferred or reproduced.
These replacements may change appearance when a fallback is used. Original main programs, properties, passes, fallback declarations and material payloads remain unchanged.
The pack is a separate compiled shader deliverable, not embedded in the managed converter package. Its sources are in `ShaderConversion.Unity/FallbackShaders`.
`HasStockUrpFallbackApproximations` identifies graphs selecting it. `UnadmittedStockUrpNamedFallback` carries an `OriginalNamedFallback.Approximation` contract with the replacement name, kind, common property inputs and supplied pass types.
The consumer must load the compiled pack and establish the actual native Shader association before fallback selection or inherited-pass scheduling. A matching name or report alone does not implement linkage.
The converter does not load the pack, mutate main effects or grant runtime admission; the current adapter still rejects the unfulfilled replacement requirement.
Unknown/custom labels, including literal `False` and the missing fire fallback, remain explicit unresolved requirements while their stored main programs convert.

`OriginalShaderDependencyClosure` remains an unfulfilled runtime requirement. Its `DependencyClosure` descriptor records the original archive hash, serialized member, source version, owner, and ordered roots.
`SourceSha256` identifies the supplied input archive, not the output archive. `OwnerPathId` and each root's `PathId` preserve signed original IDs.
These immutable records prove offline identities only. They do not map fallback labels to roots or prove native ownership, selection, loading, or execution.
Default admission, owned multipass, and the MONO pilot reject the new requirements, even when a generic native-global provider approves.

The separate original-dependency graph converter can retain parsed dependency declarations for a qualified original `2018.1.6f1` closure.
Each original root must independently identify an existing class48 object through the complete explicit dependency package, and every reachable owner must convert its complete program set.
The unchanged ordered label pairs remain independent of the unchanged ordered PPtrs; names and declaration order never associate a label with an object.
Nonempty labels are required, and declaration lists are limited to 4,096 entries. Standalone parsed-dependency conversion remains unsupported. External roots require the unchanged explicit binding and target-lineage checks.
`UnadmittedOriginalParsedShaderDependencies` carries `ParsedDependencies`: the original archive/member/version/owner/payload identity, ordered roots, and ordered declarations.
Native label association, dependency ownership, selection and execution remain unfulfilled. The descriptor never permits runtime admission, including mapped preview or generic native providers.

`PreserveUnresolvedParsedDependencies = true` additionally permits rootless opaque declaration preservation in recognized nonplayer Shader storage. The complete embedded serialization shape is checked independently of the Editor version.
Every stored owner program still has to convert; labels, warning flags and fallback declarations stay unchanged. Empty labels or more than 4,096 declarations reject.
The descriptor's `Roots` list is empty in this case. This does not turn labels such as `LightMode`/`ForwardBase` into pass tags or associate them with any missing Shader.
A nonempty fallback still requires one of the named-fallback policies above. All three new policies default to false and apply only to the unadmitted graph entry.

Within a qualified `2018.3.10f1` closure, the converter can preserve the exact baked, programless Meta record without appending a program.
This requires the sole original D3D11 backend, no programs in all five stages, and the qualified original mask, name, tags, and selectors.
Other converted passes must cover every original program. An empty pass or empty Shader receives no conversion credit.
`PreservedProgramlessMetaPass` requires native scheduling to leave that record non-executable. Its original lightmapping role does not establish why its programs are absent.
The converter neither implements baking nor fabricates or removes a pass.

The original graph converter also supports the measured `2018.1.6f1` combination of an empty regular pass and input-free SM4 programs that write a literal zero float4 and return.
Every stored VS/PS selector must have a matching MONO/SPS partner, no native parameters or resources, and a validated original stage link. The entire no-program pass stays unchanged, including its state, mask and place in the subshader list; it receives no appended executable.
The four stored programs receive compatibility MONO/SPI variants through the existing core conversion. This rule depends on metadata and instructions, not a shader name or payload hash.
`UnadmittedOriginalEmptyPass` carries `OriginalEmptyPass`: the unchanged program mask and normalized metadata hash. Original support, subshader selection and execution remain unfulfilled; absence of programs is not treated as discard, fixed-function behavior, a no-op or permission to skip the pass. Default runtime admission remains closed.

Native services and whole-asset behavior require separate verification.

### Conditional original 2019.3 forward lighting

The exact `2019.3.15f1` profile supports the measured gradient and single-displacement two-pass ForwardBase/ForwardAdd families.
It qualifies original stage metadata, selectors, complete buffer layouts, material ownership, resource bindings, and compiled reads.
Shader names and program hashes do not select this profile. Every original program remains intact, and both passes receive appended compatibility programs.

Preparation selects one layout for all stages. The fixed profile requires matching properties, a matching compiled ForwardAdd texture count and compatible local selectors.
A different texture footprint or local feature set uses the general structural checks for the whole shader. These checks still validate the compiled resource bindings and record lighting, scheduling and instance obligations.
A matching texture count alone never authorizes a draw.

The authored `_GRADIENT_ON` variants require the original Float32 `_Gradient` toggle.
Their additive fragments retain `_GradientSpeed`, `_GradientRotate` and `_GradientSize` at the original offsets and all six authored texture/sampler bindings, including `_GradientTexture`.

`LegacyForwardLightingProducer` requires the original spherical-harmonic ambient coefficients and four-light assignment.
The three 768-byte lighting forms contain ambient coefficients, four vertex lights, or both.
Private aliases retain all original words, including unread components, eight declared light-color entries, and padding.
Read masks describe consumed components separately. They do not permit changes to unread values or replacement of the original calculations.

`LegacyForwardNativeGlobals` retains the complete mixed 416-byte vertex group.
It contains the native `unity_WorldToLight` matrix at byte 64 and the authored `_texcoord_ST` transform at byte 400.
The consumer must preserve original matrix bits, material defaults, renderer overrides, and buffer lifetime.
The converter does not replace this mixed group with a lighting buffer. The six sampled textures remain authored material resources, not inferred native cookies.
The single-displacement family instead preserves a 224-byte base group and 208/272-byte additive groups.
Its base pass samples the two authored displacement/albedo textures; the additive fragment reads `_Glow` without textures.
Its directional additive vertex has no globals group. Other additive vertices retain `unity_WorldToLight` at byte 64.

Original light selection, ambient values, additive draw order, attachments, blend/depth state, timing, and source-eye correspondence remain unfulfilled requirements.
Default, MONO pilot, and owned multipass admission remain closed, including requests with a generic native-resource provider.
This profile supplies no native values or rendering service. It retains the 1,024-input, 2,048-output, and 64 MiB decoded-byte limits.
Known metadata/model mismatches in this exact version return `InvalidBundle` without strict or partial output, before unsupported-feature rejection.

After the complete lighting profiles, a layout fallback accepts sparse `UnityLighting` declarations from exact `2018.1.6f1`, `2019.3.1f1`, `2019.3.2f1`, `2019.3.14f1` and `2019.3.15f1` sources.
Each declared field must match its versioned 768-byte `UnityShaderVariables.cginc` layout: known semantic, exact offset, Float32 vector4, and the original eight-element size for light arrays, with no matrix or structured fields.
Distinct aliases preserve each sparse declaration and its readable rows; existing instruction, keyword, resource and material-ownership validation remains required.
`LegacyLightingLayoutProducer` requires the complete original draw group, including undeclared words and unread lanes, and the original light, probe, occlusion and source-camera assignment.
The fallback supplies no values or runtime service and admits no other source version. Existing complete profiles retain priority and their reports.

A private camera pass may instead use the URP main light when a single ForwardBase
pass reads only the fragment direction vector from this bank. The structural
proof checks the complete paired program family, including authored 2D and
cubemap dimensions and sampler slots. The original draw requirement stays on
the report. See the [runtime guide](../ShaderConversion.Unity/README.md#prepared-compatibility-groups)
for the additional checks on the retained stock path.

After the complete shadow profiles, a layout fallback accepts the measured sparse `UnityShadows` bias declaration from exact `2019.3.15f1` sources.
The group must retain its 416-byte layout with only Float32 vector4 `unity_LightShadowBias` at byte 80 and no arrays, matrices or structured fields. Only its source-defined x/y/z lanes may be read.
`LegacyShadowLayoutProducer` requires the complete original group, including undeclared words, and the original light, shadow-view, face/slice, source-eye, destination and draw assignment.
Existing instruction, keyword, resource and material-ownership validation remains required. The fallback supplies no values or shadow service, preserves complete-profile priority, and admits no other source version.

The separate shadow receiver layout retains the exact `2019.3.15f1` 416-byte group with `_LightShadowData` at byte 384 and `unity_ShadowFadeCenterAndType` at byte 400.
Depth receivers also retain all four original `unity_WorldToShadow` matrices at byte 128; their measured programs read only the first matrix.
The original strength, fade, distance and shadow-comparison arithmetic remains unchanged. `LegacyShadowReceiverLayoutProducer` requires every original group word and the original draw assignment; resource production remains a separate requirement.
This receiver contract does not substitute the bias-only shadow caster layout or supply a host shadow model.

Native loading, both-eye rendering and whole-asset recovery require separate verification.

The additional exact `2019.3.1f1` and `2019.3.15f1` ForwardAdd matrix profile retains the measured native Float32 `unity_WorldToLight` 4x4 declaration in its original mixed `$Globals` group.
Thirteen measured size/offset pairs qualify only with their original static vertex model, selectors, pass flags and authored texture transform. Matrix masks cover all four rows while retaining native/material ownership, original slots, unread words and override precedence.
`OriginalForwardAddWorldToLight` requires the original selected-light matrix and draw association; no host light matrix or replacement buffer is supplied.

The additional authored ForwardAdd profile qualifies exact version/model/requirement/packing/selector tuples across the measured `2019.3.1f1`, `2019.3.2f1` and `2019.3.15f1` layouts.
Mixed groups preserve each authored scalar or texture transform beside the original native matrix; the SM5 240-byte layout retains the matrix at byte 64 with no declared material fields.
Original group words, matrix coefficients, ownership and native override precedence remain intact. `OriginalAuthoredForwardAddWorldToLight` reports the unfulfilled selected-light matrix and draw association without providing a replacement buffer.

The original external `_AudioTexture` profile retains its ordinary Float4 Texture2D resource and exact direct `LD` instructions, including their original sample-free integer coordinates and mip component.
Only measured source tuples qualify. Conversion supplies no audio resource, producer, fallback texture, content, sampler or timing; `OriginalAudioTextureResource` requires the original binding and updates.
The separate external glow layout retains the native Float32 `_Glow` word at byte 100 of its unchanged 256-byte group and the original `COLOR0.w` multiplication.
Its distinct authored `_GlowInput` at byte 104 remains a material value. `OriginalAuthoredGlowValue` requires the exact original external value and update producer; it does not infer an intensity from the authored input.

The exact `2019.3.15f1` external UV-offset family retains the Float32 `_OffsetMesswiththi` word at byte 36 of the original 176-byte `Props` group, alongside all 22 material members.
Qualification requires the complete ForwardBase selector, layout, resource and stage-link cohort and the original MAD into texture coordinates. Pixel instructions, authored fields and source group ownership remain unchanged; no buffer alias, replacement value or default is supplied.
`OriginalAuthoredPropsValue` requires the original assignment, precedence, updates and lifetime.

### Original authored surface lighting

The separate exact `2019.3.15f1` authored-surface profile qualifies the measured Rain, pulse-emission and particle-emission material layouts.
Rain retains its original ForwardBase, ForwardAdd and Deferred calculations, native named capture, lighting/probe resources, and screen/depth/cube shadow variants. Its `postpr` and `lightr` fields remain original Int32 words.
Mixed material/native groups retain original field offsets, matrix storage and override resolution; private shadow aliases retain the complete original group. Screen attenuation becomes an eye array only for the added SPI variant, while depth/cube resources keep their original comparison sampling.
`LegacyAuthoredSurfaceDraw` and its native resource, material, pass-selection and instancing-capability requirements remain unfulfilled. No lighting, capture, shadow or native draw producer is supplied.

The separate exact `2019.3.15f1` procedural-particle profile preserves the complete original 64-program static/procedural MONO/SPS family and appends 64 compatibility programs.
For procedural SPI vertices, the genuine incoming instance ID supplies the eye bit and the logical particle index; the original base-instance addition and all 56-byte structured-particle loads remain intact.
The original transform, packed color and animation fields retain their compiled types, offsets and arithmetic. The shader conversion supplies no particle buffer, base-instance value, capture or native draw producer.

The measured `2019.3.2f1` and `2019.3.15f1` MONO procedural capture family instead preserves its complete 32-program source and appends 32 compatibility programs.
Its ForwardBase vertices receive stereo VP addressing; ShadowCaster compatibility programs retain the original light-space computation and MONO target. Fragment programs remain byte-exact.
The original structured-particle addressing, named capture, dither, shadow variants, pass states and dependencies remain required.

The existing complete 64-program particle family also supports the measured `2019.3.1f1`, `2019.3.2f1` and `2019.3.14f1` siblings with the same source programs, layouts and selectors.
The route appends 64 compatibility programs per qualified owner and retains the original capture, structured addressing, pass states and native inputs.
The extra color-add/subtract and 32-program families remain outside this rule.

### Conditional original Standard lighting

The exact `2018.3.10f1` Standard profiles cover the measured SM4 vertex and fragment stages at hardware tier three.
They qualify original ForwardBase, ForwardAdd, and Deferred variants through keywords, complete buffer layouts, material ownership, resource bindings, and compiled reads.
Shader names, object IDs, and program hashes do not select production behavior. Similar fields do not qualify other source versions.
The existing ShadowCaster and empty Meta policies remain unchanged.

`LegacyStandardLightingProducer` requires original selected-light, four-vertex-light, ambient, probe, and occlusion values.
The converter assigns private binding names to the qualified 768-byte lighting and 416-byte shadow groups.
Read masks exclude unread light-color entries, padding, and matrix rows. Original calculations remain shader instructions.
The converter supplies no reconstructed light position, attenuation coefficient, ambient value, or shadow matrix.

`LegacyStandardNativeGlobals` describes mixed material and native fields in the original 176-, 240-, or 320-byte `$Globals` layouts.
These fields include `_LightColor0`, `unity_WorldToLight`, and `_ShadowMapTexture_TexelSize` where the original variant declares them.
The consumer must preserve original bits and material/renderer override resolution without replacing the mixed buffer.
The converter neither rebuilds a light transform nor infers shadow-filter coefficients from a substitute texture.

`LegacyStandardLightResource` requires the original directional, point, or spot cookie and radial-attenuation resources.
`LegacyStandardBrdfResource` requires the original `unity_NHxRoughness` lookup. Ordinary texture samples retain their original channels, coordinates, mip behavior, and samplers.
`LegacyStandardShadowResource` distinguishes screen attenuation from spot-depth and point-cube depth comparisons.
Point and spot variants retain their original comparison samplers, projection, depth convention, and hard or soft filtering.
The SPI screen variant requires separate original-eye attenuation slices. Its `NativeTexture.TextureDimension` still records the original source dimension.

These five requirements remain unfulfilled. A generic native provider does not satisfy them, and all runtime admission routes remain closed.
Original pass selection, attachments, lighting, resources, GI, lightmaps, shadows, and both-eye behavior still need native proof.
No public report field or earlier default changes in this increment.

The bounded Standard layout retains 144 distinct original programs and 172 original stage records, then appends 172 compatibility programs.
Both empty Meta records remain byte-exact and receive no conversion credit.
Complete offline conversion still requires in-game verification.

### Original 2018.1 Standard and executable Meta

The exact `2018.1.6f1` profiles cover the measured complete Standard family and its two local VertexLit dependency forms.
Qualification uses original metadata, selectors, resource layouts, and compiled reads. Shader names and program hashes do not grant support.
The Standard family retains 144 original programs and all 176 ordered stage records across nine passes, then appends 176 compatibility programs.
Those passes include ForwardBase, ForwardAdd, ShadowCaster, Deferred, and executable Meta. Original MONO and SPS variants remain intact.

Version-specific layouts include the 160-byte ShadowCaster object group and the Standard vertices that do not declare or read `unity_WorldToLight`.
The 64-byte VertexLM material group contains only one native lightmap transform. The converter does not invent a second transform.
Existing `2018.3.10f1` and `2019.4.28f1` contracts retain their layouts and behavior.

All eight original Meta stage records remain executable. The programless `2018.3.10f1` exception does not apply to them.
Their 48-byte `UnityMetaPass` group declares a `Bool32` vertex control at byte zero or a fragment control at byte 16.
The original x/y conditional moves remain byte-exact. All four declared control words remain required, including unread z/w words.
Vertex controls select original secondary or tertiary UVs and their original lightmap transforms. No missing mesh stream is fabricated.
Fragment controls retain the original albedo boost/clamp and emission selection. The converter neither precomputes those results nor supplies baking defaults.

`LegacyMetaPassProducer` and `LegacyMetaNativeGlobals` remain unfulfilled.
They require original control words, boost/clamp values, mesh and atlas assignments, projection matrices, target attachments, pass selection, and draw timing.
The mixed material/native group retains material defaults and renderer overrides. Custom aliases must not replace host engine buffers.
The structural camera proof can select a separate ForwardBase pass when the report identifies the exact Meta pass by subshader and pass index, including a shader without a fallback. This selection neither executes the Meta pass nor supplies its baking inputs.

Invaders converts all seven Shaders in strict and partial modes, preserving 104 non-Shader objects byte-for-byte.
The 246-bundle family check adds complete Standard/local dependency support to two bundles. Only Invaders becomes complete offline.
The other local bundle retains four unsupported Shaders. The 244 external cases retain their original archives and dependency rejection.
No external identity is inferred from the local dependencies, and no fallback label is mapped to a host Shader.
Native loading and in-game recovery require separate verification.

The collection extension qualifies measured Standard ForwardBase, ForwardAdd and Deferred families from exact `2018.1.6f1`, `2019.3.1f1`, `2019.3.2f1`, `2019.3.5f1`, `2019.3.14f1` and `2019.3.15f1` sources through original selectors, complete native layouts, resources and compiled reads.
Related executable Meta and ShadowCaster families retain their original computations and producer obligations. Each added release has a pinned transitive Standard source closure and measured compiled layouts; version similarity does not qualify other builds.

The measured non-fog MONO Standard family from exact `2019.3.2f1`, `2019.3.15f1` and `2019.4.40f1` retains 72 original programs and 86 records across both subshaders and seven passes.
It appends 78 viewer SPI programs and eight compatibility MONO shadow programs; original shadow arithmetic and light projections remain byte-identical.
Viewer VP and camera position move to the corresponding per-eye fields. Shadow-fade fragments also use the original per-eye view-z; fragments without those fields gain neither camera nor frame bindings.
The measured `2019.4.40f1` occurrence shares that source layout, selector closure and 158-program output; version similarity alone still does not qualify another build.
Original native value delivery, screen-attenuation content and pass scheduling remain unfulfilled requirements.

The separate exact `2019.3.2f1` linear-fog extension qualifies the measured 132-program, 156-record Standard owner.
It preserves the original near/far projection inputs, fog color/factor fields and fog arithmetic while adding 148 viewer SPI and eight unchanged MONO shadow programs. Projection-only fragments acquire no camera-position fields.
The separate exact `2019.3.2f1` emission extension qualifies the measured 98-program, 118-record MONO Standard owner.
It preserves all original programs, properties, shared indices and `_EMISSION` selector ordering, then adds 110 viewer SPI programs and eight unchanged MONO shadow programs.
Original shadow arithmetic and light projections remain byte-identical; viewer VP and camera position move to the corresponding per-eye fields.
Original native value delivery, screen-attenuation content and pass scheduling remain unfulfilled requirements.
The separate exact `2019.3.2f1` normal-map extension qualifies the measured 140-program, 164-record MONO Standard owner.
It preserves all original programs, properties, shared indices and every local `_NORMALMAP` selector and matching producer link, then adds 156 viewer SPI programs and eight unchanged MONO shadow programs.
Local normal-map vertex stages deliver `unity_WorldTransformParams` and the tangent mesh channel; original shadow arithmetic and light projections remain byte-identical and viewer VP and camera position move to the corresponding per-eye fields.
Original native value delivery, screen-attenuation content and pass scheduling remain unfulfilled requirements.
Base, emission and linear-fog layouts qualify under their own profiles.
The exact 2018 premultiplied shadow family retains the original 4x4x16 `_DitherMaskLOD` Texture3D, sampler and alpha/discard arithmetic.
The position-only 2018 ShadowCaster family preserves its original linear shadow bias without introducing normal-offset calculations or absent lighting inputs.
The reflective 2018 Meta family preserves original cubemap emission and Float32 gamma/clamp controls, raw Bool32 Meta controls, and original camera/object/lightmap inputs.
Its SPS private draw alias keeps VP at 512 and two camera float3s at 1024 with 16-byte stride; the entire original 1088-byte group remains required.
The offline output leaves original lighting, shadows, dither, reflection, baking, resource delivery and runtime admission unfulfilled.

The exact `2018.1.6f1` StarNest Meta extension recognizes the bounded original metadata and DXBC layouts.
It retains Int32 iteration controls, Float32 gamma/clamp values, external `_PostSat`, native time and raw Bool32 Meta controls at their original offsets, alongside authored material fields.
The measured camera-only fragment layout relocates camera xyz without adding absent VP reads; vertex VP relocation and the complete original native groups remain required where declared.
The same typed Meta profile also preserves the UV family's declared fragment ObjectToWorld group and its native output clamp/gamma words at bytes224/228. Other layouts retain their existing offsets; complete group order, field types, compiled read bounds and Bool32 control proof remain required.
All original producer, material override, baking, scheduling and runtime admission obligations remain unchanged.

The further measured Meta layouts retain the original Mdot, Bandoot, Plasma, SF Fresnel and EGA calculations, raw Bool32 controls, native fields, resource bindings and capability flags.

The bounded ShadowCaster route qualifies each original pass independently of its associated Meta pass.
It preserves original normal-offset, linear-bias, dither and alpha/discard calculations across the measured 2018 and early 2019 layouts, with private original draw bindings and explicit producer obligations.
Camera-only fragments retain camera xyz without introducing VP requirements; stages with no camera declaration receive no camera requirement. Viewer VP and screen-scale mappings apply only where originally declared.

The MONO Fresnel profile qualifies exact `2019.3.2f1` and `2019.3.15f1` layouts. It preserves original programs and adds their SPI variants.
It retains the original ProjectionParams, object/normal transforms, native time, material fields and three ordinary Texture2D samples. Only the viewer VP and fragment camera position acquire the corresponding eye's stereo-bank addresses.
The original stored instancing capability is preserved without admitting executable object-instancing variants.

The separate exact `2019.3.2f1` MONO texture-transform family retains its authored MainTex transform, original three vertex groups and ordinary Texture2D pixel program.
It converts the declared VP address and adds eye/layer mechanics. The original pixel program and bindings remain byte-identical.
Native material, stream, draw and stereo input delivery remain separate requirements.

The exact `2018.1.6f1` custom bloom profile preserves each original pass, texture sample, native filter/intensity/texel fields, and all original 12 programs.
No bloom producer, inferred texel values, capture replacement or native admission is supplied.

The `2018.1.6f1` ForwardBase/ForwardAdd native light-colour contract qualifies bounded original pixel layouts.
It retains the exact original mixed `$Globals` packing and selected-light Float32 colour, permits only its compiled RGB reads, and preserves alpha and padding unread. Static indexing, authored property ownership, selectors, and complete measured packing remain required; other matrix, shadow, probe and texture contracts are checked independently.

The separate exact `2018.1.6f1` and `2019.3.15f1` unnamed Fresnel capture family preserves its original per-object capture, 16 vertex and eight pixel records, ordinary projective Texture2D sample and RGB-only write mask.
Only declared V/VP, screen-scale and camera fields acquire private stereo aliases; original groups, padding, capture coordinates and Fresnel/glow calculations remain required. No texel-size field is invented for this family.
Each qualified owner retains its 24 original programs and appends 24 compatibility programs.
Capture ordering, producer/resource identity, source-eye correspondence and native admission remain unfulfilled.

The separate exact `2019.3.2f1` MONO Rainbow surface family preserves its eight vertex and four fragment selectors, original native time and material groups, and all original periodic-color/Fresnel arithmetic.
Only declared VP and fragment camera reads acquire matching stereo-eye addresses.

The exact `2019.3.2f1` MONO MatCap family retains its original static grayscale/custom-color selectors, normal math, ordinary Texture2D sample and complete material/draw groups.
Only viewer VP and fragment V matrix reads acquire corresponding-eye addresses. Complete native source matrices, target banks, resource identity and same-eye delivery remain unfulfilled obligations.

The five bounded regular native-time families qualify exact `2019.3.2f1` and `2019.3.15f1` layouts with requirements 227. Original programs, authored fields, selectors, pass state and resources are preserved.
Only vertex VP and generated eye/layer mechanics change. Added fragment programs retain their original bytes and signatures. The requirements 1 native-time, projection and other camera layouts have separate contracts.

Two additional exact `2019.3.15f1` native-time texture layouts qualify static SM4 MONO vertices with 176-byte draw and 368-byte frame groups, paired with the complete original 128-byte material and 144-byte time fragment groups.
The vertex route preserves the measured position, UV and independent color producers; fragments retain their two or three ordinary Texture2D resources and original sample/sampler correspondence.
Only vertex VP addresses and generated eye/layer mechanics change. Original time words, material fields, pass state and fragment instructions stay intact.
Exact source, selector, producer, feature-flag and resource guards remain required. Native time delivery and original appearance comparison are separate obligations.

The measured `2019.3.2f1` advanced-unlit family retains both ForwardBase and ForwardAdd, all 32 original programs, gradient selectors, authored culling and additive alpha behavior.
Its original SH/four-light arithmetic and compiled light coordinates remain intact. Added SPI programs change only eye/layer mechanics, VP addressing and same-eye fragment camera addressing; native time and both authored textures retain their original use.
Per-pass native, draw, scheduling and eye-delivery requirements remain unfulfilled. This two-pass family has no single-pass `MonoToSpi` descriptor.

The separate exact `2019.3.2f1` projection/native-time family retains the original vertex `UnityPerCamera`/144 projection vector at byte 80 and fragment `UnityPerCamera`/144 time vector at byte zero.
Only vertex VP addresses and SPI eye/layer mechanics change. Added fragments retain their original RGBA color, screen coordinates, alpha discard and bytecode. Original camera, draw, material and resource groups stay intact.
Native projection/time production, same-eye delivery and original visual comparison remain unfulfilled.

The separate exact `2019.3.2f1` camera surface families retain their eight vertex/four fragment selector links, complete native camera/time and material groups, ordinary Texture2D/cubemap sampling, and original capability flags.
Only viewer VP and fragment camera-position reads acquire matching-eye addresses. The original empty envelope group and resource bindings remain byte-exact when the new camera bank is appended.

The additional exact `2019.3.2f1` view-only MatCap families retain their one/two original selector pairs, complete color/emission/glow/brightness groups, normal calculations and ordinary texture samples.
Only VP and fragment V.xy reads acquire matching-eye addresses. Native production and delivery, original resource identity and visual comparison remain unfulfilled.

The exact `2018.1.6f1` native-shadow extension qualifies complete 416-byte bias, fade and spot-depth groups without altering selected-light values, unread rows, padding or source ownership.
The bounded spot-depth layout proves the read of the first WorldToShadow matrix. The shadow-map resource has its own contract.

The separate exact `2018.1.6f1` forward shadow resource contract qualifies screen attenuation, spot depth comparison and point cube-depth comparison, including their original hard/soft sample footprints.
Screen-array conversion requires all matching original vertex producers to prove the exact clip/projection/half-scale arithmetic, source-eye packing and homogeneous fragment divide. The supported source producers retain distinct MONO camera144/projection80 and SPS camera128/projection64 layouts. Original comparison resources, native texel words and all shadow arithmetic remain intact. The runtime still needs the original shadow producer.
ForwardAdd and other pass contracts still apply independently of shadow map qualification.

The exact `2019.3.2f1` Advanced Fresnel family retains its eight vertex/four fragment selector links, original normal/tangent, screen-coordinate, Fresnel, pattern, glow and alpha calculations, and complete camera, draw, material and texture groups.
Only vertex V/VP and fragment camera-position reads gain matching-eye addresses. The source V-before-VP metadata order is qualified explicitly; fragment camera reads use an added bank at cb3 while native time stays in its original group. Original programs, ordered dependency pointers, properties, capability flags and measured opaque/transparent blend/depth states remain intact.
Each required dependency must qualify before its graph is complete. Native production/delivery and original visual comparison require separate verification.

The separate exact `2018.1.6f1` ForwardAdd pixel contract retains the native Float32 `unity_WorldToLight` matrix in its complete mixed `$Globals` group and the original four-column multiply/add calculations. Its observed POINT/POINT_COOKIE, SPOT and DIRECTIONAL_COOKIE matrix-read masks remain distinct; the existing 2019 vertex contract is unchanged.
The accompanying native light resource contract retains ordinary Float32 Texture2D/cube views, source slots and samplers, squared-radius red attenuation, projected spot-cookie alpha, cube-cookie alpha and directional-cookie alpha. It preserves the original sample and downstream arithmetic; it supplies no replacement matrix, cookie, attenuation texture or native producer.
Meta, ShadowCaster and legacy light-buffer contracts still apply independently of ForwardAdd qualifications.

Original resource assignments, views, samplers, timing, lifetime, and eye contents still need proof.

`NativeReflectionProbeBuffer` and `NativeProbeVolumeBuffer` describe unchanged native groups, not custom buffer aliases.
Their paired texture requirements retain the original resource names, dimensions, and samplers.
The planner checks exact layouts and limits every program read with metadata masks.
It rejects padding, unreported fields, unproved relative reads, and native textures without the matching buffer profile.
Subshader/pass indices and `NativeBuffer.LayoutId` identify each contract.

The SPS-derived structural rule accepts a texture property's serialized `TextureDimension.Any` value (`1`).
This wildcard permits material assignment only. Each compiled resource still needs an exact supported Texture2D, Texture3D, or Cubemap declaration.
The existing dimension, slot, sampler, multisampling, metadata, and instruction checks remain active.
Unknown or conflicting concrete property dimensions still reject. The rule does not change the property or replace a bound texture.

Each wildcard binding reports an unfulfilled `MaterialTextureDimension` requirement, with its original subshader/pass indices and concrete dimension in `Detail`.
The consumer must prove the original producer and per-draw assignment on owned material copies, including renderer overrides and default/null behavior.
It must verify the effective bound dimension before drawing and preserve the original resource, sampler, and ownership.
`NativeTexture` remains null because this requirement does not describe an engine-global texture service.
Existing runtime guards reject this new kind. Offline conversion supplies no producer, capture, native admission, or rendering proof.
This does not resolve refraction captures, named GrabPass ordering, or lighting.

The optional [Unity runtime adapter](../ShaderConversion.Unity/README.md) provides
a bounded, camera-scoped service for the pinned URP runtime. Its support check can
reject a structurally converted candidate. Unsupported lighting, multipass,
dependency, or scene-color behavior is not replaced with a generic URP shader.
Keep this Unity assembly separate from the pure managed converter.

The backend also preserves a named GrabPass followed by one ForwardBase pass in a single subshader.
It reports `NamedGrabPass` even when that shader does not sample the captured texture.
The adapter still rejects this requirement. A generic opaque-scene copy does not establish the original capture timing.
The adapter has a separate, experimental MONO opt-in for a bounded unlit two-pass profile.
This does not implement GrabPass, lighting, or general multipass rendering. See the adapter guide before enabling it.

### Additional original material layouts

The untagged Cube/tint/exposure/rotation profiles retain `_Tex_HDR` as the automatic Float32x4 cubemap decoder input paired with authored `_Tex` Cube t0/s0. In Unity `2018.1.6f1` the decoder begins at byte 32 of the native 80-byte group. In `2018.3.5f1` it begins at byte 48 of the 96-byte group. Both layouts place tint and exposure 16 and 32 bytes after the decoder. `OriginalCubemapHdrDecode` records this unfulfilled input. The rule preserves both original fragment calculations, all source envelopes and the original texture, sampler and arithmetic. It does not infer decoder coefficients from the stored texture format, substitute loose shader globals or decode pixels on the CPU. These checks exclude other versions, property ownership, numeric types, layouts and resource associations.

The exact `2018.1.6f1` latitude/longitude panoramic profile retains the complete native `$Globals112` material group. Its authored Float controls compile to Bool32 `_MirrorOnBack` at byte88 and Int32 `_ImageType`/`_Layout` at92/96. The existing panoramic DXBC proof validates the original scalar Bool32 MOVC condition; no numeric coercion is introduced. The associated `_MainTex_HDR` Float32x4 at48 stays paired with authored `_MainTex` Texture2D t0/s0. `OriginalPanoramicMaterial` records the unchanged stage layouts and unfulfilled native words/resource delivery. Other property types, cohorts, offsets and resource associations reject; no shader name selects this rule.

The StarNest saturation contract additionally accepts the measured `2019.3.2f1` family with its exact 25-property set and original ForwardBase, ForwardAdd, PrepassBase, PrepassFinal and Deferred ownership. `_PostSat` remains a separate unfulfilled native scalar: byte100 in the 224-byte camera group, byte100/164 in the original 224/288-byte ForwardAdd groups, and byte100 in the 240-byte prepass/deferred groups. The matching ForwardAdd vertex extension requires the existing SM4 requirement33 matrix-only `$Globals288` layout with `unity_WorldToLight` at byte64, unchanged selectors and no instancing or vertex textures. All original programs and calculations remain preserved; no matrix provider or additive-pass scheduling is supplied. Regular conversion and required dependency-graph conversion use the same typed descriptors.

The contract also accepts the measured `2019.3.15f1` `All4thlulz/StarNest/Original Double Sided` family with its exact 26-property set: the 2019.3.2f1 25-property fields plus authored Texture `_MainTex`, with the same five original pass roles. Its extra `_MainTex_ST` transform widens the original groups by 16 bytes: `_PostSat` remains byte100 in the 240-byte ForwardBase group, byte100/164 in the 240/304-byte ForwardAdd groups, and byte100 in the 256-byte PrepassFinal/Deferred groups. The matching ForwardAdd vertex layout keeps `unity_WorldToLight` at byte64 and `_MainTex_ST` at byte288 in its 304-byte `$Globals` group. `_PostSat` remains the same separate unfulfilled native scalar with no alias, default or provider; all original programs, calculations, selectors and pass state remain preserved.

`OriginalInstanceArrayProfile.AuthoredColorPair` describes two original32-byte elements whose Float32 color vectors occupy bytes0 and16. Compiled fragments read rgb from both; alpha and padding remain original words. Existing enum values are unchanged. The source adapter proves both properties are authored colors and retains the complete64-byte group. The standard index proof still requires the original scalar Int32 base, unchanged logical instance carrier, exact two-element array bounds, matching declarations and complete read masks.

The existing `AuthoredScalar` profile can also accompany exactly one `ObjectToWorld` array in a vertex stage. This preserves an authored Float32 scalar at byte0 of each16-byte element and the original matrix array. The original scalar NEG modifier in a vertex MAD is retained; all reaching definitions, masks, base/index bounds and stage links remain required. No input values, array repacking, native provider or runtime admission is supplied.

## Tags and preservation

By default, `PreferNativeUrp` lets the converter add a verified native camera subshader. Its active tags select URP and can route a sole `ForwardBase` pass through `UniversalForwardOnly`. The original subshader retains its tags and programs. See [native camera and frame inputs](../docs/CONVERSION.md#native-camera-and-frame-inputs) for the eligibility checks and optional camera-depth service. Set `PreferNativeUrp = false` to disable this route.
To add the legacy rule's URP routing tags, pass `new BundleConversionOptions { AddUrpTags = true }`.
That option rejects an existing `RenderPipeline` or `LIGHTMODE` tag instead of guessing how to replace it.
Tags alone do not establish stereo compatibility.

The converter scans serialized Shader objects by type and verifies their program structures and bindings.
Shader names appear only in reports.
Each supported stage is converted and paired independently, and every original program is preserved.
`VertexConversions` reports each vertex-stage conversion, while `OutputProgramCount` reports the actual output program count.
`Bytecode` remains an alias for the first entry in `VertexConversions` for the narrow rule.
It is null for the metadata-driven path; use `StageConversions` there for vertex,
fragment, and geometry-stage reports.
Before it returns output, it makes sure that object identities, type trees, non-shader bytes, and streamed resources stay unchanged.
It also preserves the external reference table, including its paths, GUIDs, types, and order.
By default, any unsupported shader prevents output.
With `AllowPartialConversion`, the converter also makes sure that each unsupported Shader object remains byte-identical.
It uses serialized member and object IDs, never shader names, to track converted and preserved objects.
Shader edits enter the serialized asset only after the full shader rule succeeds.
Static native-MONO stage reports also retain the exact source program index and original/output DXBC hashes. This provenance adds no executable rewrite or runtime provider.
It reports the first rule rejection for each unsupported shader; a bundle-wide parsing failure stops inspection.

The UnityFS container and compression layout can change.
Identical input and configuration use the same pinned serializer and compression settings.
Resource limits reject oversized input before conversion.
The defaults allow 256 MiB of input, 512 MiB of decompressed bundle data, and 64 MiB per shader blob.
The 2018, 2019.3, exact `2019.4.40f1`/`2019.4.41f2`, and 2021 layouts accept up to 1,024 original programs per table.
Only the exact structurally qualified `2019.4.11f1` and `2019.4.28f1` layouts accept up to 2,048 original programs.
Every layout retains the same 2,048-program output cap and 64 MiB decoded-byte cap.
The output allowance includes preserved originals and added compatibility variants.
The larger 2019.4 input profile does not increase the output allowance or the per-stage metadata budgets.
Oversized known tables remain fatal resource-limit failures, even in partial mode.
Known metadata also has budgets of 16 subshaders, 64 passes per subshader, 1,024 records per stage, and 256 keywords per variant.
The narrow rule's combined 1,024-stage-record bound selects that rule. The structural rule can handle shared records within its separate output budget.
These counts are converter resource limits, not established Unity engine limits.
The 64 MiB decoded-byte cap includes every retained backend table in a mixed-backend Shader.
The exact ATK PBR output with 1,168 programs loads in Unity `6000.3.19f1` on Direct3D11.
This does not establish a general engine limit or correct selection of every added variant.
Serialized shader type trees are required. No class database or asset-specific schema is embedded.
Archive flags identify serialized members. A resource whose bytes resemble a header remains an unchanged resource, not another serialized file.
The converter bounds metadata counts and ranges before the parser allocates its collections.
Malformed marked members produce a structured rejection. Cancellation and unexpected implementation failures still propagate.

## Experimental offline original-dependency packaging

`ShaderConversion.Experimental.OriginalDependencies.OriginalDependencyPackageBuilder.Build`
is a separate, memory-only storage API in this assembly. It returns a shared-original
UnityFS archive and a consumer archive, not a `BundleConversionResult`. It does not
convert shader programs, load or mount archives, discover or spawn assets, or change
the standalone converter's outputs and guards. Package availability earns no runtime
admission or recovery credit.

The caller supplies the complete intended member list, explicit archive roles and
order, original member identities, output names, bytes, and provenance assertions
with SHA-256 hashes. Include unknown original members as `Opaque`; every listed
member is emitted once. This increment accepts supplied members, not an arbitrary
parent bundle, so it cannot certify that the caller included every historical member.
A verified hash establishes input identity, not authenticity of the asserted lineage.

Serialized inputs must already be genuine format **22** with authentic embedded
trees. Formats 17/21, tree restoration, managed-reference schemas and reference types
are rejected, not transcoded or relabeled. Inner Unity versions, platforms, types,
IDs, programs, meshes, materials and texture data remain original. Shared serialized
members must have no externals or nonempty unbound stream references. Shared and consumer embedded trees must fully consume every object.
All supplied shared local pointers must target existing objects. A local `PPtr<Shader>` must target class48 with the embedded root type `Shader`.
This validates stored reference closure, not parsed/fallback label associations or runtime execution. Raw shared payloads remain protected outside qualified conversion edits.

A `SharedOriginal` archive may have no members when the explicit shared selection is empty.
The consumer archive still requires nonempty members, and member/data limits remain enforced.
An empty shared archive has a complete UnityFS directory with zero data blocks; undeclared block data rejects.
Every consumer external requires one `OriginalExternalBinding`: source member key,
one-based external index, complete original temporary-name/GUID/type/path identity,
exact supplied shared target key/hash, and expected referenced object IDs/classes.
The original path must equal that target's original member identity. The builder
checks these fields and target classes against actual bytes. External pointer types
must match the target embedded root type, except generic `PPtr<Object>`; derived-type
assignability is not inferred. A nonzero GUID requires an explicit scoped-zero edit.
External order, file indices, object IDs, paths and types stay unchanged. Shader names
and fallback labels never select a dependency or establish closure.

Every nonempty consumer `StreamingInfo` or supported AudioClip/VideoClip `StreamedResource` requires an `OriginalStreamBinding` with
the original owning object/class/field/path, exact offset/size, supplied stream
member/hash and output relative path. Supported exact class/type pairs are Texture2D (28), Mesh (43), Cubemap (89), and Texture2DArray (187).
Each owner must have one embedded `StreamingInfo` with `m_StreamData.path`, an unsigned 32/64-bit offset and an unsigned 32-bit size.
AudioClip (83) instead requires its authentic root `m_Resource`; VideoClip (329) requires `m_ExternalResources`.
Each has exactly `m_Source` (string), `m_Offset` (UInt64) and `m_Size` (UInt64), with binding field `m_Resource.m_Source` or `m_ExternalResources.m_Source` respectively.
The unchanged wire length must fit the bounded UInt32 binding and the supplied resource range.
Empty declarations need no binding. Other `StreamedResource` owners, roots or schemas reject.
The path may be nonterminal: rebasing preserves the original payload suffix byte-for-byte and verifies the result against the typed writer.
Audio/video offsets, lengths, codec and playback settings stay exact. Path-span receipts and expanded-output budgets count only the aligned string delta.
Class/type mismatches and multiple stream records reject.
The relative path must join the owner's output directory to the supplied consumer
stream member. Offsets, sizes and all original stream bytes stay exact. Other stream
schemas, escaping paths, ambiguous bindings and missing destinations reject.

Normal use passes caller-prepared members and typed bindings:

```csharp
using ShaderConversion.Experimental.OriginalDependencies;

var external = new OriginalExternalBinding(
    consumer.Id, originalExternalIndex, expectedCompleteOriginalIdentity,
    dependency.Id, dependency.Provenance.Sha256,
    expectedOriginalTargetObjects, scopeGuidToZero: true);

var streamReference = new OriginalStreamBinding(
    consumer.Id, originalTextureObjectId, 28, "m_StreamData.path",
    originalStreamPath, originalOffset, originalSize,
    stream.Id, stream.Provenance.Sha256, selectedRelativeStreamPath);

var request = new OriginalDependencyPackageRequest(
    completeMembersInSelectedOrder, allExternalBindings, allStreamBindings,
    suppliedSharedArchiveConvention, suppliedConsumerArchiveConvention);
OriginalDependencyPackage package = OriginalDependencyPackageBuilder.Build(
    request, cancellationToken: cancellationToken);
// Store these bytes and receipts only. No runtime use is admitted by this result.
```

The explicit outer convention supports UnityFS versions 6 through 8 with flags 64,
67, 194 or 195, and versions 7 and 8 with flags 579. Header alignment follows the original
format version; directory placement and data alignment follow the original flags.
Caller generation/engine strings, namespace and mount prefix remain unchanged. Address strings are storage
joins only; no namespaces or mounts are created. Both archives reopen and extract
every member exactly. LZ4 container compression may differ from historical writers.

The builder snapshots byte buffers, binding lists and limits. Do not mutate inputs
during the call. Concurrent calls own independent state; returned archive buffers
are new caller-owned arrays. Cancellation is checked between meaningful stages and
objects/blocks, not inside an individual LZ4 or edited-object codec call. Invalid
inputs (including malformed text), exceeded limits, unresolved bindings and preservation failures throw
`InvalidDataException`; unsupported formats/conventions throw `NotSupportedException`.
Cancellation throws `OperationCanceledException`. None returns partial output.

Default aggregate limits are 256 MiB input, 512 MiB expanded members and 512 MiB
output archives, with 1,024 members, 65,536 objects per member and two million
visited fields or complex array elements per object. Metadata/directory storage is capped at 32 MiB, types at
1,024, tree nodes at 65,536 per type, depth at 64, and externals at 4,096 per member.
Identity/stream strings are bounded. Fixed-width primitive arrays use bounded raw-span reads.

Only requested GUID spans and stream path spans change asset semantics. Edited
objects must first round-trip exactly with their original embedded trees. Raw
storage copying preserves unrelated metadata, type records, payloads and original
gaps. Path-length changes require original eight-byte object alignment and may add
separately recorded alignment zeros and table offset/size/file-size edits; sufficient
expanded-output headroom is required. Receipts include exact reference before/after,
destinations, stream range hashes, all object payload hashes and storage-gap records.
Pointer IDs and full protected bytes are checked after writing.

This experimental API does **not** prove complete dependency closure, missing script
behavior, fallback resolution, original Shader execution, native reference ownership
or lifetimes, stream opening, URP compatibility, both SPI eyes, or asset recovery.

## Experimental original-dependency preparation

`ShaderConversion.Experimental.OriginalDependencies.OriginalDependencyPreparer.Prepare`
prepares caller-supplied serialized bytes for the offline package builder above.
It returns new genuine format22 bytes and exact preparation records. It does not
convert programs, bind dependencies, open files, or call Unity or native APIs.

The supported inputs use little-endian storage and zero reserved header bytes:

- Embedded-tree format21 retains every original type record. The header grows from
  20 to 48 bytes and object offsets widen from UInt32 to Int64.
- No-tree format21 requires an explicit authentic `OriginalTypeTreeRecord` for every
  original type ordinal. Each record declares the original format, Unity version,
  platform, bytes, lineage assertion and SHA-256. Its complete prefix must match the
  original class, stripped flag, script index, script ID and type hash. Class matching
  alone never selects a donor. The actual native dependency vector must be empty.
  Nonempty vectors need an original ordinal-mapping contract that this API does not supply.
- Embedded-tree format17 preserves each original 24-byte node and appends its
  grounded zero UInt64 reference hash. Original node byte3 must be 0 or 1.
  Grounded native constructor/read branches also supply empty per-type dependencies
  and an empty reference-type array. These values do not come from codec defaults.
  Original pre-data padding is retained, followed when necessary by separately
  recorded zeros to align the format22 data origin.
- Supported prepared format22 inputs return new, byte-exact copies. Supplied records
  cannot override existing trees. Unused records reject, even when their bytes match.

The implementation generalizes the recorded format17/21 wire rules experimentally.
Prior fixture acceptance does not admit arbitrary source schemas or native execution.
No-tree17/22, format18, big endian, nonzero reserved headers and reference-type schemas
remain unsupported. Preparation never invents lower-format absence meanings beyond
the grounded format17 rules.

Normal use feeds the prepared result into an explicit package member:

```csharp
var preparation = OriginalDependencyPreparer.Prepare(
    new OriginalDependencyPreparationRequest(
        originalSerializedBytes, originalProvenance, qualifiedMissingTreeRecords),
    cancellationToken: cancellationToken);

var member = new OriginalPackageMember(
    memberId, originalMemberName, selectedOutputName, selectedArchiveRole,
    OriginalMemberKind.Serialized, originalDirectoryFlags,
    preparation.SerializedBytes,
    new OriginalMemberProvenance(callerPreparationLineage, preparation.OutputSha256));
// Include this member and its exact bindings in OriginalDependencyPackageRequest.
```

For an input with embedded trees, omit `qualifiedMissingTreeRecords` or pass an empty
list. Retain the source/preparation receipts in the caller's lineage. Hash agreement
establishes supplied-byte identity, not authenticity of the caller's assertions.

Preparation preserves original authoring versions, platforms, type/object order,
IDs, flags, hashes, scripts, externals and user information. It copies every raw
object payload and the complete data region, including gaps and tail. It retains
all original pre-data padding. Formats17/21 can add up to fifteen separately recorded
alignment zeros after that padding; object-relative offsets and data bytes stay unchanged.
An object-table alignment change rejects if it cannot retain the original alignment
bytes. No object enters a payload serializer. Original type strings, common offsets
and encodings remain exact even when a library's canonical writer differs.

The API snapshots buffers, record lists and limits. Do not modify inputs during the
call. Concurrent calls own independent state. Default budgets are 256 MiB aggregate
source/record bytes, 512 MiB output and 65,536 objects. The existing prepared-member
metadata/tree bounds also apply. Cancellation checks occur between meaningful stages.
An individual hash or final library parse is not interruptible. Invalid data, hashes,
qualifications, records, bounds or preservation throw `InvalidDataException`.
Unsupported storage contracts throw `NotSupportedException`. Cancellation throws
`OperationCanceledException`. No failure returns partial output.

This API establishes storage preparation only. It gives no dependency-closure,
loading, ownership, lifetime, Shader execution, URP/SPI rendering or recovery credit.
It adds no diagnostic aliases or reconstructed assets to an untouched original input.

## Experimental offline dependency-aware conversion

`OriginalDependencyConverter.Convert` joins original archive extraction, preparation,
explicit bindings, and the existing Shader rules. It takes actual consumer UnityFS
bytes with provenance, not a caller-reconstructed list of consumer payloads.
`OriginalConsumerMember` maps every exact directory index, name and flags to one
member key and output name. The API retains directory order and unknown members.
`OriginalSharedResource` supplies original serialized resources and any qualified
missing-tree records. No dependency discovery or Shader-name matching occurs.

`OriginalSourceExternalBinding.TargetSourceSha256` means the hash of the original
supplied target bytes. The API checks that hash before preparation. Its receipts
record the explicit remapping to the prepared hash used by the existing builder.
Original stream hashes refer to unchanged extracted stream bytes. The result keeps
source, prepared, bound and converted member hashes separate.

Normal use supplies the complete original archive and explicit source relationships:

```csharp
var request = new OriginalDependencyConversionRequest(
    originalConsumerArchiveBytes, consumerProvenance,
    completeDirectoryMapping, originalSharedResources,
    originalSourceBindings, originalStreamBindings,
    sharedConvention, consumerNamespace, consumerMountPrefix);

var result = OriginalDependencyConverter.Convert(
    request, cancellationToken: cancellationToken);
// HasOutput releases both buffers together, never one archive by itself.
// Retain the receipts for offline review. RuntimeAdmissionAllowed is always false.
```

The API uses the internal bounded `BundleConverter` path as a Shader payload producer.
It imports only reported converted Shader payloads into the bound original storage.
It discards the producer's normalized metadata and archive layout. It checks original
programs, pointers, tags, other payloads, and gaps before archive release.
Existing dependency, fallback, lighting, GrabPass and SPI guards stay active.
`AddUrpTags` defaults to false.

Strict mode requires every present Shader to convert. At least one Shader must
really convert across the pair. A shaderless archive stays exact and does not make
the pair partial. Two shaderless archives return no output.
`AllowPartialConversion` explicitly permits unsupported Shaders to remain byte-exact.
An all-unsupported archive does not count as conversion. Another archive must convert
at least one Shader. Fatal errors in either archive always suppress the whole pair.
`OriginalDependencyConversionResult` is separate from `BundleConversionResult`.
Its analysis reports never imply output. `ConvertedShaderCount` is zero on rejection.
`RuntimeAdmissionAllowed` is always false. Both the original-dependency requirements
and each Shader report's runtime requirements remain unfulfilled.

`OriginalDependencyPackageRequest.PreserveFontsExcluded` and `OriginalDependencyConversionOptions.PreserveFontsExcluded`
default to false. The standalone converter and its strict default remain unchanged.
Explicit `PreserveFontsExcluded = true` excludes closed font-use graphs from Shader conversion and literal font-type comparisons.
The mode requires genuine class 128 targets and explicit original bindings. It does not infer aliases or derived-type equivalence.
Overlap with an executable non-font consumer remains fatal. A Material edge from a source-proven geometryless MeshRenderer may be preserved without treating that owner as executable: the serialized GameObject must contain exactly its Transform and MeshRenderer, with no static batch or additional stream, and the complete typed object must round-trip. All original objects remain in the archives, including excluded font bytes, programs and pointers. Native use of this exception requires the adapter's guarded no-geometry lifetime handoff; absence of a native mesh alone is insufficient.
Receipts report excluded type comparisons as unverified, not equivalent. Released conversion output has `IsPartial` when `FontExcluded` is true.
`RuntimeAdmissionAllowed` remains false. This mode supplies no font conversion, native dependency service, rendering proof or whole-asset recovery.

For controlled consumers that ignore text rendering, `PreserveFontRecords = true` is a separate opt-in on both request/options types. Leave `PreserveFontsExcluded = false`; enabling both policies rejects at the input boundary. The strict defaults and whole-closure exclusion contract above remain unchanged. This mode retains complete Font records and exclusively font-used dependencies, while a shared dependency required by a non-font owner remains eligible for the existing conversion rules. Exact source TextMesh ownership distinguishes ignored font drawing from ordinary mesh or particle use. All original object identities, pointers and non-Shader data remain preserved.

Font-record preservation does not recover font rendering or grant runtime admission. A consuming preview must prove the exact source-to-clone text owners and retain their typed suppression/exclusion lifetime through both shader runtimes. Shared non-font consumers continue through their normal conversion and runtime checks. The graph result records this explicit policy so older exclusion results cannot inherit text-ignore behavior.

Exact class-142 AssetBundle preload entries and named container exports to genuine class-128 Font records retain those records under the explicit font policies. A named Font export is a registration, not a draw. Container exports of other font dependencies still count as non-font demand; drawable overlap and strict default packaging remain unchanged.

The reader and writer support UnityFS6-8 flags67, flags194 and flags195. The consumer retains
its actual generation string, engine string and flags. Flags67 places an LZ4HC
directory before the data. Flags194 places an LZ4 directory at the end; flags195
places an LZ4HC directory at the end.
Shared resources can gain qualified program variants at the final stage.
The `SharedOriginal` role identifies their source, not final byte equality.

The standalone public converter API and defaults stay unchanged. The internal producer
bounds both temporary unpacked and packed stream growth before allocation.
Its unpacked cap includes the expanded-member limit, 32 MiB of directory allowance
and 8 KiB of header allowance. Its packed cap uses the output limit.
These are limits per stage, not a whole-process memory or peak-allocation guarantee.
Individual library codecs and hashes are not generally interruptible.

Inputs, lists and configuration are copied before work. Do not change them during
the call. Concurrent calls have separate readers and state. The default limits are
256 MiB aggregate original input, 512 MiB expanded membership per stage, 512 MiB
final archive pair, 1,024 members and 65,536 objects per serialized member.
Archive directory metadata is limited to 32 MiB. LZMA dictionaries are limited to
64 MiB, with a bounded literal model. Cancellation stops the call without a result.
Known invalid or unsupported data produces structured diagnostics without archives.
Null arguments, invalid configuration and unexpected implementation failures throw.
No filesystem, native, Unity, deployment or runtime admission operation occurs.

Static binding remains conservative. Shared resources with externals and unknown derived type relationships reject.
Stream binding supports only the four exact class/type pairs and one stream path with the schema above.
The bounded 2019.4 input profile admits the original 1,296/1,360-entry tables without increasing any output cap.
Partial conversion preserves unsupported Shader payloads byte-exact. Known malformed data and oversized tables reject both outputs.
The validator can reject a type record when its decorated `$Font` token differs from the expected native `Font` type.
Unity uses `$` to mark a managed-class reference. The rejection signals a type-token mismatch.

### Unadmitted offline required-Shader graph

For an intact UnityFS bundle, consumers can call `OriginalRequiredShaderGraphConverter.ConvertUnityFs` with the original bundle bytes. It derives the archive member mapping, external object bindings and resource stream ranges from the verified source. Supply the original map checksum when available. Prepare each needed shared resource once with `OriginalUnityFsGraphResource.Prepare`, using its pinned original bytes and exact type records, then resolve the resource family on demand.

```csharp
var graph = OriginalRequiredShaderGraphConverter.ConvertUnityFs(
    bundleBytes,
    kind => kind == OriginalUnityFsResourceKind.DefaultResources ? defaultResources : builtinExtra,
    options: conversionOptions,
    expectedContentCrc32: mapChecksum,
    cancellationToken: cancellationToken);
```

Check `HasArtifacts` and report `Diagnostics` before passing the result to the Unity adapter. A missing referenced resource or invalid archive raises an error before the converter can emit artifacts. Keep script removal explicit when preparing a shared resource. The graph call leaves the original bundle unchanged. The consumer remains responsible for its native asset lease, event scheduling and camera resources. For a consumer that holds an exact authored prefab address, the Unity adapter can resolve it with `OriginalSharedDependencyPreviewPlan.CreateForAddress`.

`OriginalRequiredShaderGraphConverter.ConvertUnadmitted` is a separate public entry for a reference-selected dependency graph.
It accepts the same complete original request and returns `OriginalUnadmittedShaderGraphResult`, not a bundle result or an ordinary pair result.
Roots include every non-font consumer Shader owner and non-font consumer `PPtr<Shader>` occurrence.
The entry follows stored local and explicitly bound external dependencies. Names, caller allowlists and native certificates do not select conversion.
Exact `2019.3.15f1` local Shader owners use the existing structural MONO/SPS rule after every stored class48 descendant converts; parsed dependency links remain unsupported and original pointers and fallback labels remain unchanged.
External-dependent owners use the existing MONO-only or structural MONO/SPS conversion rules after all required descendants convert.
A rejected MONO rule is discarded before the structural rule receives a fresh original tree and a newly validated graph context.
This does not relax the standalone dependency guard or supply runtime dependency bindings.

```csharp
OriginalUnadmittedShaderGraphResult graph = OriginalRequiredShaderGraphConverter.ConvertUnadmitted(
    request, new OriginalDependencyConversionOptions { PreserveFontsExcluded = true });
if (!graph.HasArtifacts)
    return;
// Retain both artifacts and their receipts for offline review, not runtime loading.
```

Every selected owner must convert before either artifact is released. `AllowPartialConversion` has no effect on this entry.
Known malformed non-font data, cycles, missing targets, budget limits and preservation failures reject the whole graph.
Other resource Shaders remain whole original transport objects, not converted or certified as supported.
Fonts require the explicit exclusion mode above. All original font-use bytes, programs and pointers remain unchanged.
Receipts retain original pointer order, repeated occurrences and separate source, preparation, binding and output hashes.

`HasArtifacts` and `SelectedClosureComplete` describe only the selected offline graph.
`RuntimeAdmissionAllowed` and `OriginalSourceHistoryCertified` remain false. External-closure records retain unfulfilled original-association and runtime-ownership obligations.
The API does not load a game, qualify native owners, supply a certificate or prove both-eye rendering or whole-asset recovery.
Ordinary standalone and pair entries keep their existing dependency guards and strict defaults. No new CLI option selects this scope.

### Mixed-backend Shader storage

Only exact `2019.4.11f1` and `2019.4.28f1` layouts can retain several backend tables while the existing rules convert only their D3D11 records.
Each supported compiler platform must have one segment. The compressed segments must cover the complete blob without gaps or overlaps.
The bounded platform set is D3D11, GLES20, GLES3Plus, Metal, OpenGLCore and Vulkan.
Only the observed GLES, GLES3, GLCore32, Metal VS/FS and SPIRV record associations are admitted alongside the existing D3D11 types.
Unknown associations reject the whole Shader rather than guessing a target table.

Every `m_BlobIndex` names an entry in its own platform table, not in a combined list.
The rules inspect only D3D11 binding and resource layouts. They retain foreign records in their original order, even when those records use different layouts.
The writer replaces only the selected D3D11 compressed segment and adjusts the required offsets and lengths.
Every other compressed segment and decoded-length declaration remains exact. Original D3D11 programs remain exact, and only D3D11 records are appended.
Preservation checks cover every original stage record and every retained backend span.

`OriginalProgramCount` and `OutputProgramCount` count only the D3D11 target table. Retained foreign programs are not discarded or included in those counts.
The original-input limit remains 2,048 per qualified 2019.4 table. Every output-table limit remains 2,048, and all tables share the 64 MiB decoded-byte budget.
Other schema defaults, feature guards and Shader-level atomicity remain unchanged. A rejected Shader retains its complete original payload under explicit partial mode.

Offline conversion does not establish execution on any backend or permit runtime admission.

### Native stereo repair for early SRP camera and depth passes

Ordinary bundle preparation can append `STEREO_INSTANCING_ON` variants to a dependency-free opaque shader with one ordinary color pass and one `DepthOnly` pass. It uses the stored MONO/SPS pairs, the source engine-buffer fields and the compiled stage links. It does not select on the shader or asset name. It does not add the runtime compatibility keyword, a second color draw or new camera bindings. Existing successful conversion routes take precedence.

The `NativeStockStereoRepair` report identifies the two repaired passes. Original variants, material fields and the optional original `ShadowCaster` pass stay unchanged. A literal Shader Graph error fallback can remain recorded because conversion operates on the defined primary passes. The report does not resolve that fallback, qualify shadow rendering or claim the depth pass was exercised by a specific renderer configuration. Other named fallbacks, dependency roots, nonstandard pass roles and unowned inputs stay on their existing routes.

### Qualified original stereo-mode coexistence

For a recognized storage layout, the converter groups D3D11 records by shader model, hardware tier and non-stereo features. Each stage needs an unambiguous MONO/SPS pair for every group. Any stored SPI or multiview family must cover the same groups. The existing structural plan converts the ordinary MONO/SPS programs into compatibility MONO/SPI programs and preserves every original record, program and property.

When global `INSTANCING_ON` variants coexist with the camera modes, the converter checks stereo coverage separately with and without object instancing. It then checks the object variants against their ordinary counterparts. The report records both `OriginalStereoModeSelection` and `RetainedObjectInstancingSelection`. Only ordinary MONO/SPS records link to appended compatibility programs. The original SPI, multiview and object-instanced programs remain unmarked.

The checks reject missing or ambiguous pairs, simultaneous eye selectors, local engine selectors, procedural or DOTS instancing, and an existing compatibility marker. Storage validation covers the unselected records too. If a selected pass fails, partial conversion preserves the whole original Shader.

Only consumer-owned copies may enable `ASSET_PIPELINE_COMPATIBILITY`. Both camera modes require `UNITY_SINGLE_PASS_STEREO` and `STEREO_MULTIVIEW_ON` disabled. Only compatibility SPI enables `STEREO_INSTANCING_ON`. In the combined case, the Unity adapter can prepare a private copy for an ordinary single-pass renderer when it verifies both selections and the object variants require at most the recognized transform arrays and base instance ID. It disables object instancing on that copy and reports the draw as degraded (`UrpEquivalent`). This route cannot supply custom per-instance data or authorize an instanced draw. Other consumers must satisfy the reported requirements before drawing.

Qualified default-resource layouts include InternalErrorShader, InternalClear, Internal-Colored and GUI/Text. The route selects by storage and compiled program rules.
InternalClear retains its authored pass-scheduling obligations. The tested FrameDebuggerDisplay layout remains unsupported.

### Unadmitted original SPS source data

Retained original buffer vectors preserve their declared Float32, Int32 or Bool32 type, component count, offsets and array shape. The whole-group contract retains the source bits without Boolean normalization or a new runtime writer. Existing alignment, overlap, extent and compiled-read checks still apply; known stored types do not establish a native producer or authorize a general Boolean binding.

The flat SPI layout reader recognizes the original Float32 `unity_StereoMatrixP[2]` at byte 0 and `unity_StereoMatrixInvV[2]` at byte 256 in the complete 1088-byte `UnityStereoGlobals` group. Its two four-row matrices remain at their original offsets. Every compiled read must pass the existing same-eye indexing and declared-lane proof; recognizing this layout supplies no native values or runtime producer. Vertex layer and instance-carrier output proofs apply to vertex outputs. Pixel input registers remain separate from pixel color outputs with the same numeric register and lanes; their input and complete stage-link checks still apply.

The original dependency graph also qualifies recognized non-player flat records containing genuine MONO/SPI pairs. Each pair must match its model, tier and feature selectors, pass the existing compiled source proof, and link every compatible vertex/pixel association. This route appends compatibility selectors for byte-identical stored SPI programs; it preserves all original records, other backends, pass trees, dependencies and shader arithmetic. Procedural selectors, unknown stages and conflicting duplicates reject. Typed `OriginalSpiSource` requirements retain the original native layouts and peer links. Original buffer producers, resources, paired dispatch, program selection and pass scheduling remain unfulfilled; the controlled reader and default adapter do not admit this route.

The offline original dependency graph has a final bounded SPS route for independent owners and owners with complete stored local or external dependencies after the existing rules reject. Previously successful rules keep their outputs. Local owners first use the existing structural closure rule; a rejection restores the exact original candidate before the SPS attempt. Every descendant must already have completely converted, and the original ordered PPtrs and fallback labels remain intact. Parsed dependency execution remains unsupported. The route requires the genuine graph capability and unchanged dependency validation; it cannot supply a missing fallback owner or resolve a label by name. The default bundle converter does not invoke it.

Each original VS/PS stage needs complete, unambiguous MONO/SPS pairs with matching shader model, hardware tier and features. Every stage pairing permitted by the shared global/local keyword domains must pass the existing compiled static-link proof. Existing SPI, multiview, object/procedural instancing, structured resources, custom constant-buffer structs and other stages remain unsupported. Source MONO compatibility bytecode stays exact, while genuine SPS eye adaptations cover the owner.

Exactly repeated selectors share qualification only when their complete serialized record and original envelope bytes match. Every authored occurrence remains present and receives its own appended compatibility record. Conflicting duplicate metadata, models, tiers, features or envelopes reject. A validated scalar `SV_IsFrontFace` input comes from the rasterizer and needs no vertex output; every consumed ordinary varying still requires its compatible written original producer. The separate `ValidateOriginalSourceStaticLink` proof can retain structured loops verbatim while taking no varying definitions from their bodies. Each consumed varying must be definitely written outside every loop, intersecting both paths of each IF, before the sole final return. This proves definitions on completed paths; it neither proves loop termination nor supplies native execution. Existing static and particle link entry points keep their acyclic output-write guards. See the [D3D11 pixel shader input contract](https://learn.microsoft.com/en-us/windows/win32/direct3d11/pixel-shader-stage).

Shared material-property readers accept byte-identical repeated declarations across qualified schemas. They also accept equivalent declarations whose descriptions or `HideInInspector` flag differ when their attributes match. Lookup preserves every stored occurrence, field and order. Qualification does not depend on the property name. All other flags, types, defaults and texture metadata must match.

Whole-source routes additionally retain declarations with differing Inspector attributes across recognized property schemas. Ordinary lookup returns an unsupported result for these differences so the whole-source route can qualify them. Every original serialized occurrence and authored attribute remains unchanged; no drawer or keyword behavior is inferred. Conflicting rendering fields and malformed records still reject. Unity defines `HideInInspector` as bit 0 of its [serialized property flags](https://github.com/Unity-Technologies/UnityCsReference/blob/2019.4/Runtime/Export/Shaders/ShaderProperties.cs); only that flag is exempt from rendering-field equality.

The route retains native group names, sizes, fields, padding, texture dimensions, sampler bindings and arithmetic. It leaves `StereoBuffer` null and stereo mappings empty: original `UnityStereoGlobals` addresses and declarations, including its 1,088-byte extent and packed scale/offset, stay intact. Only direct scalar-x reads from an exclusive sixteen-byte singleton Int32 `unity_StereoEyeIndex` group become the SPI eye. Every other original instruction and resource address is checked for preservation. Original envelopes, records, pass trees, capabilities and selectors stay present; compatibility records are appended.

The existing raw source route rejects consumed original pixel `SV_Position.x/y`. A separate route preserves those original operands and appends a fresh UInt32 `SV_ViewportArrayIndex=eye` alongside the proved render-target layer output. Viewport routing applies to the proved linked SPS stage component when one of its fragment programs consumes pixel x/y; unrelated components keep ordinary layer routing. It requires one qualified final exit, matching physical-instance parity, all original stage links and at least one genuinely consumed SPS pixel x/y input in the owner. Mandatory `UnadmittedOriginalSourceViewport` and typed `OriginalSpsSource.RoutesOriginalSourceViewports` require the exact two original native viewports, including their packed origins, extents, depth, scissor, sample mapping and eye association. No viewport values or producer are inferred; the default adapter rejects these obligations. The raw contract requires the original per-eye pixel extent, derivative/sample footprint, depth convention, packed resources and exact source-eye/draw association, including fields outside stereo globals. All paired source non-eye buffer bits (including padding), resource views and samplers must be identical; a differing source input makes this shared SPI draw unavailable. Only the adapted singleton eye word is exempt from that pair equality. The route supplies no host camera defaults. Authored projected packed coordinates keep their original math and original source resource contract. The specialized source Bool32 adaptation proofs remain limited to exact `2018.1.6f1` and `2019.3.15f1` Meta controls and the measured panoramic scalar `_MirrorOnBack` field; unchanged raw buffer retention follows the separate layout contract above. Source Meta controls require the measured tier-3 stage (SM4/SM5 at exact `2018.1.6f1`, SM4 at exact `2019.3.15f1`), the unchanged 48-byte `UnityMetaPass` group with its sole four-word control vector at byte 0 (vertex) or 16 (fragment), and the original ordered direct MOVC x/y reads. The exact 2019 Meta qualification uses its verified 201806140 envelope/schema and sole authored `LightMode=Meta` tag; the matching official source declares the same bool4 controls and ordered x/y branches. The exact 2018 SM5 route uses an explicit source-model proof with the same direct declaration extent and ordered unmodified MOVC x/y conditions. The existing four-argument SM4 proof remains restricted to SM4; neither proof changes compiled control arithmetic or Boolean bits. This whole-source proof does not require a lighting-family alias; all original material math, selectors and other native groups remain intact. The panoramic route requires its original 112-byte Globals layout, authored property types and one direct scalar-z MOVC condition at byte 88. It retains the whole original group and all Boolean bits; no generic type-2 binding or numeric Boolean conversion is added. Original MONO declarations of `unity_StereoEyeIndex` remain ordinary native source data and bytecode; only SPS records adapt the qualified singleton eye word.

A separate original tessellation route qualifies only the measured SM5 tier-3 schemas at `2018.1.6f1`, `2019.3.1f1`, `2019.3.5f1` and `2019.3.15f1`. It proves the complete VS→HS→DS→PS chain and every patch-constant link. Hull programs require three input/output control points, triangle domain, fractional-odd partitioning, clockwise output and the documented implicit same-count control-point passthrough. Each original fork/join phase is validated independently; the bounded indexed fork path proves its original UInt32 invocation/index arithmetic and preserves all phase counts, index ranges, patch fields and tessfactors. A fresh UInt32 control-point carrier receives `SV_InstanceID & 1` in VS. Only proved singleton Int32 eye reads in HS/DS consume control point zero's carrier; DS writes the final render-target layer. Original MONO bytes, native extents/relative addresses, shader math, pass/capture trees, selectors, dependency roots and fallback data remain intact. `OriginalTessellationSource` records mandatory whole native inputs and complete stage partners. Exact original patch topology, native stage binding/execution, consistent per-patch physical-instance/eye delivery and Domain array-index device capability remain unfulfilled. Consumed pixel x/y, unsupported stage/model/phase paths and resource relocation remain rejected. The default adapter rejects every tessellation source requirement, including with a generic native provider; no runtime or visual parity is established. The exact `2018.1.6f1` Meta pass also retains its 48-byte `UnityMetaPass` group with the sole four-word Bool32 vertex control at byte 0 in Domain, or fragment control at byte 16 in PS. Only the original ordered direct MOVC xxxx/yyyy reads qualify; Hull/vertex Bool32, other schemas, layouts and use patterns remain rejected. All four raw control words and group padding remain mandatory unfulfilled native data; no Boolean conversion or baking defaults are inferred.

Every appended stage carries mandatory typed `UnadmittedOriginalSpsSourceData` requirements through `OriginalSpsSource`, recording whole native layouts, texture/inline sampler slots and validated original stage links. Original pass selection, capture side effects, source producers, values and native delivery remain unfulfilled. These requirements reject default adapter registration even with a generic native provider; offline artifacts do not establish runtime or visual parity.

A separate final graph attempt preserves genuinely declared and consumed UInt32 scalar-x `SV_VertexID` after the other source routes reject. It keeps the original IA declaration, signature, every ID read and original UInt32 scalar vertex output; an unread UInt32 consumer carrier needs its exact written source producer. The ordinary Core and source entry points retain their consumed-ID rejection. Typed `OriginalSpsSource.VertexId` requires the exact original native topology, indexed/nonindexed mode, vertex/index buffers, format, counts and start/base parameters, complete IA ID sequence and its association with vertex data to repeat for both paired instances. These facts and delivery remain unfulfilled, with mandatory source-data rejection even for generic providers. Source-eye draws with differing ID or vertex-data associations cannot share this SPI draw.

The separately qualified procedural source route retains the original structured particle SRV, stride, fields, index and base-instance arithmetic. Ordinary feature names are opaque selector identities; complete metadata/envelope, MONO/SPS cohort, resource and stage-link proofs qualify them instead of a feature-name allowlist. Reserved stereo and instancing mode guards remain enforced. PREPASSBASE and PREPASSFINAL roles retain explicit unfulfilled source target/encoding and scheduling requirements. Physical instance `P` selects eye `P & 1` and logical source instance `P >> 1`. Each qualified VS routes layer to that eye; only selector-linked components with a genuine consumed fragment `SV_Position` x/y read also route viewport. Static camera cohorts do not acquire a viewport-array requirement merely because their owner also contains procedural variants. Original structured loads, resource slots, captures, material arithmetic and selectors remain intact. `OriginalSpsSource.ProceduralParticle` records the measured input contract. Its source buffers, draw pairing, native viewport array, capture producers and pass scheduling remain mandatory unfulfilled obligations, with no runtime admission. Optional fields compose within an already qualified material or native buffer name and byte size when every retained field has the exact qualified name, offset, numeric type, dimensions and array count. Unique names, nonoverlapping occupancy, alignment and bounds remain mandatory; new fields, offsets, types and group sizes still reject. Composition supplies no new field tuple or native producer. The same core viewport proof supports both raw and procedural source routes. At exact `2019.3.15f1`, the measured unlit distortion fragment subsets retain `$Globals` at 176 bytes with `_Color` float4 at byte 80 and `_DistortionBlend` Float32 scalar at byte 168, or 208 bytes with those fields at bytes 112 and 200. Their whole original native groups, padding and arithmetic remain intact; these layouts supply no native producer. Exact `2019.3.1f1` particle schemas share the version-matched official instancing source with `2019.3.2f1`; retained `_ALPHAMODULATE_ON` and `_COLOROVERLAY_ON` variants still need every closed original layout, index, resource, selector-pair and program proof. No arithmetic or capability is replaced.

When the procedural source route would exceed the existing physical-program limit, it shares only byte-identical complete encoded compatibility envelopes in deterministic first-occurrence order. The original program prefix and every appended metadata record, stage report and source obligation remain distinct and preserved. `OriginalSpsSource.CompatibilityOccurrence` binds each occurrence to its absolute physical program index, full pass/stage record position and complete record SHA-256. Missing, mixed, duplicate or inconsistent associations reject. Sharing supplies no native producer or runtime admission. Outputs below the limit retain their existing positional representation.

The particle owner uses complete recognized nonplayer storage, material fields and executable pass order rather than an Editor-version list. Preserved programless passes retain every stored byte and receive explicit unfulfilled pass-selection and scheduling obligations; no discard or no-op executable is inferred. The original shadow structured-read contract is chosen only when exactly one of the two existing complete compiled proofs succeeds: transform bytes 0–47, or those bytes plus the Float32 animation-frame value at byte 52. Neither or both succeeding rejects. The known `201802150` particle envelope still requires its exact resource metadata and binding round trip. Capture, particle resources, draw ownership and native delivery remain unfulfilled.

The separate whole-source ordinary-instance route retains native group names, complete interleaved fields, every source record and feature selector, and unchanged material, lighting, resource and packed-screen arithmetic. It qualifies exact two-element matrix,112-byte SH/occlusion and authored16-byte scalar arrays from original metadata and compiled read/index proofs. Original vertex `V` becomes `P >> 1` before unchanged `V+B` arithmetic; the flat fragment carrier remains logical `V`. Every pairing permitted by shared global/local keyword domains is checked. Only linked SPI stage components with a genuine consumed pixel `SV_Position` x/y read write both source viewport and layer eye. Components without such reads retain layer routing without an unnecessary viewport-array requirement; consumed original pixel coordinates still require the mandatory exact native viewport contract. `UnadmittedOriginalInstanceSourceData` carries typed `OriginalInstanceSource` layouts, native resources and proved links; original producers, bounds, paired draw delivery and all non-eye source bits remain mandatory unfulfilled requirements. Generic providers and default adapter admission remain closed. Unknown member layouts, unproved stage links and cyclic instance-address definitions reject. A measured fragment SH/occlusion profile may retain loops only when no array read occurs inside them and no loop write alters any array-address index lane; the ordinary public plans keep their original acyclic guard. A separately measured vertex with no original instance/base input can retain fixed object element0: its fresh physical input supplies only eye, and no original native draw range or base is inferred.

The ordinary-instance source route qualifies recognized non-player storage from its serialized structure instead of an Editor-version allowlist. A genuinely absent optional procedural-instancing field is accepted only through the certified schema reader; malformed or declared-but-missing values reject. Complete paired cubemap stages retain their original selectors and gain explicit unfulfilled native camera obligations. Meta controls require their exact layout and ordered direct MOVC read proof. Source capability flags remain unchanged, and no missing instance variant is invented.

The original dependency graph has a separate complete SPI pipeline route for VS→GS→PS and VS→HS→DS→GS→PS sources. Every compatible stage tuple must qualify across all shared selector domains, including nonadjacent stages. It retains original stream declarations, primitive topology, patch links, native structures and source records. Every geometry emission must have definite output writes and the same eye; writes from a previous emission do not satisfy the next one. Continuing IF arms join by intersecting proved facts and definite writes and retaining the maximum emission count, after each arm has been checked. This bounds repeated analysis without adding index facts or increasing the proof budget. Recognized player storage retains exact common/variant metadata and mixed program/parameter associations through `Unity2021PipelineSource`. A genuine source chain with no declared original VP bank retains its authored clip/projection/atlas calculations; its physical-instance transfer and same-eye layer at every emission must still qualify. Other paired camera fields, such as camera position used for lighting, keep their complete same-eye address proof. This does not establish camera independence or assign a new camera, render target or pass role. The existing flat original-SPI route retains its separate VP requirement. Native primitive IDs remain opaque shader inputs and cannot establish an eye or object index. An implicit-passthrough hull with an authenticated static first-eye camera read can receive a separately reported paired-source correction: complete field and instruction correspondence is required, each affected fork/join phase derives parity from its original physical control-point carrier, and the resulting full pipeline must qualify. Original phases, patch data and source programs remain intact. Complete source qualification still supplies no native stage dispatch or runtime admission.

Mixed flat passes in that pipeline route can retain exact native-free MONO/SPI source pairs. Both original bodies, models, selectors and envelopes must correspond, with no original input signature or native buffer/resource binding. The existing original-bank converter adds eye, layer and viewport routing only to compatibility copies, and every generated VS→PS link must qualify. A constant output is not treated as discard or a no-op; the original pass, clip coordinates, targets and scheduling retain their own obligations.

An internal complete-cohort SPI fragment route can preserve opaque original stereo-buffer addresses under `OriginalConstantBufferViews`. It retains the exact original address and complete native view semantics, including identity, origin, visible extent, null and out-of-bounds behavior, accessible bits, padding and lifetime. A nonempty complete strict original SPI vertex cohort and every stage link remain mandatory. The opaque read establishes no eye, instance, bounded index or same-eye camera fact; other proved eye reads keep their strict proof. Public standalone proofs remain strict. Independent replay authenticates each read and the original subshader partition, pass state and complete recorded additions. Native view delivery remains unsupplied, and both diagnostic readers reject kind or typed view requirements before loading an artifact or inspecting a tree.

The flat original 2021 and complete-pipeline source proofs share one predicate for an authored symmetric camera-position sum that consumes both canonical eye positions directly in one unchanged ADD. The complete typed pair, identical swizzle/read footprint and unmodified operands must qualify; duplicate rows, unrelated fields and other direct paired reads remain rejected. The result grants no eye or native-index fact, and both original camera values remain required. Stream-zero CUT retains primitive termination; EMITTHENCUT performs the same checked emission and output invalidation as EMIT before ending the primitive. Stream declarations and native primitive assembly remain unchanged.

The complete-pipeline interpreter also qualifies an exhaustive terminal pixel SWITCH when each independently checked arm returns or discards before the next label. DEFAULT is required, shared empty labels are allowed, and ordinary returns require definite outputs. Native index facts cannot leak between arms. The separate opaque pixel SWITCH route keeps its stricter no-return-in-switch contract.

The graph has a separate internal source-control proof for complete VS→PS and VS→GS→PS tuples. It retains a canonical consumed UInt32 scalar `SV_VertexID` as an opaque draw value; it supplies no eye, instance or address-bound fact. Structured SWITCH uses exact 32-bit labels, checks every possible arm and the no-default edge, and preserves nearest-loop/switch control transfers. A separately authenticated leading uniform hidden branch needs either a complete literal positive-zero-W final vertex position with native clipping, or a matching geometry guard that returns before input reads or emission. The visible paths still require complete routing and stage-link proofs. Existing strict public validators retain their earlier contracts.

Complete source-control VS→PS tuples can retain consumed pixel `SV_POSITION.x/y` and unchanged typed Texture3D loads through an explicit source-viewport contract. The original vertex must use implicit viewport zero. MONO remains unchanged; SPI adds only a fresh `SV_ViewportArrayIndex = SV_InstanceID & 1` output before the original executable prologue. The target viewport selected by that parity must reproduce original viewport zero for the corresponding source draw/context, including origin, extent, depth, scissor and sampling. No original viewport-one value or native provider is inferred. Independent replay reconstructs the complete generated bytes before shifting an authenticated original hidden-exit witness, and checks every compatible source tuple and selector combination. Original layer routing, clipping, texture coordinates, mip, resources and pass state remain intact. Both diagnostic readers reject the enclosing kind or typed source-control requirement; native viewport values and execution remain unadmitted.

`OriginalTessellationSource.SourceControl` records original tuples, stage records, envelopes, program identities and hidden-branch instructions. Its guard correspondences retain each stage's own complete typed buffer layout and binding register. Only independently authenticated direct scalar Int32 fields with matching semantic, offset, extent and predicate can be linked. This does not establish equal values: the consumer must prove identical raw guard words and uniform lifetime across the original and compatibility stage bindings on every draw. Original IA/draw, clipping, viewport, state and scheduling requirements remain unfulfilled. Both diagnostic readers reject the `UnadmittedOriginalPipelineSourceControl` kind and independently present typed descriptor before native inspection or artifact loading.

A separate source-qualified geometry proof models the [D3D11 declared output limit](https://learn.microsoft.com/en-us/windows/win32/direct3dhlsl/dcl-maxoutputvertexcount): the Nth vertex is emitted and that invocation then ends. It preserves exact emission-count partitions at joins, validates all reads and outputs through the Nth emission, and retains the original limit, stream-zero topology and strip completion. CUT does not reset the count. Global resource/instruction checks, finite proof budgets and target output-scalar capacity still apply. The paired-static MONO/SPI geometry converter can compose this proof with its exact native-field and complete-stage correspondence; fresh generated eye routing never becomes a claim of original instance provenance. `PairedStaticGeometryCorrection.DeclaredLimitTermination` is omitted for the existing strict path. The paired-static declared-limit copy adds a fresh invocation-wide UInt32 counter initialized before original control flow. After every stream-zero EMIT it increments, compares with the unchanged authored N, and conditionally returns. CUT never resets it. An independent guard scan checks every emission, the fresh private registers and the absence of other counter reads/writes; complete paired-stage replay authenticates the original and generated DXBC hashes. `DeclaredLimitTermination.TargetHasExplicitInvocationTermination` records this proof. The strict public paired-static route is unchanged. The separate source-control contract still requires target invocation-termination semantics; a Vulkan output-capacity declaration alone is insufficient. Source D3D11 semantics, original strip completion, native producers and draw services remain required; no general runtime admission is supplied.

`OriginalDependencyConversionOptions.AllowOriginalSpiLayerParityRepair` is a separate default-false behavior opt-in. After strict routes reject, a complete original SPI cohort may derive a vertex copy that replaces its sole unconditional literal-zero rasterizer-layer write with genuine physical-instance parity. Every return must pass that write, and every compatible unchanged fragment must leave the affected layer input unobserved. All other instructions, opaque SPI headers, native bindings, original MONO/SPI programs and pass state stay intact. `OriginalSpiSource.LayerParityRepair` records the exact original/replacement words and complete source/consumer identities; it explicitly disclaims source equivalence. Both preparation and final preservation independently require copied request approval and reproduce the repair. No MONO source-family replacement, new viewport or native bank is introduced. Native layer capability, original draws/bindings and delivery remain unsupplied; both diagnostic readers reject kind or typed repair requirements before loading or inspecting artifacts.

`OriginalDependencyConversionOptions.AllowOriginalSpiTwoElementArrayBoundsRepair` defaults to false. Explicit approval permits a separate derivative for a source-proved two-element camera-position lookup whose raw derivative bits can address outside the array. Raw selectors 0 and 1 retain their original Float32 payloads; every other selector supplies positive zero. This deliberately changes negative-NaN wrap reads into unrelated buffer rows. It does not substitute the physical eye. All original programs remain retained, and `OriginalSpiSource.ArrayBoundsRepair` records exact source/generated words and complete companion identities. Preparation, imported-artifact validation and final release must independently replay the repair and require the copied approval. This compatibility choice does not itself admit native rendering; the Unity adapter's separate paired-camera family supplies its controlled current-input route.

`OriginalDependencyConversionOptions.AllowTessellationPointTopologyApproximation` defaults to false. An explicit opt-in permits a separately reported hull derivative only when its stored triangle output contradicts a downstream point-input geometry stage and the repaired complete pipeline qualifies. Original programs remain unchanged. `TopologyApproximation` records the changed token and original/generated hashes; geometry density and placement may change. The default path continues to reject this source contradiction.

The ordinary whole-source route can also derive array layouts from `OriginalInstanceArrayMetadata` and `D3D11OriginalInstanceMetadataContract.Describe`. Two original elements, their byte stride and every Float32 member range establish occupied lanes; checked original declarations and instructions establish the exact read masks. Authored scalar, vector and color members require matching property types, and generated texture transforms require their original texture property. Native object matrices, LOD fade and SH members retain their existing semantic/type checks. Core independently proves the original `V+B` reaching definition, positive constant row-stride arithmetic, every relative read and stage carrier; unused fields and padding remain original words. `MetadataDerived` is appended at enum value 23; the old constructor cannot grant this route without the metadata/program proof. This path admits no native producer or draw, loops, procedural instances or tessellation. Existing fixed-element, measured loop and MONO instance-bank contracts retain their original qualification.

The same source contract also qualifies measured two-element 144-byte matrix/LOD elements: ObjectToWorld at byte 0, WorldToObject at byte 64 and native Float32 LODFade.xy at byte 128, preserving both words and all padding. Authored 80-byte elements retain two texture ST vectors, a Color vector and six scalar controls at their original offsets; a separate 32-byte element retains Color and texture ST. Texture transforms require the original texture property ownership. Compiled member masks, declaration prefixes, packed per-lane stride arithmetic and complete index lifetimes are proved; no original array, address calculation or material value is replaced. Whole owners still require every source stage, selector and link to qualify.

A fragment that has no original instance input, carrier, base or array keeps the ordinary fragment plan and control-flow proof, including its original early returns. Its matching ordinary-instance vertex still proves all original index definitions and every consumed varying write, and may not transfer an unused instance carrier. The separate `ValidateOriginalVertexInstanceStaticFragmentLink` entry checks this measured pairing; existing static and instance link entry points retain their original guards. Original selectors, native data and paired draw delivery remain mandatory source obligations.

The separate exact `2019.3.15f1` MONO instance-bank route qualifies the measured four-program static/instance VS/PS layout, original two-element object and Color/texture-transform arrays, and original 2D texture view. `D3D11MonoToSpiRetargeter.ConvertOriginalVertexInstanceBank` retains the proved logical instance/base arithmetic while routing one complete 368-byte `UnityPerFrame` group through adjacent 23-row source-eye banks; the existing `ConvertOriginalBanks` entry still excludes instance contracts. Original VP rows17–20 select the same-eye bank, and the generated VS writes viewport and layer eye. Mandatory typed `OriginalMonoInstanceBank` requires all original native words and padding, identical paired unbanked groups and resources, original instance bounds/draw ownership, exact source viewports and OPTIONS3 capability. The graph-only retry preserves every original program, selector, property, resource and pass; it supplies no producer, host matrices, inferred values or runtime admission.

A subsequent structural fallback handles recognized non-player local-keyword storage with one ordinary view-camera pass. `D3D11MonoToSpiRetargeter.ConvertOriginalInstanceBanks` banks complete flat source groups in both vertex and fragment stages, retaining proved original instance arrays and the base group unchanged. Every banked read must be static; complete metadata, model/tier/selectors, original source links and generated eye links must validate. Genuine instance selectors retain their original logical instance/base arithmetic. A capability flag without stored instance selectors does not create authored instance variants. Typed `OriginalMonoInstanceBank` remains mandatory per bank, with complete source-eye words and padding, identical paired unbanked groups/resources, original geometry/draw bounds and viewport ownership. This adds no native provider or runtime admission. Earlier successful routes and the existing Core entries retain their contracts and output bytes.

Player storage also supports genuine MONO-to-SPI derivatives when no stored SPI program exists for a required feature cohort. Complete original common/variant metadata establishes raw native bank extents and field occupancy. Every original program, parameter entry, bucket and selector remains unchanged; only proved derivative occurrences are appended. Missing SPI occurrences can be derived only from their actual matching MONO source, with complete generated peer links. `Unity2021MonoSource` records the bank and source associations; a generic native provider does not admit this path.

The separate flat-source fallback accepts recognized eight- or twelve-byte nonplayer storage, including older global-keyword MONO programs, after previous source routes reject. It uses `ConvertOriginalBanks` only when actual selectors, metadata and compiled instructions prove there is no original instance/base/array mechanism. Each retained view-camera or vertex-lighting pass needs complete source and generated links; capture passes remain unchanged with explicit unfulfilled ownership. Passes are bounded by existing program/resource limits, without a four-pass example limit. Every original program, property, selector, pass tag and state is retained. Per-bank native words and pass-indexed draw/capture requirements remain unfulfilled; no missing SPS source record, lighting interpretation or native producer is supplied. The existing ordinary-instance route keeps its one-pass contract.

The subsequent whole-source fallback qualifies every retained subshader and pass separately. It supports matched flat or genuinely instanced MONO stages, with original source links and generated eye links for every stored selector. ForwardAdd, ShadowCaster, Deferred and Meta keep their original state, order and source data contracts; deferred targets, source pass scheduling and native input delivery remain unfulfilled. Capture records remain unchanged. The measured Meta Bool32 group is selected by recognized nonplayer storage, its unique Meta role, exact layout and compiled control proof, without an Editor-version gate. All control words and padding retain their original bits. Existing successful ordinary and flat-source routes keep their outputs.

The original 2021 source route preserves an instancing capability flag even when its stored cohort has no `INSTANCING_ON` selector. Actual instance selectors still require that capability and the independent compiled base/array/interface proofs. No missing variant is generated from a flag. Qualified ForwardAdd cohorts retain every original light and buffer value and carry an explicit unfulfilled additive-light draw requirement.

Direct `SV_IsFrontFace` operands can replicate their scalar x component across consumed lanes. The complete active read mask must be x, the operand must be unmodified, and the existing MOVC/AND/scalar-UTOF restrictions still apply. Original operand bytes, including inactive swizzles, remain unchanged.

Known nonplayer storage can contain a canonical four-byte zero-entry table when every stage record is absent, including fallback-only and programless pass metadata. Validation recognizes this absence without creating an executable or assuming discard behavior. Executable conversion reports this canonical absence as unsupported missing executable data. Empty tables with stored records or trailing bytes still fail validation. Missing source remains unconverted, and program-count capacity errors identify a converter budget separately from malformed table data.

When fresh constant-buffer slots cannot hold all generated eye banks, the original-bank route can reuse a fully banked source slot in the appended SPI program. It retains the original program unchanged. Complete source-read and declaration proofs must show that every affected read moves into its bounded eye bank and that the source slot is not a live instance-base or object-array group. The generated declaration, metadata and envelope then describe the same doubled bank. Fresh-slot outputs remain unchanged when they fit. `MonoOriginalBufferBank.ReuseSourceSlot` explicitly requests this strategy; it does not increase the D3D11 slot limit or fulfill native buffer delivery.

The original MONO particle route derives complete static/procedural and depth/cube or soft cohorts from the records actually stored in recognized nonplayer twelve-byte tables. It does not require a particular Editor version, example variant count or program-bank order. Every record keeps its exact parameter, resource, channel and compiled-access proofs. Cross-stage keyword selection uses distinct global and local sets with a unique matching partner; each stage retains its original keyword order. Missing features are not synthesized. Capture, native particle resources, shadow draws and camera delivery remain unfulfilled.

Projected native-field conversion retains every original cohort when non-instanced variants can use typed current-camera fields. The complete existing original-bank source proof still runs. It also accepts a fully typed graph; an opaque component is not required. Proven non-instanced linked components receive typed derivatives. Instanced components and unsupported deferred/shadow components keep their opaque derivatives and original producer requirements. Every stage in a connected component must qualify before any stage commits; at least one primary-camera component must qualify. `NativeMonoCohortData` associates each added occurrence with complete original/added record and program hashes, selectors, stage and linked original indices. A reader must validate full coverage before selecting a supported non-instanced cohort. This is neither a raw-bank provider nor permission to discard unsupported variants. Unsupported qualification resets the candidate before the existing fallback; malformed or changed source data remains fatal.

The graph-owned mixed-group route also retains complete Float32 `$Globals` groups containing both authored and unexposed fields. Every source field, binding, padding word and Material/global precedence remains native-owned; no value is reconstructed. Typed MONO cohorts can compose this retention with the existing camera-field rewrite only after complete channel and opposite-stage proofs. The signature-only route may preserve separately stored SPS records without appending replacements for them. Their original programs, selectors and input obligations remain intact. Appended MONO records retain their own source indices and hashes; the reader must validate both disjoint source sets and the complete original prefix. A retained SPS row cannot stand in for an appended stage or grant its original instance, camera or resource producer. Unsupported qualification restores the original candidate before fallback.

Flat SPI records that actually contain static first-eye vertex or pixel code have a separate paired-source route. The complete MONO and SPI programs must match after only proved native field/address mappings; signatures, resources, opaque chunks and original envelopes remain independently preserved. The derivative adds physical parity, eye-indexed VP/camera reads, layer output and required viewport routing. Both stages retain their own source identities and generated same-eye links. Qualified native projection, view and camera-to-world mappings preserve shader-owned immediate constant buffers and their zero-on-out-of-range behavior. Rewritten instructions preserve extension words and instruction flags; matching source ADD operand exchange is allowed only as a complete pair comparison, while the derivative retains original SPI operand order. A retained unused vertex instance-signature tail or pixel layer-signature tail can be activated only when its declaration and reads are completely absent from the original code. The tail must be the last canonical scalar UInt32 input at the next register. Genuine SPI guards remain unchanged. `OriginalSpiSourceData.StaticFirstEye` records both source identities and the generated contract; native source buffers, paired non-eye inputs, dispatch, viewport/depth state and admission remain unfulfilled.

Stored stereo selectors with entirely static code have a separate graph fallback when every complete MONO/SPI stage pair matches after exact typed native address associations. This does not require a projection matrix or infer an offscreen role. Identical native groups remain associated exactly; the canonical 144-byte MONO and 128-byte stereo `UnityPerCamera` layouts may differ only by their exact vector offsets. Existing eye/instance mechanisms, unpaired selectors, unknown layout changes, altered arithmetic and unmatched resources reject. Compatibility MONO copies retain their original code; compatibility SPI copies use complete per-eye raw native banks and proved parity, layer and vertex viewport routing. Original records, programs, pass state and resource identities stay intact. `OriginalStaticStereoSource` reports both source modes, all stage partners and bank bindings. The consumer still supplies exact source-eye data, viewport/depth/stencil conventions, pass scheduling and device capabilities; this is not runtime admission.

A separate `OriginalSpiSourceData.CameraPosition` derivative handles a genuine SPI fragment that already uses a physical instance carrier and dynamic stereo matrices but reads a fixed first-eye camera-position vector. Complete MONO/SPI metadata and every compatible original vertex must qualify. Only that canonical vector read gains a private `P & 1` index; existing matrix addressing, object uses, instructions and signatures remain unchanged. The descriptor retains both original identities and the generated identity. This does not supply the game camera data or admit native execution.

Static paired pixel qualification also permits multiple original returns when complete control-flow correspondence and definite outputs at every return are proved. An undeclared, unconsumed packed front-face signature lane can be projected away for comparison only; the derivative restores the exact original interface and activates the identified unused layer lane. Vertex exit restrictions remain unchanged.

The original 2021 native layout recognizes the exact `unity_WorldTransformParams` Float32 vector in the 176-byte object group, including the sign-only form whose matrices reside in the independently proved object array. The known two-element `UnityInstancing_PerDraw2` lighting array contains seven Float32 spherical-harmonic vectors per element. Complete field, base, stride, access and stage-link proofs still apply; every original word and padding bit is retained. These roles add no producer, resource approximation or native admission.

The original-source SM4 pixel proof can retain balanced loops when native buffer reads inside them are static. At each loop entry it discards index facts for every temporary lane written anywhere in that loop, including nested branches and both destinations of an instruction. Only untouched entry facts survive the loop; facts produced inside it do not escape. Relative native reads outside loops still need the complete existing eye, field, stride and bounds proof. Base-buffer reads inside loops, unsupported system semantics and unproved relative addresses remain rejected. Original bytecode and accepted acyclic outputs remain unchanged.

For the legacy combined-keyword Standard lighting layout, a separately owned ordinary draw can leave complex stereo-cubemap selectors in the original program table. Each excluded vertex or fragment selector needs a matching ordinary selector with the same eye, features, hardware tier and shader model. The converter records `RetainedStereoCubemapSelection` for each affected pass. These original programs have no appended cubemap equivalent and cannot supply a cubemap draw. Only a separately proved ordinary projection may use the converted variants.

Complete authored cubemap-selector cohorts can pass the original SPS route without changing their camera calculations or selectors. Cubemap faces, targets, cameras, resources and scheduling remain explicit unfulfilled native obligations. The original SPI route can retain ordinary instance arrays through the existing typed `OriginalInstanceSourceData` companion requirement; flat groups remain in `OriginalSpiSourceData`. Every stored MONO/SPS/SPI stage and producer link must qualify, including the original base, array members and physical-to-logical instance calculation. Failed instance vertices, object-consuming fragments and procedural programs cannot fall through to the static first-eye route. An ordinary instancing fragment with no native base, object-array or structured input can use that route only after complete MONO/SPI pair qualification, proof that any flat object carrier in either original is unconsumed, and full links from its corrected program to the proved stereo vertices.

`D3D11OriginalSignatureOnlyInstanceSource` qualifies a canonical unused instance-signature tail for fixed element-zero object sources. The complete source must have no declaration or executable read of that tail. Existing fixed-array, resource and stage-link proofs run with only that inert signature entry projected away; the derivative restores the original input-signature bytes with the tail activated solely for physical eye parity. The derivative retains original object-array reads and selection under the existing bank proof. Retained SPS records keep their original native obligations through `OriginalInstanceSourceData`, without claiming generated viewport routing. Each derivative requires a proved generated opposite-stage partner; original-source links are tracked separately. Untouched SPS groups use the existing whole raw-group preservation contract: original relative eye-index and out-of-bounds behavior remain unchanged, with source delivery unfulfilled. This supplies no new lane-subset or eye-range proof. Converted MONO groups and instance arrays retain their stricter metadata access proofs. Existing consumed-instance entry points retain their guards.

Standalone conversion can also preserve a flat named capture followed by one vertex/fragment pass with paired MONO and SPI records and no SPS selector. The converter checks the complete target program pairs before appending compatibility records. It retains the capture name, pass order and original programs. A shader with external declarations still requires the authored-primary route to preserve those declarations and record the selection obligation. This path grants neither layer repair nor array-index repair.

An `UnadmittedOriginalSpiCapture` requirement means the capture still needs a runtime producer and a compatible camera resource. Conversion alone does not authorize drawing. A verified stock URP material can provide a degraded result when the original capture cannot run.

The original flat SPI route also qualifies SM5 vertex/pixel programs with complete instruction and native-layout proofs. Envelope GPU types must still match their token models. BFI requires its SM5 operand/control contract; a proved insertion of the physical instance input’s low bit into a zero base derives an eye stride from the original bit offset and must satisfy the existing metadata and bounds checks. `PreserveWithUnobservedCarrier` separately permits an unobserved flat-carrier origin only after strict fragment and interface proofs for the complete supplied compatible cohort. The whole-source rule enumerates every compatible partner and records its linked program IDs and unfulfilled selection obligation. Packed layer lanes and consumed carriers retain their original proofs. Native buffer composition, including conflicting stage extents, remains a separate delivery requirement.

The original-source graph routes retain validated programless `UsePass` references byte for byte and report unresolved target/pass selection and native scheduling. They neither reconstruct the referenced pass nor treat an empty reference as a draw. Player common-buffer metadata may describe an aligned prefix of its variant buffer; both extents, complete typed fields and compiled read bounds remain independently checked.

Typed instance-array metadata permits opaque pixel loops only when native base/array reads remain outside those loops and required outputs are definitely written at every return. Whole-source validation separately proves every index. Fixed-address fragment arrays retain their full typed storage without inventing a base or instance producer: every array read/declaration must be static and an optional instance carrier must be unconsumed. `OriginalInstanceArrayBinding.UsesStaticIndices` distinguishes this descriptor; Json.NET omits its default false value, while other serializers may expose the additive property.

Structured `CONTINUE` inside those pixel loops retains its original loop target and cannot establish descriptor facts or exit outputs. Separately, original-source camera-bank reads inside a pixel loop must pass the existing same-eye, stride, field, component and declaration-bound checks after loop-written facts are invalidated and branch facts intersected. Native base and object-instance arrays remain excluded from loops. The player layout recognizes exact original inverse-projection and camera-to-world Float32 4×4[2] banks at bytes 640 and 896 in the 1088-byte stereo group; their complete storage and original addressing remain intact. The same player camera layout retains `_ScreenParams` as an original Float32 vector4 at byte 80 in the 128-byte stereo group or byte 96 in the 144-byte mono group. It also retains the canonical `unity_DeltaTime` Float32 vector4 at byte 48 in either group, with the existing common/variant extent checks.

Stored procedural SPI variants use the complete original stage/selector proof with their exact readonly particle SRV, compiled 56-byte stride, native Int32 base and retained record layout. Original static, ordinary-instance, MONO and SPS records remain intact. This route supplies no particle producer or native draw. `PreserveWithUnobservedMonoCarrier` adds the MONO counterpart to the existing SPI proof: every compatible original fragment must leave the carrier unused, all output writes and full links must qualify, and standalone carrier validation remains strict.

Original-source preservation accepts a scalar UInt32 `SV_IsFrontFace` in any single signature lane, with matching system semantic, declaration, interpolation and consumed-lane proofs. This retains the original packed interface; it does not change the separate rewritten-front-face operand subset described above.

Legacy signature parsing budgets semantic records separately from register count: packed records may share distinct lanes of the same register. The finite 130-record parsing budget preserves the existing per-element register, type, mask, name and extent checks; stage declarations, lane overlap and producer/consumer links still require their own proofs.

The original 2021 source proof accepts a scalar ordinary `SV_InstanceID` carrier in any one declared lane. Its flat declaration, input facts and copied output must agree on that exact lane; neighboring lanes cannot supply an instance value. The genuine native system instance input remains scalar UInt32 x. Original interface bytes, opposite-stage links and definite-output requirements are preserved.

Original pixel SWITCH bodies retain every original control token. Native-index analysis discards all facts written anywhere inside a switch, and output analysis requires outputs independently of its arms; returns inside an opaque switch reject. SM5 pixel fine derivatives and typed texture extension chains retain exact instruction controls, dimensions and signed offsets after complete resource validation.

Original-source preservation also retains MOV-only accesses to declared shader-local indexable temporary banks. Bank sizes, component masks, static row bounds and the combined temporary budget are checked. Dynamic indices and the original GPU bounds behavior remain unchanged. Loaded values cannot establish native eye or object-index facts, and replacing a temporary with a bank load invalidates its previous fact. Other bank operations remain unsupported.

## Command-line tool and external preview

From the repository root, run the CLI with an original input path and a new destination.

```fish
dotnet run --project ConversionCli -c Release -- input.bundle output.bundle
```

The command does not overwrite files or change an input in place.
It prints the conversion report as JSON.
Add `--add-urp-tags` only when those routing changes are required.

To emit partial output deliberately, add `--allow-partial`:

```fish
dotnet run --project ConversionCli -c Release -- input.bundle partial.bundle --allow-partial
dotnet run --project ConversionCli -c Release -- input.bundle partial-with-tags.bundle --add-urp-tags --allow-partial
```

The two flags work in either order. Unknown or repeated flags are usage errors.
Opt-in reports include `AllowPartialConversion`, `AddUrpTags`, `HasOutput`, `IsPartial`, `ConvertedShaders`, and `PreservedUnconvertedShaders`.
Strict reports retain their previous JSON fields and their relative ordering.
Requirement objects add `DependencyClosure` and `ParsedDependencies` before `Kind`, `ObjectInstancing` after `NativeTexture`, and `InstanceStage` after `ObjectInstancing`.
Each property is null for unrelated requirement kinds. The closure, parsed-dependency and two instancing contracts contain their respective typed descriptors.
`OriginalEmptyPass` follows `OriginalSpsSource` and is null for unrelated requirements. Consumers of exact JSON snapshots must account for these additions. Existing field values, meanings, defaults, and relative ordering remain unchanged.
`OriginalSpsSource.CompatibilityOccurrence` is null for legacy positional reports. Json.NET omits that null through `ShouldSerializeCompatibilityOccurrence`; other serializers may expose an additive null property. Exact JSON consumers must account for their serializer behavior.
`Original2021Source.UnobservedInstanceCarrier` records the complete linked-fragment proof and is false for unchanged strict sources. Core stage plans add optional structured-register/stride fields; existing constructors remain available. `OriginalSpiSource.StaticFirstEye` is null for unchanged genuine-SPI reports. Json.NET omits it through `ShouldSerializeStaticFirstEye`; other serializers may expose an additive null property. The paired-source descriptor and Core plan types are additive public APIs.
`Original2021StaticFirstEyePlan.PairedFields` retains the complete pixel field mapping. Its new single-plan constructor accepts an immutable pixel pair; the existing two-plan vertex constructor keeps its canonical VP contract. `PairedFields` is null for vertex plans and omitted by Json.NET through `ShouldSerializePairedFields`; other serializers may expose the additive null property. Adapter reproduction compares every field association against the stored metadata before reproducing a derivative.
`NumericType` additionally permits `Bool32 = 2` for qualified Meta fields and unchanged offline original-source vector retention. This does not add a runtime binding. `Float32 = 0` and `Int32 = 1` remain unchanged.
This enum addition changes no report property or default. Readers must reject unknown numeric types rather than treating them as floating-point fields.
Exit code `0` means the command wrote a structural candidate, complete or explicitly requested partial output.
Exit code `1` means conversion returned no output. Exit code `2` means a usage or file-access failure.
Partial reports still have `Success: false`. Inspect `IsPartial` and diagnostics before runtime use.

[PreviewMod](../PreviewMod/README.md) is a development consumer for caller-supplied files. The converter and its DLL package ship without the CLI, PreviewMod, community bundles, models, textures or image fixtures.

## Optional conversion measurements

A consuming host can create a request recorder without changing conversion options or results:

```csharp
using var measurements = ShaderConversion.Core.ConversionMeasurements.CreateRequest("request-label");
using (measurements.Activate())
{
    var result = BundleConverter.Convert(input, options, cancellationToken);
}
measurements.Dispose(); // Owner scope ended; this does not join workers or retire native resources.
var snapshot = measurements.Capture();
```

Activation follows `ExecutionContext` into asynchronous workers. Independent requests need separate recorders. Dispose activations and nested ambient spans in stack order on their creating context. Coroutine hosts must activate around each `MoveNext`/`Dispose`, restoring the prior context before yielding; explicit `StartSpan` handles can measure waits across yields. A recorder stores labels, timestamps and counters, never caller buffers or Unity objects. Late workers may finish after owner disposal; join them before taking a final snapshot. Snapshots copy immutable values and can be serialized off-thread without traversing live objects.

Timestamps use the snapshot's `TimestampFrequency`. `EndTimestamp: null` means still active. Scope end does not claim success. Exclusive time subtracts the union of direct-child intervals; overlapping asynchronous spans must not be summed as elapsed request time. Disabled instrumentation creates no scopes, hashes or input snapshots. Enabled recording adds scope/counter synchronization and snapshot/report allocations, which belong in overhead measurements.

Counters describe the instrumented calls and their stated units: DXBC container/signature/shader decoding attempts, structural and selected original-source proofs, selected cohort pairs/associations, archive/serialized-member parses, graph block decompression and member copying, selected identity hashes and complete archive-verification attempts. Attempted expanded bytes are declared bytes submitted to a decoder, not successful output after rejection. These counters are not an exhaustive allocation, copy or hash ledger. Unique complete-program identities and actual peak retained bytes are unavailable; telemetry does not hash or retain programs just to deduplicate counts.

Standalone and dependency-graph conversion reuse successful DXBC parsing facts during each synchronous Shader owner's rule attempts and rewrite verification. The private cache compares every byte of the complete container, code chunk or signature input as appropriate. Checksum reuse requires the complete container bytes. Mutable sections, instructions, nested operands and signatures are copied before they reach another consumer. Contextual proofs, binding plans, failures and runtime admission are still evaluated at their original call sites. Direct Core API calls outside these conversion intervals remain uncached.

Structural planning reuses UI Detail and instancing classifications while the pass's stage records are unchanged. Replacing a stage's records clears these classifications before the next stage. Each variant still gets its own binding plan and occurrence checks.

When authored primary selection needs the archive's reserved tag keys, the converter can read just the tag maps of recognized little-endian Shader objects. It checks the layout and bounds of skipped fields and collects each SubShader's keys before its pass keys. Only a complete read contributes keys. Replaced objects, unsupported layouts and incomplete scans use the full reader. Material overrides still use the full reader.

Ordinary DXBC retargeting and linked tessellation conversion can also reuse successful stage results within the same owner. A hit requires identical input bytes and the same ordered plan, including masks, ranges and instancing contracts. Tessellation also requires the same stage and eye carrier. Each occurrence gets independent program bytes and a separate report for its program index and hashes. Every tessellation tuple still checks its links. Native global remaps and special vertex-ID and double-wide conversions bypass this result cache.

Each input can retain up to eight stage results within the existing owner budget. Further plans run normally. The `dxbc.cache.retarget.*` and `dxbc.cache.tessellation.*` counters distinguish requests, hits, admissions and byte-budget bypasses.

Original2021 link checks can reuse compact source-interface and definite-output-write facts within that same owner. The key compares the complete DXBC bytes and complete ordered immutable stage plan. Source model/signatures/instructions are in those bytes; the fixed intrinsic implementation and its schema/compiler interpretation belong to the loaded Core and owner lifetime. Only strict preservation or a successful public link's fixed vertex-missing-layer/pixel-strict reads can populate these link-only facts. Every pair still checks models, modes, native layer/VP prerequisites, consumed signatures and definite writes. Missing sides run their original vertex-then-pixel reads; special cohort/literal/clipped/view proofs retain their separate paths. Link facts never authorize strict preservation and retain neither decoded Shader nor caller report. Copied signatures, count-sized write maps, keys and full plan metadata are charged to the existing owner cap; a budget bypass preserves uncached support. Import validation starts its own scope. Programs/reports remain fresh caller outputs; this supplies no native selection, draw or resource-view evidence. Optional timing counters distinguish source analyses, decoding and decoded snapshot copying without allocating recorder scopes when disabled.

Each owner releases its cache on success, rejection or cancellation. The cache retains no facts across owners, requests or threads. A conservative managed-storage estimate is capped at 16 MiB per owner; once a fact would exceed that budget, the original uncached operation runs without changing input support or rejection rules. The estimate accounts for cached object/array payloads and record overhead; it is not a measured heap limit. Existing parse/decode/checksum attempt counters count operations actually executed. The `dxbc.cache.*` counters separately record requests, hits, admissions, budget bypasses, entries and estimated admitted/released bytes. Summed admitted bytes describe cumulative work across owners, not a peak working set.

The CLI accepts `--measurements NEW_JSON_FILE` and keeps the existing conversion report on stdout. Its sidecar separates input reading, conversion, report property capture, serialization, stdout writing and artifact file writing. Sidecar serialization/I/O is excluded from its own measurements. Optional sidecar failures are reported on stderr and do not replace the conversion outcome. Managed allocation and GC values are process-wide .NET counters including recorder overhead; working set is one process observation, not a peak, GPU/native allocation count or per-stage ownership. GC pause durations, native loading/rendering and retirement are unavailable in this host. A fresh CLI process does not establish cold OS file caches.

The original dependency graph consumes a single-use internal receipt for each final archive written by the bounded UnityFS writer. The writer still independently reopens and verifies the original convention, complete ordered membership and exact extracted bytes. Its receipt keeps the verified output buffer private until transfer, records the convention/member identities and verified sizes/counts, and checks the graph's own expanded/member limits before transfer. Transferred or disposed receipts cannot be reused. Arbitrary input or subsequently modified output bytes still require full archive validation. `verification.archive.complete-attempts` counts actual complete extraction checks; `verification.archive.receipts-consumed` counts the skipped duplicate checks over privately owned writer output.

Graph preparation also transfers its private finalized bound member buffers directly to graph loading after the writer verifies their actual canonical archives. Each role transfers once within the graph request. Archive and ordered member identities are hashed and rechecked at transfer, and graph byte/member limits still apply. Graph parsing, reference scans, per-owner edits and eligibility remain separate; no mutable Shader tree or rewrite candidate is shared. Commit independently extracts the actual bound source archives again and compares their complete membership, convention, offsets and bytes. Every final emitted archive keeps its complete independent check. Public package building and ordinary standalone/dependency conversion retain their input/output snapshot contracts and do not export preparation receipts. The `preparation.bound-archive.*` counters count consumed receipts, reused member owners and their cumulative byte lengths; existing identity-hash counters include the transfer guards. This removes the initial private bound-archive decode/copy, while retaining serialization of actual archives and their real hashes. It does not share member preparation between standalone and graph routes.

Private graph preparation carries the member digests already established by the package's preservation receipts and the actual archive digests computed by its writer. It reuses those identities only within the same owned preparation operation. Transfer still recomputes archive and member hashes to reject mutation; public package callers retain the ordinary snapshot and hashing path. No digest of a member list substitutes for the emitted archive's identity.

Graph preservation can adopt a privately produced serialized member after comparing its entire canonical splice against the original member and the qualified Shader payloads. The comparison includes finalized header/table fields, protected payloads, original gaps and tail, and added alignment zeros. It retains independent candidate and final parsing, program proofs, pointer/stream checks and final archive verification. Ordinary preservation import still rebuilds its output. `serialization.serialized-member.attempts` counts builds; `verification.serialized-member-adoptions` and `verification.serialized-member.adopted-bytes` count successful private adoptions. `allocation.serialized-member.output-*` counts the complete buffers allocated by member building, not peak heap or every temporary allocation.

After rewrite verification and payload serialization, completed graph owners retain only their exact payload, report and verified program counts. Descendant eligibility still requires a completed conversion with real program additions. Original/output program arrays are detached from completed nodes; source ASTs are also released. The optional `retention.graph.detached-*-program-*-bytes` counters describe cumulative program payload bytes detached from rewrite owners, not peak managed memory or proof that no other component references an array. Original/output reference-byte totals can overlap. The distinct-payload counter deduplicates array references within each completed rewrite; it still does not deduplicate across owners. Disabled measurement does not construct those accounting sets. Disposing the coordinator releases its source/member/node collections without clearing the report/topology lists returned in a successful result.

Cancellation counters cover only their instrumented requested/observed points; complete cancellation timestamps and release latency are unavailable. A host needing those boundaries must record them where it owns the actual cancellation and resource lifecycle.
