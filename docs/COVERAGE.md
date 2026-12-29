# Conversion coverage

[Overview](../README.md) · [Conversion](CONVERSION.md) · [Prepared rendering](RENDERING.md) · [Vivify](VIVIFY.md) · [Player checks](../verification/release-cases.md)

BSLOP converts compiled Built-in Render Pipeline shaders for Beat Saber 1.47.0_38915, Unity 6000.3.19f1 and URP 17.3 on Windows D3D11. Coverage depends on the stored programs and the inputs available at each draw. A bundle can convert completely while one effect still lacks its camera image.

## Covered

| Area | What BSLOP can do |
| --- | --- |
| [UnityFS archives](CONVERSION.md#from-bytes-to-a-verified-archive) | Read recognized editor and player shader layouts, follow local shader dependencies and verify the rewritten archive. Retain original program entries, object identities and untouched payloads. |
| [Compiled shaders](../ShaderConversion/README.md#supported-serialization-and-shader-layouts) | Reuse eligible stereo variants, derive Single Pass Instanced (SPI) variants from mono programs and remap supported camera and frame reads to URP. Check linked stages, keywords and object instance addressing. |
| [Bundle preparation](../ShaderConversion/README.md#bundle-preparation) | `BundleUpdater` accepts shader-free bundles and preserves scripts by default. Stripping scripts discards their behavior. A separate, optional mesh update fills missing Mesh v8 defaults or converts supported v9/v10 layouts to v12. |
| [Loading](CONVERSION.md#choosing-an-entry-point) | `ConvertForDirectLoad` returns a complete, service-free conversion for the mod to load. For shaders that need live inputs, the mod can prepare the original bundle and bind the loaded materials, renderers and cameras. |
| [Prefab rendering](RENDERING.md#plan-the-prefab-and-bind-each-clone) | Keep independent renderer groups visible when another group is held. Supported paths include opaque and transparent meshes, overlays, sprites, particles, trail materials and animated material swaps. The consumer supplies moving geometry and live changes. |
| [Vivify scenes](VIVIFY.md#route-object-passes-before-loading) | Route eligible mesh, note, terrain, sprite and particle passes. Link authored mono and stereo geometry variants and preserve separate shadow casters. Keep matching shader warmup entries in sync. Use stock bloom, fog and pre-transparent depth when the camera supplies them. |
| [TextMeshPro fonts](VIVIFY.md#textmeshpro-fonts) | Restore font and sprite materials, compatible sprite glyph tables and legacy wrapping flags. Adapt signed distance scale and face mapping to the current vertex layout. Eligible materials keep the authored font, atlas and styled overrides. |
| [Vivify fullscreen effects](VIVIFY.md#fullscreen-sources-and-history) | Check the material and pass requested by each chart, preserve or add stereo selectors, bind per-eye sources and run ordered blits at the authored stages. Track named texture lifetimes and camera changes. |

## Partial or degraded

**Partial** means the archive contains both converted and unconverted shaders. **Degraded** means a draw uses an approximation or omits part of the effect. Either can occur without the other. Record any effect you have yet to observe as **untested** alongside its conversion result.

| Case | What remains usable | Limitation |
| --- | --- | --- |
| [Opt-in partial output](CONVERSION.md#interpret-a-result) | Rejected shaders keep their original bytes. `HasOutput` and `IsPartial` are true while `Success` is false. | The consumer must isolate every use of an unconverted shader. |
| [Prefab fallbacks](RENDERING.md#cases-that-need-a-consumer-decision) | A URP equivalent, explicit default, optional pass omission or mapped material can keep the group drawing. | Outlines, distortion, reflections, lighting or live audio response can disappear. A mapped material needs the matching fallback pack and its own live updates. |
| [Camera views](../ShaderConversion.Unity/README.md#retained-render-roles) | A prefab can draw in stereo and use a separate mono variant for a mirror or auxiliary camera. | Without a compatible mono variant, that view can lose the effect even when both headset eyes work. |
| [Scene color](VIVIFY.md#a-transparent-draw-before-refraction) | The host can include a qualified transparent background in the two-eye opaque copy and keep a private foreground prefab out of it. | URP sets the resolution. A single copy approximates overlapping layers and tied queues. Moving a draw after the copy can change depth and sorting. |
| [Offscreen feedback](VIVIFY.md#offscreen-self-sampling) | Clear a stale input before a qualified camera renders into an intermediate. Later readers see the finished image. | Transparent black approximates an unbound input. A shared or history-preserving target requires its own policy. |
| [Fullscreen caster depth](VIVIFY.md#fullscreen-caster-depth) | An exclusive fullscreen material can read the private depth array before later depth writes obscure the scene. | URP may select different casters. Verify the resulting depth and effect in both eyes. |
| [Native mesh variants](VIVIFY.md#optional-native-conversions) | A compatible unshadowed program can retain the authored textures, emission, transparency and stereo geometry. | Missing shadows or additional lighting count as degraded. A fog-free variant also loses the authored fog. |
| [Native shadow receivers](VIVIFY.md#native-directional-shadows) | An opt-in variant can sample URP's single-cascade main-light shadow atlas on eligible meshes. | The host must supply the matching directional light and shadow map. Stock Beat Saber 1.47 disables the main light. No soft or punctual shadows. |
| [Anonymous sprite capture](VIVIFY.md#anonymous-sprite-backgrounds) | Blending against the destination can preserve earlier transparent lettering. | Overlapping fragments, multisampled edges and opacity outside 0–1 can differ from a snapshot. The loader reports this as degraded. |
| [Text bloom](VIVIFY.md#textmeshpro-fonts) | `NonEmissiveText` can prevent plain letters from adding bloom while retaining their RGB blend. | This changes the alpha channel. Keep glyph opacity for intermediate targets that need it. |
| [Vivify lighting](VIVIFY.md#during-rendering) | One realtime directional light, uniform ambient lighting and selected opaque point and spot passes. Qualified meshes and particles can use an authored [four-light calculation](VIVIFY.md#shared-light-selection). | The shared buffer requires the same light selection across draws. Falloff and environment color can differ. A [stock spotlight](VIVIFY.md#projected-spotlights) can use the installed player texture. Local probes, custom cookies, mixed lighting and shadows can be missing. |
| [Per-object fragment lighting](VIVIFY.md#per-object-light-selection) | Eligible non-instanced meshes use the first four Unity light slots in the original base pass. | A directional light can occupy a slot. Culled lights are unavailable. A chart that writes `qualitySettings.pixelLightCount` rules out this route in the 1.47 adapter. |
| [Program repairs](VIVIFY.md#select-program-repairs-explicitly) | Qualified repairs can correct an eye index or reconcile a hull shader with a geometry shader that expects points. | Eye selection and the density or placement of emitted geometry can change. |
| [Optional inputs](VIVIFY.md#route-object-passes-before-loading) | Vivify can retain an AudioLink texture binding or select an existing variant for disabled soft particles or absent light volumes. | Audio response needs a live producer. A chart that can enable soft particles invalidates the disabled-only choice. |

## What still blocks a load or draw

| Scope | Blocking condition and result |
| --- | --- |
| **Archive** | A rejected shader stops strict conversion. Malformed data, exceeded archive limits or a failed preservation check prevent output even in partial mode. Unknown layouts and programs targeting other graphics APIs have no general conversion path. |
| **Direct load** | A runtime requirement or buffer plan rules out direct loading. Retry the original bytes through [preparation](RENDERING.md#prepare-before-loading) if the host can supply the inputs. |
| **Renderer group** | A group is `Blocked` and stays suppressed if no strategy can supply a required texture, buffer layout, view or pass order. Check [`GroupStates`](../ShaderConversion.Unity/README.md#group-outcomes-and-cleanup) for the reason and dependencies. Even a `Working` group can be `Pending` while it waits for inputs. |
| **Specialized programs** | Some geometry, tessellation and procedural instancing programs qualify for offline conversion. The [ordinary Unity adapter](../ShaderConversion.Unity/README.md#rejections-and-evidence) cannot recreate arbitrary native draw sequences, instance buffers or per-object lighting. Missing shaders and scripts also require their original providers. |
| **Vivify load** | The [Windows 2021 loader](../Integrations/Vivify/BSLOP/BlitBundleLoader.cs) rejects a missing, zero or mismatched CRC, an unresolved `InputBlocker` or `SceneColorBlocker`, or a chart writing a reserved global. Windows 2019, XR multipass and non-D3D11 rendering are outside this conversion path. |
| **Vivify draw** | A packed effect skips a draw if the view or binding is incompatible or its required history texture has yet to receive its first image. A `Shared` or `Unsupported` [blit decision](VIVIFY.md#read-the-result) skips only the dedicated rewrite. The original program can still draw. |

## Scene-specific checks

When an effect disappears, compare the color target immediately before and after the suspect draw. Check both slices of each sampled texture against the expected producer. A valid stereo draw can overwrite visible geometry with an earlier, empty scene copy. For an [ordered light-record camera](VIVIFY.md#ordered-light-record-cameras), also verify the clear passes, stencil sequence and nonzero records consumed by the visible surface.

| Symptom | What to inspect |
| --- | --- |
| Particles are emitting but invisible | Confirm that the renderer owns the material, the body or trail slot has geometry, and the selected pass writes color. Check instancing and the eye selector for each active variant. [Native particle routing](VIVIFY.md#particle-renderers) covers selected unlit families. Lit, deferred and custom procedural layouts need their own analysis. |
| Text uses a fallback font or glyphs break into triangles | Check the [font material reference](VIVIFY.md#textmeshpro-fonts), primary atlas, material override and vertex data expected by the active shader. An absent font or atlas cannot be reconstructed from the shader. |
| A surface looks gray, white or black | Inspect the texture that the selected program reads, its producer and the material override. Check the blend state against the destination before treating a flat color as a compilation failure. |
| A silhouette disappears on an otherwise correct surface | Compare caster draws, the shadow target and the receiver's actual bindings. The [lighting adapter](VIVIFY.md#during-rendering) can light a surface without reproducing its cast shadows. Classify missing occlusion as degraded even when geometry and textures match. |
| A fullscreen draw appears unchanged | Inspect the [request decision](VIVIFY.md#read-the-result), camera source and history at the scheduled draw. Compare the full input and output in each eye. |
| A mirror or second camera loses the effect | Check that view's variant, eye count, target lifetime and input provider. Recreate the camera and verify the next draw uses the new targets. |

For a reproducible check, [trace one renderer](RENDERING.md#trace-one-renderer) or follow the [player cases](../verification/release-cases.md). Compare the same event, view and material before and after the change. Report conversion, native loading and visible rendering separately.
