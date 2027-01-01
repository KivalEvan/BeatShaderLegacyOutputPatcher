# Player verification cases

[Verification](README.md) · [Rendering pipeline](../docs/RENDERING.md) · [Runtime integration](../RuntimeMod/README.md) · [Release checklist](release-checklist.md)

Use Beat Saber `1.47.0_38915`, Unity `6000.3.19f1`, URP `17.3`, Direct3D 11 and Render Graph for the reference configuration. Identify the consumer, original input, selected chart or prefab, camera mode and renderer settings. Keep a known working control available.

## Separate game changes from conversion defects

Compare the stock draw in each game version with the bundle effect disabled. Use the same view, chart time and graphics settings where possible. Inspect the pass, queue, lighting, color and depth in both eyes. Re-enable the converted effect on the target player and inspect its first divergent input or draw.

- Record a change already present in the stock controls as a game-version difference. Leave the current game's shaders, lighting limits and render order intact. Skip synthetic redraws of stock objects to recover removed passes.
- Fix a conversion defect when the converted asset misreads an available input, loses an authored pass or changes unrelated draws. Check a subsequent unaffected draw and the next camera after teardown.
- If the comparison lacks a matching control, keep the cause unverified. Record silent timing, variable particles and mismatched poses separately.

## From selection to gameplay

Exercise the normal consuming mod so selection, binding and cleanup run through the same code a player uses.

| Scenario | Check |
| --- | --- |
| Opaque blade and translucent glow | Select, hide and reveal the preview, switch modes and enter a song. Inspect each hand in each eye against light and dark backgrounds. |
| Generated trails | Move the sabers. Check the moving ribbon and its material separately. A material drawn on a quad only verifies shading. |
| Animated hierarchy | Follow the active Animator state and material replacements. Check that each newly selected renderer has the right shader and textures. |
| First activation | Prepare a complex object while hidden. Compare the first reveal, a repeat reveal and the first reveal after a song restart. |
| Independent failure | Select a prefab containing one blocked group. Verify the reported reason, visibility of independent groups and recovery after selecting the control. |
| Retired resources | Leave gameplay, select a second song and return to the menu. Confirm camera bindings are fresh and borrowed resources live until queued draws finish. |

## Compare authored map sections

1. Pin the original bundle, chart revision, difficulty and conversion options. Compare the BiRP game baseline (1.44.1) with the URP target (1.47) at the same song times, pose, resolution and eye. Record lighting, shadows and quality settings. Engine and package upgrades can affect the game baseline too.
2. Use Autoplay and verify that map-provided sabers, notes and trails actually appear. Capture the whole map in consecutive segments. Include the transitions into and out of each effect. A silent timing track can test scheduling when local audio is missing. Leave audio-reactive behavior unverified in that case.
3. Repeat the baseline to measure variation from particle seeds and shader time. Inspect persistent differences in both eyes, including missing geometry, lighting, note dissolves, glyphs, refraction and fullscreen history. Keep unexplained differences visible.
4. Reproduce the smallest failing draw in the [standalone harness](StandaloneUnity/README.md) where possible. Use an in-game frame capture for host resources and ordering. Test the shared fix against the failing section and an independent control, then repeat the catalog comparison to check for regressions.

## Fullscreen effects and dynamically created cameras

Use the [Vivify integration](../Integrations/Vivify/README.md) with an authored event sequence. Select a cue where the effect should visibly contribute. If a diagnostic supplies an input or a draw, repeat the check with the normal consumer.

