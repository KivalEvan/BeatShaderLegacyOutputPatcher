# BSLOP architecture

[Overview](../README.md) · [Conversion](CONVERSION.md) · [Prefab rendering](RENDERING.md) · [Vivify scenes](VIVIFY.md) · [Build instructions](DEVELOPMENT.md)

An AssetBundle carries serialized objects, references and compiled shader variants. The portable library rewrites the archive. Unity loads the resulting bytes and URP draws compatible passes directly. The consuming mod owns the objects and supplies any live inputs the chosen shaders still require.

Consider a saber with a solid blade, a translucent shell and a trail. The converter can preserve all three materials and their textures. The blade might draw through Unity's normal path, the shell might need a copy of the current camera color, and the trail still needs a mod to generate moving geometry. A single success flag cannot describe all three.

## Why the conversion has two parts

The Built-in Render Pipeline can supply data implicitly. For example, a GrabPass can make the image drawn so far available to a later pass. In URP the correct image depends on the renderer, the camera, the eye and the point in the frame. The converter can identify the read from compiled code. Only the running game can supply that frame's pixels.

For a shell that distorts the scene behind it, a URP opaque image might be a useful approximation. It omits earlier transparent objects. If the effect needs an exact named capture, the consumer needs a matching producer at the right time. The runtime reports which treatment it can actually provide and holds a group when none qualifies.

## System map

```mermaid
flowchart TD
    App["Prefab mod or tool"]
    Chart["Vivify<br/>Chart and effects"]
    Inputs["ShaderConversion.URP<br/>Shared scene inputs"]
    Plugin["BeatShaderRuntime<br/>Shared host"]
    Adapter["ShaderConversion.Unity<br/>Bindings and passes"]
    Converter["ShaderConversion<br/>Bundles and rules"]
    Core["ShaderConversion.Core<br/>Bytecode analysis"]
    Engine["Unity and URP<br/>Draws and Render Graph"]
    App -->|Original bytes| Converter
    App -->|Prepare a prefab| Adapter
    Plugin -->|Hosts| Adapter
    Adapter --> Converter
    Adapter -->|Schedules| Engine
    Chart -->|Bundle and chart| Converter
    Chart -->|Schedules its effects| Engine
    Chart -->|Scene requests| Inputs
    App -->|Mod-owned renderer| Inputs
    Inputs -->|Camera inputs| Engine
    Converter --> Core
```

The arrows show calls and ownership. The consuming mod owns its scene objects. The [runtime plugin](../RuntimeMod/README.md) publishes a shared provider through the adapter, so a consumer can discover it without referencing the plugin assembly. Tools such as the CLI can stop at portable conversion. The core has no Unity dependency.

## Shared scene inputs

