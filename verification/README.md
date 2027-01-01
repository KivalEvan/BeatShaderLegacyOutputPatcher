# Verification

[Overview](../README.md) · [Conversion coverage](../docs/COVERAGE.md) · [Build from source](../docs/DEVELOPMENT.md) · [Player cases](release-cases.md) · [Release checklist](release-checklist.md)

Test conversion, loading, rendering and resource use separately. Start with the portable suite. For the player checks, use an input you have permission to inspect and a matching consumer.

## Managed regressions

From the source root, run the portable suite with .NET 10.

```fish
dotnet run --project verification/ShaderConversion.RegressionTests -c Release
```

The [runner](ShaderConversion.RegressionTests/Program.cs) prints the loaded converter and Core paths, module IDs, SHA-256 digests and the result of each case. The suite covers bytecode operands, validation, layout and resource preservation, shader selectors, diagnostics, dependency graphs and [serialized text migrations](ShaderConversion.RegressionTests/SerializedFieldRegressions.cs).

For the smaller operand suite, append `-- --operands-only`. To select a specific converter build, use `BackendReferenceDir`. Set `libs` to the directory containing `ShaderConversion.dll`, `ShaderConversion.Core.dll` and `AssetsTools.NET.dll`.

```fish
set libs '/absolute/path/to/Libs'
dotnet run --project verification/ShaderConversion.RegressionTests -c Release \
    -p:BackendReferenceDir="$libs"
```

Compare the two reported assembly digests with the selected libraries. Using `--no-build` here can accidentally test an earlier build. A nonzero exit means the inspection cannot be counted as a pass. Read the individual failures and confirm the same test assembly and inputs before comparing runs.

## Check an actual bundle

