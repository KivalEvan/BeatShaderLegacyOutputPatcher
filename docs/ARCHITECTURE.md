# BSLOP architecture

[Overview](../README.md) · [Conversion](CONVERSION.md) · [Prefab rendering](RENDERING.md) · [Vivify scenes](VIVIFY.md) · [Build instructions](DEVELOPMENT.md)

An AssetBundle carries serialized objects, references and compiled shader variants. The portable library rewrites the archive. Unity loads the resulting bytes and URP draws compatible passes directly. The consuming mod owns the objects. The shared loader manages shader inputs for the lifetime of the bundle.

Consider a saber with a solid blade, a translucent shell and a trail. The converter can preserve all three materials and their textures. The blade might draw through Unity's normal path, the shell might need a copy of the current camera color, and the trail still needs a mod to generate moving geometry. A single success flag cannot describe all three.

## Why the conversion has two parts

The Built-in Render Pipeline can supply data implicitly. For example, a GrabPass can make the image drawn so far available to a later pass. In URP the correct image depends on the renderer, the camera, the eye and the point in the frame. The converter can identify the read from compiled code. Only the running game can supply that frame's pixels.

For a shell that distorts the scene behind it, a URP opaque image might be a useful approximation. It omits earlier transparent objects. If the effect needs an exact named capture, the consumer needs a matching producer at the right time. The runtime reports which treatment it can actually provide and holds a group when none qualifies.

## System map

```mermaid
flowchart TD
    App["Prefab mod or tool"]
    Host["Vivify, SabersCore or another bundle loader"]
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
    Host -->|File, bytes or stream and optional source CRC| Inputs
    Host -->|Schedules its effects| Engine
    Inputs -->|Bundle and target capabilities| Converter
    App -->|Optional explicit plan| Inputs
    Inputs -->|Camera inputs| Engine
    Converter --> Core
```

The arrows show calls and ownership. The consuming mod owns its scene objects. The [runtime plugin](../RuntimeMod/README.md) publishes a shared provider through the adapter, so a consumer can discover it without referencing the plugin assembly. Tools such as the CLI can stop at portable conversion. The core has no Unity dependency.

## Shared scene inputs

