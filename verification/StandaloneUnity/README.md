# Standalone Unity bundle checks

[Verification](../README.md) · [Conversion coverage](../../docs/COVERAGE.md) · [Vivify](../../docs/VIVIFY.md) · [In-game checks](../release-cases.md)

Use the same prefab or material in separate Windows players to find the first stage where its appearance changes. This harness takes **existing files**. It never converts a bundle, runs Beat Saber or loads a consuming mod. Keep the conversion receipt, chart and original together so the tested bytes can be traced back to the chosen settings.

| Lane | File | Player | Question |
| --- | --- | --- | --- |
| `reference` | Original | Matching legacy BiRP, mono | Can a standalone player of the serialized version display it? |
| `upgrade` | Original | Unity 6.3 BiRP | What changes with the engine and package upgrade alone? |
| `unpatched` | Original | Unity 6.3 URP, opt-in | What happens without conversion in the target pipeline? |
| `converted` | Converted copy | Unity 6.3 URP | What can the converted asset render with the available inputs? |

The reference supplies a controlled baseline. Project settings, package revisions, global inputs and dependencies can differ from those in the creating project. In particular, `upgrade` and `converted` change both bytes and pipeline. Use `unpatched` alongside `converted` to hold URP constant.

## Build once

Use a licensed Linux Unity Editor with Windows Mono build support, the Unity CLI (`unity run`), Python 3.11+ and the packages in [requirements.txt](../../requirements.txt). Running players requires Wine, a Vulkan driver, 64-bit DXVK and, for `--headless`, Gamescope. The default DXVK path is Proton Experimental under `~/.local/share/Steam`. Override it with `--dxvk` pointing at the directory containing `dxgi.dll` and `d3d11.dll`. The game and Steam client can stay closed.

From the repository root, replace the example editor paths and set the reference version to the one found in the source file.

```fish
set probe verification/StandaloneUnity
set original /path/to/original.bundle
set converted /path/to/converted.bundle
python3 -B "$probe/variants.py" "$original" > /tmp/bundle-variants.json

python3 -B "$probe/build.py" --version 6000.3.19f1 \
    --editor /path/to/6000.3.19f1/Editor/Unity
python3 -B "$probe/build.py" --version 2019.4.28f1 \
    --editor /path/to/2019.4.28f1/Editor/Unity --target birp
python3 -B "$probe/run.py" --headless --reference 2019.4.28f1
```

The last command calibrates the players with two colored objects and an empty frame. Check that both objects appear in each XR eye. Within each player the objects must change pixels relative to the empty frame. Between matched players the calibration images must agree (`subjectChanged` is zero). The standalone rig uses linear color, D3D11, a 60 Hz simulation step, SDR and no MSAA. The launcher caps DXVK at 60 FPS. Headless mode uses a private **graphics** display. A null graphics device cannot test shader output.

- The builder supports 2019.4, 2021.3 and 2022.3 BiRP and 6000.3 BiRP and URP. The tested editor revisions are 2019.4.18f1, 2019.4.28f1, 2021.3.16f1, 2022.3.33f1 and 6000.3.19f1. The last uses URP 17.3 and OpenXR 1.16.1. Use `HARNESS_LEGACY_LIBS` for an existing compatibility library directory if an older editor needs it.
- Both scripts use `work/standalone-unity` by default. Use the same `--work` directory for builds and captures. Rebuild the selected players together after C# changes. The launcher checks the recorded player files and rejects mixed probe sources.
- Each experiment uses a temporary Wine prefix. Generated Unity projects under `build/` can be discarded after a successful build. Retain `players/` for replay, including the manifests. Keep private inputs, generated projects, players and results out of source control.

## Pick the input and view

[variants.py](variants.py) lists serialized versions, object types and stored D3D11 stage records per shader and pass. `UNITY_SINGLE_PASS_STEREO` suggests double-wide single pass (SP). `STEREO_INSTANCING_ON` suggests SPI. Both or neither may be present. A missing or unresolved selector needs inspection. Stage counts do not identify the program that actually drew. A Vivify filename is a build hint independent of the serialization version. Inspect the original and converted files separately.

Use the original's Unity content CRC when known. The examples use an environment-specific `$crc` and exact addresses from `report.json`. A missing or zero CRC disables the optional Unity check in this diagnostic. The normal [Vivify loader](../../docs/VIVIFY.md#before-the-level) requires the correct source CRC. The converted lane always passes zero to Unity.

```fish
set crc 0x12345678  # replace with the original content CRC
python3 -B "$probe/run.py" --headless --original "$original" \
    --source-crc $crc --mode mono --lane upgrade --list

set address 'assets/example/prop.prefab'
python3 -B "$probe/run.py" --headless --reference auto \
    --original "$original" --source-crc $crc --converted "$converted" \
    --asset "$address" --mode both
```

`--reference auto` requires one unambiguous serialized version and a matching built player. Omit it to run only the target players. Use a specific version to run a deliberate cross-version check and record that choice. `--lane` is repeatable. For example, `--lane unpatched --lane converted` tests the two URP paths. Omit the legacy reference when using `--mode spi` alone. The Unity 6 players use the packaged Mock Runtime. They require one render pass, two distinct eye matrices and two resolved array slices. The [capture code](Runtime/ProbeCapture.cs) reads the slices directly. Physical headsets and legacy double-wide displays require separate checks.