1. Choose a local original, record its digest and use a fresh output directory. Run the [CLI](../docs/DEVELOPMENT.md#convert-from-the-command-line) twice with the same options. Compare output hashes and diagnostics. Verify the original still has its initial digest.
2. Repeat through a consumer compiled against the same libraries. For a performance-only change compare the entire converted archive with the baseline. For an intentional rule change identify the allowed byte ranges and verify untouched records, shader programs and original object identities.
3. Exercise an unsupported input and a rejected direct route. Confirm strict failure publishes no bytes. For partial output, verify preserved Shader payloads and confirm that affected renderers remain isolated.
4. Use [the player cases](release-cases.md) for native loading and draw behavior. Report an unavailable fixture as untested. Include a second independently authored example before generalizing a fix to a shader family.

A useful failure report includes the converter and host versions, input digest, serialized member, object PathID, selected variant and pass, first failing stage, diagnostic code and the smallest reproducible steps. Remove local paths and private inputs before sharing. Include source assets only when redistribution is permitted.

## Isolate a rendering difference

Use the [standalone Unity harness](StandaloneUnity/README.md) before changing a converter rule. Keep the original bundle, converted copy and conversion receipt together. A successful capture shows what one player drew under the recorded conditions.

| Observation | Next check |
| --- | --- |
| The original fails in the matching BiRP player | Check external references, required components, active children, camera framing and the original project settings. An isolated host may be missing a dependency. |
| The original works there and fails in Unity 6.3 BiRP | Compare the deserialized hierarchy, object references, font material, mesh layout and engine inputs before switching pipelines. |
| Both BiRP players agree but URP differs | Compare the original and converted bytes in the same URP rig. Inspect material slots, queue overrides, available passes and actual draw inputs. |
| The isolated object looks right but gameplay differs | Trace activation, material replacement, camera order, event state and the source texture at the affected draw. |

Change one input at a time. Verify the proposed rule on a second independently authored example and an unaffected control. Keep a missing dependency, a reported approximation and a rendering failure separate in the results.

## Check the shared loader

Run the [file, memory and stream calls](../ShaderConversion.URP/README.md#load-a-bundle) synchronously and asynchronously against the same original. Check a converted case and an unchanged case. Compare the bytes, asset names and required inputs with a correct CRC and with the CRC omitted. Reject zero, a mismatch and malformed input. Confirm a nonzero stream offset, short reads, seekable position restoration and forward-only consumption. Release the stream before using the loaded assets.

Cancel before the read, during a read and while a native load is pending. Verify that the task reports cancellation, no unpublished bundle or input owner survives and a fresh load succeeds. Keep the player rendering during worker preparation. Check both eyes with two independent owners and after each unload.

## Check a Vivify chart

1. Check the converter pair, `ShaderConversion.URP.dll` and `Vivify.dll` loaded by the game. Use the [normal loader](../Integrations/Vivify/README.md#use-the-integration) with the exact map revision, characteristic and difficulty.
2. Hold the target fixed and load the same source for two difficulties with different effects. Compare prepared byte hashes, input requirements and binding names. Vivify passes only the path and original CRC. Verify rejection of an incorrect CRC and confirm an ordinary `Unload(true)` releases its producers.
3. Compare the [setup line](../docs/VIVIFY.md#read-the-setup-log) with the original CRC, chosen image and byte count. Check that a no-input bundle leaves no renderer feature. Overlap two different input owners, release them in both orders and check teardown and a fresh load. Keep menu and gameplay results separate.
4. At the authored cue, check simulation or event state, the selected pass and the output in each eye. Compare a moving effect to a control that changes only that effect. Save the full frame if a center sample is inconclusive. Identify overlapping events that cannot be separated.

## What to measure

| Stage | Evidence |
| --- | --- |
| Cold conversion | Original byte count, options, archive read/write, shader processing, preparation and peak resident memory. Compare matched runs with and without conversion. |
| Native loading | Final load image digest, Unity load time, address resolution, prefab binding, first visible frame and repeat activation. |
| Submission | Camera, draw owner, source and destination, sampled resources, selected pass and per-group decision. |
| Rendered result | Input and output at the same authored time, each eye separately, plus relevant mirror or auxiliary cameras. |
| Gameplay | CPU, GPU and total frame times, peak process RSS, attributed managed allocation per frame, sample count and garbage collector state. |
| Retirement | Registration and view cleanup, repeated load, a second song and return to the menu. Check for stale owners and growth. |

Aim for **zero managed bytes per gameplay frame** from BSLOP conversion and runtime code. Allow up to **4,000 bytes per frame** when a live input or engine API requires an allocation. Sum allocations across threads and cameras once per frame. Record the median, 95th percentile, maximum and the number of frames above the limit. One spike over the limit still counts even when the average is low.

Use a development player with allocation call stacks and verify that the selected asset is actually rendering with garbage collection disabled during gameplay. Attribute allocations to the converter and runtime, including any Unity calls they initiate. Report unrelated game, XR, observer and consuming-mod work separately. Keep unresolved samples visible and give an upper bound if possible. A trace that cannot establish whether the limit was met is inconclusive. Report loading, activation and retirement separately, and include any work that overlaps gameplay in the frame budget.

Keep a site record for every observed BSLOP allocation, including single events and small arrays. Retain the originating caller, allocating method, bytes per event, frequency, frame range, thread, build and capture identifiers. Count newly allocated managed bytes even when the reference is dropped immediately. Record whether the memory is reused, becomes collectible, or remains reachable. Charge buffer creation and growth to the frames where they happen. Reusing capacity costs zero new bytes. Verify retention separately across retirement and a later collection.

The **8 GB** peak resident memory limit applies to the whole Beat Saber process. Measure from startup through gameplay and cleanup. A single working-set sample cannot distinguish allocation churn from retained objects.

For caching changes, vary the program, bindings, dependency, policy and target independently. Reuse immutable bytecode facts only where the key covers the relevant data. Keep live Unity objects and camera state tied to their owners.

## Optional selector fixture checks

[SelectorFixtureChecks](ShaderConversion.RegressionTests/SelectorFixtureChecks.cs) exercises one vertex program, four fragment programs and two local feature axes. This is an optional integration check for a specific serialized layout. It needs trusted local files and the matching adapter and game assemblies.

Use [matching builds](../docs/DEVELOPMENT.md#build-the-game-projects). The runner looks for `ShaderConversion.dll` and `ShaderConversion.Core.dll` in `build-pure` and `ShaderConversion.Unity.dll` in `build-adapter` under one directory. Choose an empty destination for the run.

```fish
set game '/path/to/Beat Saber'
set libraries '/path/to/matched-libraries'
dotnet run --project verification/ShaderConversion.RegressionTests -c Release \
    -p:BackendReferenceDir="$libraries/build-pure" -- \
    --selector-fixture "$libraries" "$game/Beat Saber_Data/Managed" \
    "/path/to/fixture.json" "/path/to/new-directory"
```

The manifest resolves file paths relative to itself. Replace all sample values with the exact identity of the local fixture.

```json
{
  "templateBundle": "fixtures/retained-template.bundle",
  "originalShader": "fixtures/original.shader",
  "member": "content/CAB-matching-member",
  "shaderPathId": -123,
  "sourceUnityVersion": "2019.3.2f1"
}
```

The template must retain the matching type tree and Material owners. `originalShader` is the original **serialized object payload**, despite its file extension. The runner checks loaded assembly hashes, original programs and records, all four selector states, a shared-axis positive case, eight rejection and rollback controls, regeneration and stored-owner family metadata. It executes no native Unity rendering.