The [standalone loader](RENDERING.md#static-mesh-scene-inputs) and the [stereo scene planner](../ShaderConversion/Bundles/BundleConverter.StereoBlit.cs) share the analysis of original passes, draw owners and camera inputs. A saber, wall or other prefab can use this analysis without a chart. The loader keeps the original shader available and gives the shared runtime a private pass for each eligible draw. A chart host supplies its actual pass indices and owns effect ordering.

Every mod that owns a renderer feature can use the same [URP library](../ShaderConversion.URP/README.md). It consumes a stereo plan and supplies the inputs those programs read. The library has no dependency on a chart format or game plugin. The caller selects its cameras, owns its objects and schedules any fullscreen effects.

For example, a custom wall and a saber can request the same opaque image. Each keeps a separate handle. The camera supplies the image once, and the last reader closes the binding. Removing one asset leaves the other active. A stock object missing from the camera's depth stays absent.

## Pick the smallest route that fits

Vivify owns its scene cameras, effect order and draw calls. Its [Windows 2021 integration](../Integrations/Vivify/README.md#which-bundle-loads) calls the portable library during level setup. It can prepare [native particle passes](VIVIFY.md#particle-renderers) and recover [authored text materials](VIVIFY.md#textmeshpro-fonts). Vivify enqueues the shared producers from its renderer feature. Its scene stays under Vivify's ownership.

| When | What the Vivify path does |
| --- | --- |
| Level setup | Check the original CRC, collect the selected chart's draws and potential input overrides, then prepare one compatible set of bytes and binding decisions. Two difficulties can require different plans. |
| Unity load | Pass the original or rewritten bytes to `AssetBundle.LoadFromMemory`. The loader leaves the file intact and keeps no converted bundle cache between levels. |
| Camera rendering | Let URP draw native passes. Supply only the [live inputs](VIVIFY.md#during-rendering) requested by the plan, such as a depth texture, a light buffer or an ordered capture. |
| Level exit | Retire the level's texture bindings, histories and buffers. A later level prepares its own inputs. |

| Question | Entry point | Result you must handle |
| --- | --- | --- |
| Can this bundle convert without any shader service at runtime? | `BundleConverter.ConvertForDirectLoad` | Complete direct output or a diagnostic. Other routes may still work. |
| What can the converter transform and what inputs will it need? | `BundleConverter.Convert` or `ConvertAsync` | Byte array, per-shader reports, diagnostics and runtime obligations. |
| Does a custom asset need camera inputs through a renderer feature you own? | [Shared URP inputs](../ShaderConversion.URP/README.md) | One handle per prepared asset. Use an empty draw list for a scene with no fullscreen effects. |
| Does the caller own a chart's objects, cameras and fullscreen draws? | [`PrepareStereoRendering` or `PrepareStereoRenderingWithRepairs`](VIVIFY.md#before-the-level) | A chart-specific plan with optional replacement bytes, scene blockers, required inputs and a decision for every requested material and pass. |
| Does a loader need field upgrades, a shader-free bundle or optional script removal? | `BundleUpdater.Update` or `UpdateAsync` | [Bundle preparation](../ShaderConversion/README.md#bundle-preparation) reports field changes, script removal and shader conversion separately. |
| Can a loader prepare different treatments for different renderers? | `PreparedCurrentUrpForwardBundle.PrepareStandaloneAsset` | A completed update and the optional objects needed to load and bind it. |
| Can the loader isolate unsupported shaders with verified local references? | `PrepareStandaloneAssetWithLocalShaderRecovery` | An explicit partial result may be available. Affected groups still need to be held. |
| Are several archives linked by original dependencies? | [Original-content plans](../ShaderConversion.Unity/README.md#experimental-original-content-load-only-ownership) | A distinct experimental graph and lease contract. |

Choose one entry point for the asset. Prepared standalone conversion accepts original bytes and performs the necessary portable work itself. Running a general conversion first duplicates work and can lose the association with the source.

## Ownership across the pipeline

The following lifecycle applies to a **prepared prefab**. In the [Vivify lifecycle](VIVIFY.md#during-rendering), the level retains the chart plan and each camera supplies its own image, eye data and history at the scheduled draw.

| Phase | Owner | What crosses the boundary |
| --- | --- | --- |
| Read | Consumer | Original UnityFS bytes, resource limits, optional input policies and cancellation. |
| [Convert](CONVERSION.md) | Converter and Core | A new archive when eligible, object identities, program and binding reports, diagnostics. |
| [Prepare](RENDERING.md#prepare-before-loading) | Adapter called by consumer | Native load bytes, object addresses and any required companion archives. CPU work can run before gameplay. |
| Bind | Consumer on the Unity thread | Exact loaded objects, source prefab, inactive projection, owned scene clone and camera policy. |
| Register | Consumer's client | Lifetime handles and per-group decisions. The shared host reserves resources across its clients. |
| Render | Unity, URP and the adapter | View-specific inputs, native draws and any scheduled compatibility passes. |
| Release | Consumer and host | Registrations and views drain before borrowed assets can be released. |

The [rendering pipeline](RENDERING.md) follows one asset through these transitions. The [consumer guide](../RuntimeMod/README.md#prepared-consumer-flow) shows how to acquire the service and retain the correct handles.

## What each result proves

- **Conversion** answers whether the selected program changes and preservation checks succeeded. A rejected strict bundle can contain useful reports without output bytes.
- **Loading** resolves serialized objects in Unity. The loader must still match the actual Shader and Material instances to their preparation records.
- **Prefab registration** selects a path for each independently owned group. `Working`, `Degraded` and `Blocked` describe the treatment. `Ready` tells the caller whether that treatment is available right now.
- **Chart preparation** reports [fullscreen selector decisions](VIVIFY.md#read-the-result) separately from scene requirements. A retained selector can point at a repaired pixel program. A shared material can still use its original shader.
- **Rendering** is observed at a particular draw, camera and time. An animated trail needs moving geometry. A fullscreen effect may sample camera color, a named texture, an earlier frame or no texture at all. Check what the selected program reads and verify both eyes. See [player verification](../verification/release-cases.md).

## Source map

| Area | Start reading here |
| --- | --- |
| UnityFS and serialized objects | [Bundle entry points](../ShaderConversion/Bundles/), [serialization](../ShaderConversion/Serialization/) |
| Compiled Direct3D shader bytecode (DXBC) | [Bytecode](../ShaderConversion.Core/Bytecode/), [analysis](../ShaderConversion.Core/Analysis/), [program records](../ShaderConversion/Programs/) |
| Route selection and preservation | [Rules](../ShaderConversion/Rules/), [proofs](../ShaderConversion/Proofs/), [result types](../ShaderConversion/Bundles/BundleConversionResult.cs) |
| Scene inputs for all mods | [Public entry point](../ShaderConversion.URP/StereoSceneInputs.cs), [lighting](../ShaderConversion.URP/StereoSceneLighting.cs), [scene color](../ShaderConversion.URP/SceneColor.cs) |
| Vivify scenes and fullscreen effects | [Stereo plan](../ShaderConversion/Bundles/BundleConverter.StereoBlit.cs), [chart loader](../Integrations/Vivify/BSLOP/BlitBundleLoader.cs), [camera inputs](../Integrations/Vivify/BSLOP/SceneInputs.cs) |
| Prepared Unity assets | [Contracts](../ShaderConversion.Unity/Contracts/), [backend](../ShaderConversion.Unity/Backend/), [fallback shader sources](../ShaderConversion.Unity/FallbackShaders/) |
| Camera and draw lifetimes | [Runtime](../ShaderConversion.Unity/Runtime/), [input binding](../ShaderConversion.Unity/Inputs/), [render passes](../ShaderConversion.Unity/Rendering/) |
| Shared services | [BSIPA plugin](../RuntimeMod/Plugin.cs), [provider](../RuntimeMod/RuntimeService.cs) |
| Local tools | [CLI](../ConversionCli/Program.cs), [preview](../PreviewMod/README.md), [verification](../verification/README.md) |

The [URP pass-routing experiment](../ShaderConversion.UrpPassRouting/README.md) is a standalone project. It can edit a supported pass tag on an already qualified tree. The main converter and adapter do not invoke it by default.
