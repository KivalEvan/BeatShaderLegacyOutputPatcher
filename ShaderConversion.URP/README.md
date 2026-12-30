# Shared URP inputs

`ShaderConversion.URP.dll` supplies live scene inputs for converted custom assets. A mod can use the library with a single saber, a set of notes, a wall or an entire environment. [Vivify](../Integrations/Vivify/README.md) is one client. The library references Unity, URP and the portable BSLOP contracts. It has no plugin, chart or game-assembly dependency.

Use this path when you own the renderer feature and the asset lifecycle. For direct conversions that require no live inputs, stop at the [portable converter](../ShaderConversion/README.md). For prefab registration and per-renderer recovery, see [Beat Shader Runtime](../RuntimeMod/README.md). Keep one owner for each draw.

## Build and install

Target Unity 6000.3.19f1 with URP 17.3 Render Graph and D3D11 Single Pass Instanced XR. From the repository root in fish, run

```fish
set game "/absolute/path/to/Beat Saber"
dotnet build ShaderConversion -c Release
and dotnet build ShaderConversion.URP -c Release "-p:BeatSaberDir=$game"
```

Use `-p:GameManagedDir=/path/to/Managed` for equivalent Unity references. To link an existing matching portable pair use `-p:BSLOPLibs=/path/to/Libs`. Stage one compatible set in the player's `Libs` directory.

| Assembly | Release output |
| --- | --- |
| `ShaderConversion.dll` and `ShaderConversion.Core.dll` | `ShaderConversion/bin/Release/netstandard2.0/` |
| `ShaderConversion.URP.dll` | `ShaderConversion.URP/bin/Release/net472/` |

Check the [portable dependencies](../ShaderConversion/DEPENDENCY-LICENSES.txt) against the player's Mono profile. Each mod references the same DLLs with `Private="false"`. Embedding or renaming a private copy creates separate ownership state. The library does not install a plugin or inject a renderer feature.

## Integrate one asset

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
- **Additional cameras and fullscreen effects.** Register owned offscreen targets and fullscreen materials before activation. For a camera-dependent fullscreen draw, supply the real quad placement to `Activate`, pass the actual per-eye matrices to `BeginEffects` and call `EndEffects` in the same command stream. Only request blit depth for active readers. Supply the verified replacement shader when packed normals are required. See the [host example](../Integrations/Vivify/BSLOP/SceneInputs.cs) and [rendering contract](../docs/VIVIFY.md#during-rendering).

## Verify a consumer

Check one requester, two independent requesters, opposite enqueue and release orders, a camera used by only one requester, and teardown followed by a fresh load. Inspect actual texture contents or constant-buffer values in both eyes at the consuming draw. A log showing a planned input cannot prove that the shader sampled it.