## Isolate an effect

Repeat `--asset` for multiple objects, or use `--rig file.json`. If the rig supplies `objects`, omit `--asset`. A prefab keeps its local transform. A material draws on a quad. This diagnostic activates one branch, samples particles and supplies a two-color backdrop.

```json
{
  "objects": [{"address": "assets/example/prop.prefab", "branch": "1-Group/0-Effect"}],
  "forceActive": true,
  "particleTime": 1.25,
  "seed": 113,
  "backdrop": true
}
```

| Control | Behavior |
| --- | --- |
| `branch` | Each segment names the zero-based child index and exact name. The probe disables siblings and ancestor animators and suppresses ancestor renderers. A stale segment fails. `forceActive` enables the selected path, including the root. Embedded cameras stay disabled. |
| Placement `position`, `euler`, `scale` | Providing any transform component replaces the local transform. Omitted components default to zero position and rotation and unit scale. |
| Camera `fit`, `position`, `euler`, `verticalFov`, `nearClip`, `farClip` | Fit uses the first available active bounds and carries the position and clip planes into subsequent runs. A sky or water mesh can dominate those bounds. For an exact pose, use `fit: false` with a position and Euler angles. XR supplies its own projections. |
| `frames`, `particleTime`, `seed` | Wait eight frames by default. A nonnegative particle time clears and simulates active systems, sets seeds only for automatic seeds and pauses simulation. Record this override. Repeat a baseline for time-dependent shaders and authored randomness. |
| `ambient`, `directional`, `keyEuler`, `shadows` | Flat ambient 0.25 and one white directional light of intensity 1 at [32, -30, 0] degrees. Hard shadows are opt-in. Authored lights remain in the prefab. Change one setting per comparison. |
| `backdrop`, `sceneColor` | The optional blue and orange background sits 20 units from the camera. An explicit list such as `["_GrabTexture1"]` copies the URP opaque texture before transparent draws, binds it under the supplied global names and saves the input. The [diagnostic feature](Runtime/ProbeOpaque.cs) is idle by default. It never moves a material or reconstructs arbitrary GrabPass timing. |
| `afterOpaqueCopyLayers` | URP only, off at `0`. With `sceneColor` set, a signed 32-bit layer mask draws opaque passes tagged `BSLOPAfterOpaqueCopy` after the existing alias publication and before transparents. `-1` selects all camera-visible layers and `256` selects layer 8. |
| `directionalBank` | URP only, off by default. `{"byteSize":1280,"euler":[32,-30,0],"intensity":1}` binds a synthetic white directional to `BSLOP_DirectionalLighting` for the probe camera. Use `768` or `1280` bytes according to the conversion receipt. SH and punctual colors are zero. Hold `directional` and the authored lights fixed and vary the bank intensity, including `0`, to isolate the converted pass's direct response. |

Each URP drawing run records the applied reader mask and bank settings in `report.json`. A zero reported bank size means the bank is off. Use a rebuilt URP player for these controls. In a multi-lane run the same controls apply only to the URP lanes.

## Read the evidence

`run.py` prints the fresh output directory. `summary.json` includes the exit code, visible contribution per view, layout comparisons, material changes and image differences. Each lane saves file identities, the request, Unity logs, `report.json`, and PNGs of the subject and empty controls. `instance` records the hierarchy before activation and branch selection. `rendered` records the sampled state, including inactive objects. Inspect active slots separately. Exposed texture properties and pass names describe available data. Confirm actual sampling, selected passes and ordering in a frame capture.

- **0** means the requested captures or listings completed without a review flag. A large visual difference can still exist.
- **2** requests inspection. Missing scripts, unsupported materials, empty images, magenta pixels and identical eyes are clues. For example, an authored magenta texture can trip the color check.
- **1** signals a failed experiment, such as rejected input, missing render evidence or failed calibration. Inspect the last stage and log. Invalid command-line arguments also produce a usage error before a run.

An RGB pixel changes when any channel differs by more than four 8-bit levels. `changed` counts the whole image. `subjectChanged` counts changed pixels where either subject differs from its own empty frame. This separates effects such as black XR occlusion corners from subject changes. Mismatched poses, projections, dimensions or sample times prevent a direct comparison.

To isolate one intervention, compare two saved lane directories from the same player and bundle. The following example varies only the selected objects. Use `--vary directional` or `--vary ambient` to test lighting instead.

```fish
python3 -B "$probe/compare.py" /path/to/control/spi-converted \
    /path/to/experiment/spi-converted --vary objects --output /path/to/new-result
```

The command checks input identities, camera, timing and empty frames. Use `--vary afterOpaqueCopyLayers` or `--vary directionalBank` for the optional URP inputs. When both runs captured scene color, `outsideOpaqueChange` counts final differences beyond the changed opaque pixels. This can expose a second, displaced copy of foreground geometry. It does not establish the game's draw order.

Return to the [in-game checks](../release-cases.md) for chart timing, audio, material replacement, script behavior, custom sabers, camera stacks, fullscreen history and final rendering. Separate missing host dependencies from conversion defects. A blank reference and a blank target never establish visible equivalence.