Use a separate host with the [explicit planning API](../docs/VIVIFY.md#read-the-result) for cases that require named history, foreground ownership, layered instances, camera feedback or specific fullscreen draws. Those checks cannot establish coverage in the single-call loader.

First [confirm the selected bundle](../Integrations/Vivify/README.md#which-bundle-loads). On the normal Windows 2021 D3D11 stereo path, use disposable chart copies to check missing, zero and incorrect source CRCs. Each must stop the load. With a valid source CRC, compare an unchanged bundle (`load=original`) and one requiring a rewrite (`load=converted`). Verify both source files remain byte-identical to their inputs.

| Scenario | Check |
| --- | --- |
| Fullscreen eye selection | Compare both outputs to the corresponding source slices at the same time. Confirm the vertex and pixel stages agree on the eye component. Inspect the full image for effects limited to edges. |
| Ordered blits and history | Trace priority, pass, source, destination and dimensions. Check the first valid history write, a resize and a declaration replaced under the same name. |
| Camera destination blend | Compare the background before and after a single fullscreen effect. Vary the destination, effect count and texture layout independently. Check that a second effect cannot inherit stale pixels. |
| Named captures | Test a private binding and a collision with an engine-owned texture or its size uniform. Include a second capture. Check a stock reader after the last converted draw. |
| Composed particle color | Inspect the actual producer and both slices. Exercise the existing image and the separate copy. Check a known later renderer and a second owner as negative controls. |
| Enclosing sky | Compare the fully faded and visible shell with the sky behind it. Verify that only the outer renderer's sort order changed and that both queues are intact. |
| Layered lighting | Use two layers with different sibling pairs. Hide one light, introduce an unrelated visible light, then restore the original pair. Check both camera views, preserved per-slot properties and release on teardown. |
| Additional camera colors | Use the explicit planner and vary packed planning and static eye repair independently. Compare all four combinations of selected programs and bindings. Supply each additional source explicitly. Remove or override one producer to check rejection. |
| [Offscreen feedback](../docs/VIVIFY.md#offscreen-self-sampling) | Compare the texture during its own camera draw and after resolve. Check that later views sample the completed frame. Verify the clear is skipped with a duplicate spawn, pooled writer, second prefab address or camera preserving color. |
| [Fullscreen depth](../docs/VIVIFY.md#fullscreen-caster-depth) | Put a transparent depth writer in front of an opaque object. Check the depth resource and slice at the effect, its first and last active frames and a frame with no reader. Try a second material owner, a conflicting chart binding and a `CreateCamera` event targeting `_Main`. |
| [Packed depth and normals](../docs/VIVIFY.md#packed-depth-and-normals) | Trace both slices of the sampled RGBA image. Compare the same outline with only this input disabled. Check a camera with no reader, a material override, a writer collision and mode changes. |
| [Layered refraction](../docs/VIVIFY.md#a-transparent-draw-before-refraction) | Compare events and pixels before the copy, at the reader and at final output. For separate prefabs, test different meshes, overlapping lifetimes, repeated IDs, incomplete preloads and independent owners. Declining an extension must retain the original group. |
| [Packed transparent mesh](../docs/CONVERSION.md#a-transparent-mesh-after-an-anonymous-grabpass) | Verify the anonymous capture and the following mesh draw separately. Check the unchanged shader programs and queues, live color and depth in each eye, and the pixels the draw contributes. Change the material owner, capture name or sampler binding one at a time. Each incompatible case must decline this route. |
| [Opaque draw order](../docs/VIVIFY.md#keeping-foreground-objects-out-of-refraction) | Verify authored material queues. Count glass, note, saber and trail draws before and after the copy. Check a later reader when the glass is invisible, conflicting layer masks and fallback with ordered submission disabled. |
| [Light-record camera](../docs/VIVIFY.md#ordered-light-record-cameras) | Verify the order of the stencil clears and geometry writes. Compare record values at each visible receiver and inspect both eye slices. Test duplicate producers, early teardown, reused receiver IDs and an ID shared with a screen texture. |
| Geometry stage | Check variant selection and emitted geometry in both the mono camera and the two-eye draw. Verify the authored shadow pass and the actual color change on the attachment. |
| Transparent sprite | Test zero opacity and authored opacity over visible text. Confirm the [destination blend approximation](../docs/VIVIFY.md#anonymous-sprite-backgrounds) reports degradation when selected. |
| Particle systems | Verify simulation time, emission and live count. Inspect body and trail slots, color masks, selected passes and instancing. Compare both views against a control with only the particle renderers hidden. |
| Authored text | Compare the font, atlas, styled material, vertex scale and face mapping. Check glyph edges, triangle seams and missing references. Compare RGB and alpha before and after bloom in each eye. Keep a glowing material and an opacity target as controls. |
| Lighting and depth | Toggle one light contribution at a time. Inspect the depth source, dimensions and slice for each view. Keep an unaffected surface as a control. |
| Serialized text | Run a field-only update on a copy. Compare every object payload and repeat the update to check idempotence. Check the loaded font, glyph rectangles, inline sprite material and wrapping against the source data. A reference player may already have substituted its own font. |
| [Per-object lighting](../docs/VIVIFY.md#per-object-light-selection) | Compare two meshes with different local lights. Inspect the first four indices after remapping, positions, attenuation and colors in both eyes. Verify an empty list, unused slots and out-of-range indices stay dark. Check the shared route independently and compare disabled output byte for byte. |
| Changes to lighting settings | Compare two difficulties with identical source bytes and a late `qualitySettings.pixelLightCount` change in one. Verify that conversion is identical on the same target. Inspect the live light indices at the cue and record any difference. |
| [Directional shadows](../docs/VIVIFY.md#native-directional-shadows) | Compare inherited, overridden and disabled shadows. With a supported host, verify finite caster and receiver matrices, actual atlas writes and occlusion in both eyes. Repeat during an arc and after it leaves view. Check that the previous profile returns on exit. |
| Reflection probes | Compare the same cube face and mip. Trace sky and fog draws separately, including fallback texture values when the probe has no camera depth. Verify the final surface samples that cube. |
| Dynamic cameras | Create, replace and remove a camera. Confirm a named texture shows the intended objects in the correct eye, then verify fresh bindings after a restart. |

## Performance and delivery

- Compare native and converted loading on the same machine and original input. Separate cold conversion, forward preparation, Unity loading, binding and time to first visible frame. About one second or up to twice native loading time is a guideline. Report both timings.
- Measure setup, steady gameplay and camera changes separately. Verify garbage collector state and use the [allocation and memory budgets](README.md#what-to-measure). Compare sessions after retirement to separate retention from allocation churn.
- Inspect each eye independently in a headset, then lean and turn. Mock XR can check slice selection and rendering. Physical tracking and headset frame time require hardware.

## Record outcomes

For each source, record the tested stage, renderer group or effect, camera and eye, treatment, readiness, observed output and any remaining limitation. Mark unexercised cases **untested**. A degraded treatment can still be visually wrong. A working strategy can still have a missing producer. Keep an observed failure distinct from the planner's decision.
