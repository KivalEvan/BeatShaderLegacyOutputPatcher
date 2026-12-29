# Player verification cases

[Verification](README.md) · [Rendering pipeline](../docs/RENDERING.md) · [Runtime integration](../RuntimeMod/README.md) · [Release checklist](release-checklist.md)

Use Beat Saber `1.47.0_38915`, Unity `6000.3.19f1`, URP `17.3`, Direct3D 11 and Render Graph for the reference configuration. Identify the consumer, original input, selected chart or prefab, camera mode and renderer settings. Keep a known working control available.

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

## Fullscreen effects and dynamically created cameras

Use the [Vivify integration](../Integrations/Vivify/README.md) with an authored event sequence. Select a cue where the effect should visibly contribute. If a diagnostic supplies an input or a draw, repeat the check with the normal consumer.

First [confirm the selected bundle](../Integrations/Vivify/README.md#which-bundle-loads). On the normal Windows 2021 D3D11 stereo path, use disposable chart copies to check missing, zero and incorrect source CRCs. Each must stop the load. With a valid source CRC, compare an unchanged bundle (`load=original`) and one requiring a rewrite (`load=converted`). Verify both source files remain byte-identical to their inputs.

| Scenario | Check |
| --- | --- |
| Fullscreen eye selection | Compare both outputs to the corresponding source slices at the same time. Confirm the vertex and pixel stages agree on the eye component. Inspect the full image for effects limited to edges. |
| Ordered blits and history | Trace priority, pass, source, destination and dimensions. Check the first valid history write, a resize and a declaration replaced under the same name. |
| [Offscreen feedback](../docs/VIVIFY.md#offscreen-self-sampling) | Compare the texture during its own camera draw and after resolve. Check that later views sample the completed frame. Verify the clear is skipped with a duplicate spawn, pooled writer, second prefab address or camera preserving color. |
| [Fullscreen depth](../docs/VIVIFY.md#fullscreen-caster-depth) | Put a transparent depth writer in front of an opaque object. Check the depth resource and slice at the effect, its first and last active frames and a frame with no reader. Try a second material owner, a conflicting chart binding and a `CreateCamera` event targeting `_Main`. |
| [Light-record camera](../docs/VIVIFY.md#ordered-light-record-cameras) | Verify the order of the stencil clears and geometry writes. Compare record values at each visible receiver and inspect both eye slices. Test duplicate producers, early teardown, reused receiver IDs and an ID shared with a screen texture. |
| Geometry stage | Check variant selection and emitted geometry in both the mono camera and the two-eye draw. Verify the authored shadow pass and the actual color change on the attachment. |
| Transparent sprite | Test zero opacity and authored opacity over visible text. Confirm the [destination blend approximation](../docs/VIVIFY.md#anonymous-sprite-backgrounds) reports degradation when selected. |
| Particle systems | Verify simulation time, emission and live count. Inspect body and trail slots, color masks, selected passes and instancing. Compare both views against a control with only the particle renderers hidden. |
| Authored text | Compare the font, atlas, styled material, vertex scale and face mapping. Check glyph edges, triangle seams and missing references. Compare RGB and alpha before and after bloom in each eye. Keep a glowing material and an opacity target as controls. |
| Lighting and depth | Toggle one light contribution at a time. Inspect the depth source, dimensions and slice for each view. Keep an unaffected surface as a control. |
| Serialized text | Run a field-only update on a copy. Compare every object payload and repeat the update to check idempotence. Check the loaded font, glyph rectangles, inline sprite material and wrapping against the source data. A reference player may already have substituted its own font. |
| [Per-object lighting](../docs/VIVIFY.md#per-object-light-selection) | Compare two meshes with different local lights. Inspect the first four indices after remapping, positions, attenuation and colors in both eyes. Verify an empty list, unused slots and out-of-range indices stay dark. Check the shared route independently and compare disabled output byte for byte. |
| Chart lighting changes | On an eligible chart, compare a late `qualitySettings.pixelLightCount` event with an unrelated quality setting. Only the pixel light write should exclude per-object selection at setup. Check whether the separate additive passes remain available. |
| [Directional shadows](../docs/VIVIFY.md#native-directional-shadows) | Compare inherited, overridden and disabled shadows. With a supported host, verify finite caster and receiver matrices, actual atlas writes and occlusion in both eyes. Repeat during an arc and after it leaves view. Check that the previous profile returns on exit. |
| Reflection probes | Compare the same cube face and mip. Trace sky and fog draws separately, including fallback texture values when the probe has no camera depth. Verify the final surface samples that cube. |
| Dynamic cameras | Create, replace and remove a camera. Confirm a named texture shows the intended objects in the correct eye, then verify fresh bindings after a restart. |

## Performance and delivery

- Compare native and converted loading on the same machine and original input. Separate cold conversion, forward preparation, Unity loading, binding and time to first visible frame. About one second or up to twice native loading time is a guideline. Report both timings.
- Measure setup, steady gameplay and camera changes separately. Verify garbage collector state and use the [allocation and memory budgets](README.md#what-to-measure). Compare sessions after retirement to separate retention from allocation churn.
- Inspect each eye independently in a headset, then lean and turn. Mock XR can check slice selection and rendering. Physical tracking and headset frame time require hardware.

## Record outcomes

For each source, record the tested stage, renderer group or effect, camera and eye, treatment, readiness, observed output and any remaining limitation. Mark unexercised cases **untested**. A degraded treatment can still be visually wrong. A working strategy can still have a missing producer. Keep an observed failure distinct from the planner's decision.