The [standalone loader](RENDERING.md#static-mesh-scene-inputs) and the [stereo scene planner](../ShaderConversion/Bundles/BundleConverter.StereoBlit.cs) share the analysis of original passes, draw owners and camera inputs. A saber, wall or other prefab can use this analysis without a chart. The loader keeps the original shader available and gives the shared runtime a private pass for each eligible draw. A chart host supplies its actual pass indices and owns effect ordering.

[`CompatibleAssetBundle`](../ShaderConversion.URP/README.md#load-a-bundle) accepts a file, byte array or stream and an optional source CRC. Only the original bytes and supported target capabilities determine conversion. The async path snapshots those capabilities on the Unity thread, prepares the image on a worker and checks the live target again before publication. The service keeps any required inputs alive alongside the native bundle and shares a transient renderer feature across active loads. The mod needs no render callback. An existing renderer owner can use the [explicit input API](../ShaderConversion.URP/README.md#integrate-one-asset) separately.

For an unindexed load, [native URP detection](../ShaderConversion/Bundles/BundleConverter.NativeUrp.cs) runs during the existing shader scan. A fully native shader set skips legacy shader rewriting and input creation. A mixed bundle retains its tagged shaders in the binding collision checks. Serialized field upgrades can still be necessary. The pipeline tag alone says nothing about available stereo variants.

For example, a custom wall and a saber can request the same opaque image. Each keeps a separate handle. The camera supplies the image once, and the last reader closes the binding. Removing one asset leaves the other active. A stock object missing from the camera's depth stays absent.

[SabersCore](../Integrations/CustomSabersLite/README.md) releases the archive after extracting a prefab. It registers the spawned hands with the prefab’s [cached inputs](../ShaderConversion.URP/CachedAssetInputs.cs), including a separate trail source when needed. A hidden instance can return without another conversion. The feature stops submitting its passes while all registered instances are inactive. Cache eviction cannot retire inputs still used by a live instance.

## Pick the smallest route that fits

Vivify’s [Windows 2021 integration](../Integrations/Vivify/README.md#which-bundle-loads) changes one call site. The normal camera, event, asset and effect lifecycles stay in Vivify. The shared library has no reference to Vivify or its chart data.

| When | Shared load lifecycle |
| --- | --- |
| Level setup | Check the original CRC when supplied and derive one plan from the archive and target. The same archive on the same target gets the same plan across difficulties. |
| Unity load | Load the verified in-memory image, prepare identified prefab dependencies and return the native bundle. The source file stays intact. |
| Camera rendering | URP draws the converted passes. When required, the shared feature supplies [live inputs](VIVIFY.md#during-rendering) to eligible cameras. |
| Level exit | The mod calls its usual `Unload(true)`. Outside active render contexts the library releases unused resources and removes the last feature. |

| Question | Entry point | Result you must handle |
| --- | --- | --- |
| Can this bundle convert without any shader service at runtime? | `BundleConverter.ConvertForDirectLoad` | Complete direct output or a diagnostic. Other routes may still work. |
| What can the converter transform and what inputs will it need? | `BundleConverter.Convert` or `ConvertAsync` | Byte array, per-shader reports, diagnostics and runtime obligations. |
| Can the mod keep a normal Unity bundle alive through the final draw? | [`CompatibleAssetBundle`](../ShaderConversion.URP/README.md#load-a-bundle) | A standard `AssetBundle` or null on rejection. Await the task for async loads. |
| Does the mod extract one prefab and close the archive? | [`UnloadForCache`](../ShaderConversion.URP/README.md#cache-an-extracted-prefab) | Optional input handle for that prefab and its live consumers. |
| Does the caller already own a renderer feature and have verified draw contracts? | [`PrepareStereoRendering` or `PrepareStereoRenderingWithRepairs`](VIVIFY.md#before-the-level) and [`StereoSceneInputs`](../ShaderConversion.URP/README.md#integrate-one-asset) | A plan with optional replacement bytes, input requirements, blockers and decisions for explicitly supplied draws. |
| Does a loader need field upgrades, a shader-free bundle or optional script removal? | `BundleUpdater.Update` or `UpdateAsync` | [Bundle preparation](../ShaderConversion/README.md#bundle-preparation) reports field changes, script removal and shader conversion separately. |
| Can a loader prepare different treatments for different renderers? | `PreparedCurrentUrpForwardBundle.PrepareStandaloneAsset` | A completed update and the optional objects needed to load and bind it. |
| Can the loader isolate unsupported shaders with verified local references? | `PrepareStandaloneAssetWithLocalShaderRecovery` | An explicit partial result may be available. Affected groups still need to be held. |
| Are several archives linked by original dependencies? | [Original-content plans](../ShaderConversion.Unity/README.md#experimental-original-content-load-only-ownership) | A distinct experimental graph and lease contract. |

Choose one entry point for the asset. Prepared standalone conversion accepts original bytes and performs the necessary portable work itself. Running a general conversion first duplicates work and can lose the association with the source.

## Ownership across the pipeline

The following lifecycle applies to a **prepared prefab**. The [shared loader](VIVIFY.md#during-rendering) instead associates inputs directly with the native bundle.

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
- **Scene preparation** reports input requirements separately from [explicit fullscreen decisions](VIVIFY.md#read-the-result). A material can keep its original program when no safe rewrite is proven.
- **Rendering** is observed at a particular draw, camera and time. An animated trail needs moving geometry. A fullscreen effect may sample camera color, a named texture, an earlier frame or no texture at all. Check what the selected program reads and verify both eyes. See [player verification](../verification/release-cases.md).

## Source map

| Area | Start reading here |
| --- | --- |
| UnityFS and serialized objects | [Bundle entry points](../ShaderConversion/Bundles/), [serialization](../ShaderConversion/Serialization/) |
| Compiled Direct3D shader bytecode (DXBC) | [Bytecode](../ShaderConversion.Core/Bytecode/), [analysis](../ShaderConversion.Core/Analysis/), [program records](../ShaderConversion/Programs/) |
| Route selection and preservation | [Rules](../ShaderConversion/Rules/), [proofs](../ShaderConversion/Proofs/), [result types](../ShaderConversion/Bundles/BundleConversionResult.cs) |
| Scene inputs for all mods | [Shared loader](../ShaderConversion.URP/CompatibleAssetBundle.cs), [renderer feature](../ShaderConversion.URP/SceneInputFeature.cs), [lighting](../ShaderConversion.URP/StereoSceneLighting.cs), [scene color](../ShaderConversion.URP/SceneColor.cs) |
| Vivify integration | [Load-site patch](../Integrations/Vivify/Vivify-1.47.patch) and [build instructions](../Integrations/Vivify/README.md) |
| Prepared Unity assets | [Contracts](../ShaderConversion.Unity/Contracts/), [backend](../ShaderConversion.Unity/Backend/), [fallback shader sources](../ShaderConversion.Unity/FallbackShaders/) |
| Camera and draw lifetimes | [Runtime](../ShaderConversion.Unity/Runtime/), [input binding](../ShaderConversion.Unity/Inputs/), [render passes](../ShaderConversion.Unity/Rendering/) |
| Shared services | [BSIPA plugin](../RuntimeMod/Plugin.cs), [provider](../RuntimeMod/RuntimeService.cs) |
| Local tools | [CLI](../ConversionCli/Program.cs), [preview](../PreviewMod/README.md), [verification](../verification/README.md) |

The [URP pass-routing experiment](../ShaderConversion.UrpPassRouting/README.md) is a standalone project. It can edit a supported pass tag on an already qualified tree. The main converter and adapter do not invoke it by default.
