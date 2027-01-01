# Shared URP inputs

`ShaderConversion.URP.dll` supplies live scene inputs for converted custom assets. A mod can use the library with a single saber, a set of notes, a wall or an entire environment. [Vivify](../Integrations/Vivify/README.md) is one client. The library references Unity, URP and the portable BSLOP contracts. It has no plugin, chart or game-assembly dependency.

Use the [shared loader](#load-a-bundle) for a standard Unity bundle. For direct conversions that need no live inputs, use the [portable converter](../ShaderConversion/README.md). For prefab registration and per-renderer recovery, see [Beat Shader Runtime](../RuntimeMod/README.md). Choose one owner for each draw.

## Build and install

Target Unity 6000.3.19f1 with URP 17.3 Render Graph and D3D11 Single Pass Instanced XR. From the repository root in fish, run

```fish
set game "/absolute/path/to/Beat Saber"
dotnet build ShaderConversion -c Release
and dotnet build ShaderConversion.URP -c Release "-p:BeatSaberDir=$game"
```

Use `-p:GameManagedDir=/path/to/Managed` for equivalent Unity references, including the AssetBundle, XR, UI and TextMeshPro assemblies. To link an existing portable pair use `-p:BSLOPLibs=/path/to/Libs`. Stage one compatible set in the player’s `Libs` directory.

| Assembly | Release output |
| --- | --- |
| `ShaderConversion.dll` and `ShaderConversion.Core.dll` | `ShaderConversion/bin/Release/netstandard2.0/` |
| `ShaderConversion.URP.dll` | `ShaderConversion.URP/bin/Release/net472/` |

Check the [portable dependencies](../ShaderConversion/DEPENDENCY-LICENSES.txt) against the player’s Mono profile. Each mod references the same DLLs with `Private="false"`. Embedding or renaming a private copy creates separate ownership state.

## Load a bundle

Call [`CompatibleAssetBundle`](CompatibleAssetBundle.cs) on the Unity thread during setup. Pick one source and wait for a successful load before exposing any objects. Both forms return a normal Unity bundle. The asynchronous form wraps the result in a `Task<AssetBundle?>`.

| Source | Synchronous | Asynchronous |
| --- | --- | --- |
| File path | `LoadFromFile(path, crc)` | `LoadFromFileAsync(path, crc, cancellationToken)` |
| Byte array | `LoadFromMemory(bytes, crc)` | `LoadFromMemoryAsync(bytes, crc, cancellationToken)` |
| Readable stream | `LoadFromStream(stream, crc)` | `LoadFromStreamAsync(stream, crc, cancellationToken)` |

All six methods accept an optional `uint? crc`. Pass the original Unity content CRC when the asset declares one. Omit the argument or pass `null` for a source without a checksum. Explicit zero and mismatches fail. [Vivify](../Integrations/Vivify/README.md#which-bundle-loads) requires a checksum and still uses the original checked `LoadFromFile(string, uint)` overload.

For example, a mod with a stream and no published checksum can load it inside an async setup method.

```csharp
AssetBundle? bundle = await ShaderConversion.URP.CompatibleAssetBundle.LoadFromStreamAsync(
    stream, cancellationToken: token);
if (bundle == null) return;
// Keep using Unity's normal LoadAsset and Instantiate calls.
// After the last draw and after disposing the instances:
bundle.Unload(true);
```

- Keep the file stable until completion. The synchronous memory call borrows the array for the call. The async memory call takes a private snapshot before returning control, so you can reuse the original array immediately. The [converter’s input limit](../ShaderConversion/Bundles/BundleConversionResult.cs) is 256 MiB for prepared files, byte arrays and streams.
- Give the loader exclusive access to a stream until completion. It reads from the current position to the end, restores the starting position on seekable streams and leaves the stream open. A forward-only stream advances by the bytes read. [The reader](BundleReader.cs) buffers a forward-only stream in blocks and joins them at EOF, which can briefly require twice the input size. After the call finishes, you can dispose the stream even while the bundle is in use.
- Async calls take an optional `CancellationToken`. Await the task without blocking Unity’s thread. Cancellation during a native load waits for Unity to finish and unloads any unpublished bundle. The task then reports cancellation. Expected source, conversion and native load failures return `null`.

On D3D11 with active Single Pass Instanced XR and URP, the loader prepares a private image and supplies the required scene inputs. The async path performs source reads and conversion on a worker. Unity creates the native bundle and binds inputs on the Unity thread. Other modes use Unity’s native file or memory loader, with streams first copied into memory. A supplied CRC applies only to the original source. Never retry a rejected source unchecked. A successful load can include [reported approximations](../docs/COVERAGE.md).

Keep the handle alive while instances render. A plain `Unload(false)` can leave objects alive without the handle that owns their inputs. For a retained prefab, use [`UnloadForCache`](#cache-an-extracted-prefab). The loader sweeps unloaded handles outside rendering contexts, including on the next load, scene unload and render boundary. It removes the transient feature after the last user. It does not modify renderer data assets or require a plugin. See [the loader](CompatibleAssetBundle.cs) and [feature](SceneInputFeature.cs).

The loader uses typed shader and prefab dependencies. A matching SPI fragment can read a per-eye camera bank while its vertex stage retains the host’s transform. The bundle alone cannot establish a future blit source, previous frame, draw order or writer. Those remain under the caller’s normal rendering rules.

## Native URP bundles

All six entry points share [one pipeline check](../ShaderConversion/Bundles/BundleConverter.NativeUrp.cs). For a recognized shader layout, every SubShader must declare exactly one [`RenderPipeline` tag](https://docs.unity3d.com/6000.3/Documentation/Manual/SL-SubShaderTags.html) with value `UniversalPipeline` and contain only ordinary draw passes. File extensions, shader names and pass tags cannot establish that contract. GrabPass, UsePass and ambiguous declarations stay on the normal path.

Unity can pack an untagged terminal fallback alongside a URP shader. The shortcut accepts such a dependency only when the local pointer and fallback name agree and the dependency has no other use, such as a directly loadable shader or material assignment. A mixed bundle keeps native shader names in the collision checks and evaluates the other shaders normally.

`load=native-urp` means shader conversion and compatibility inputs were skipped. Source CRC checks, inspection and required serialized field upgrades still run. With no field changes the loader uses the input bytes unchanged. A URP tag does not guarantee a stereo variant, a supported device or a visible result. Hosts with explicit draw indices keep the indexed planner.

## Cache an extracted prefab

A mod that keeps one prefab after closing its archive can transfer input ownership on the Unity thread. After a successful extraction, store the returned handle with that prefab. The helper calls `Unload(false)` itself. Release a failed extraction with `bundle.Unload(true)`.

```csharp
var inputs = CompatibleAssetBundle.UnloadForCache(bundle, prefab);

// For each spawn, register the object that actually toggles on and off.
var instance = UnityEngine.Object.Instantiate(prefab);
inputs?.Track(instance);
```

The handle is null when the asset needs no live inputs. Register independently activated parts separately. If a part borrows another asset’s material, register it with that source too. [SabersCore](../Integrations/CustomSabersLite/README.md) does this for trails. Registration is idempotent. Inactive instances retain their registration without scheduling passes. Destroy the prefab on eviction and destroy instances when finished. The library retires the inputs after both the cached source and its last registered instance have been destroyed.

## Integrate one asset

The following lower-level route is for a host that already owns a renderer feature and can prove the draw contracts. Use it independently of the shared loader. Do not register the same asset twice.

1. Prepare the original bytes once before gameplay. Pass actual fullscreen draws or `Array.Empty<StereoBlit>()` for geometry alone. Offer only inputs and optional repairs that the host can support. If supplied, the CRC belongs to the original bytes.
2. Reject an input or scene-color blocker. Check each requested draw and any reported approximations. A successful plan can still have unsupported draws. A color alias can require work even with no input flags.
3. On the Unity thread, call [`StereoSceneInputs.Prepare`](StereoSceneInputs.cs) before loading. Load `plan.BundleBytes ?? original` and register any required objects. A null handle means this library has no scene work for this plan. The host still owns effects, material values, history, native features and object creation.
4. Activate the handle before exposing the objects. Call `Enqueue` from your feature's `AddRenderPasses` only for the intended cameras. Keep the handle and its resources alive until the final camera has finished.
5. On failure or teardown, stop submitting, dispose the handle on the Unity thread, then release the objects and bundle. Prepare again from the originals when ownership or renderer capabilities change.

This example covers a geometry-only asset with a validated two-eye viewport, no fullscreen effects and a host that can supply directional lighting. The caller has already checked the plan and any required material bindings.

```csharp
using ShaderConversion;
using ShaderConversion.URP;
using UnityEngine.Rendering.Universal;

sealed class SceneOwner : System.IDisposable
{
    readonly StereoSceneInputs? inputs;

    public SceneOwner(StereoBlitResult plan)
    {
        inputs = StereoSceneInputs.Prepare(plan);
    }

    // Call after loading and binding, before the first camera.
    public void Activate() => inputs?.Activate();

    public void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData data)
        => inputs?.Enqueue(renderer, ref data);

    public void Dispose() => inputs?.Dispose();
}
```

Keep this owner separate from the plan's byte array. The shared library retains the required input descriptions. It does not retain the archive or parse it in a render callback.

## Shared resources and limits

- **Lighting.** Compatible owners share a constant buffer and a publication interval for each camera render. Omit `automaticLighting` to follow an explicit policy supplied for the same view. Without a policy, the optional second directional contribution stays off. Pass `stableLayers: true` only for a verified stable layer configuration. Use `PrepareLayeredLighting` on actual owned clones before drawing. Release those bindings before recycling the clones.
- **Scene color.** Multiple readers can share a named opaque image. The last reader retires the bindings after any late particle draw. Coordinate aliases with other producers for the duration of the draw. Disposing a handle preserves textures and texel sizes that another producer has since published.
- **Depth.** A depth-only request needs no color alias. When a custom reader needs the private opaque depth pass, that pass requests an intermediate target from URP so the sampled image and XR draw use the same orientation. A camera otherwise drawing directly to the headset may incur an additional resolve. Only eligible caster passes contribute. Missing stock saber depth remains absent.
- **Ordering.** Supply the renderer's actual opaque and transparent layer masks for plans requiring ordered readers or late particles. Tagged lists use the camera's cull, so visibility and layer separation remain the host's responsibility. An opaque copy cannot reproduce arbitrary per-object GrabPass ordering. Report the approximation.
- **Conflicts.** The library rejects incompatible light banks, contradictory explicit lighting policies, conflicting texture and texel-size names, and incompatible ordered capture requirements. Handle a rejected request before exposing that asset. Never clear another client's resources to make a request fit.
- **Bundle identities.** Unity can reject simultaneous archives with the same internal file name, even under different paths. The loader preserves those identities and keeps earlier owners alive if the next load fails. Finish using the conflicting bundle before loading its replacement.
- **Additional cameras and fullscreen effects.** Register owned offscreen targets and fullscreen materials before activation. For a camera-dependent fullscreen draw, supply the real quad placement to `Activate`, pass the actual per-eye matrices to `BeginEffects` and call `EndEffects` in the same command stream. Only request blit depth for active readers. Supply the verified replacement shader when packed normals are required. See the [manual input API](StereoSceneInputs.cs) and [rendering contract](../docs/VIVIFY.md#during-rendering).

## Verify a consumer

Check one requester, two independent requesters, opposite enqueue and release orders, a camera used by only one requester, and teardown followed by a fresh load. Inspect actual texture contents or constant-buffer values in both eyes at the consuming draw. A log showing a planned input cannot prove that the shader sampled it.
