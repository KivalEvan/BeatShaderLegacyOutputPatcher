# Vivify for Beat Saber 1.47

This experimental build integrates BSLOP into [StevenTheDemon's Vivify fork at e808fab](https://github.com/StevenTheDemon/Vivify/tree/e808fab0e39b5ce298d4d511fc6045c2ba0fb4d4). It reuses Vivify's chart events, prefab pools and URP renderer. The [patch](Vivify-1.47.patch) connects the Windows 2021 loader and adjusts the camera, capture and effect lifetimes. [BSLOP](BSLOP) contains the integration code. The [stereo contract](../../docs/VIVIFY.md) explains what the converter changes.

## Use the integration

Use Beat Saber `1.47.0_38915`, Unity `6000.3.19f1`, Direct3D 11 and active Single Pass Instanced XR. The [manifest](Vivify.manifest.json) lists the required mods. Map dependencies are separate.

1. Build against the matching game and mod references. With the game closed, keep one `Vivify.dll` in `Plugins` and one compatible converter pair and dependencies in `Libs`. The prefab adapter and Beat Shader Runtime are optional for other consumers.
2. Load a level normally with Heck debug mode off. Vivify keeps its native selection order. When it selects the Windows 2021 fallback, check the [setup fields](../../docs/VIVIFY.md#read-the-setup-log).
3. Inspect the relevant scene and fullscreen draws in both eyes at their authored times. The loader leaves the original map files intact.

## Build from source

Use a clean, disposable copy of the pinned fork. The project reads the patched source directly and emits one plugin. It never runs the upstream installer. Supply a matching game with the mod references available under `Plugins`. Set `-p:PluginsDir=/path/to/refs` to supply them from another directory. Use the same .NET SDK for both builds.

From the BSLOP root in fish, set `fork` to the directory containing the fork's `Vivify.sln`.

```fish
set fork "/absolute/path/to/Vivify-e808fab"
set game "/absolute/path/to/Beat Saber"
set patchfile "$PWD/Integrations/Vivify/Vivify-1.47.patch"

patch --dry-run --fuzz=0 --batch -d "$fork" -p1 -i "$patchfile"
and patch --fuzz=0 --batch -d "$fork" -p1 -i "$patchfile"
and dotnet build ShaderConversion/ShaderConversion.csproj -c Release
and dotnet build Integrations/Vivify/Vivify.csproj -c Release \
    "-p:VivifyDir=$fork" "-p:BeatSaberDir=$game"
```

To use an existing matching converter pair, set `-p:BSLOPLibs=/path/to/Libs`. Use .NET Framework compatible dependencies in the player. The .NET Standard build can select different NuGet binaries. Keep [the upstream license](LICENSE.Vivify.txt), the BSLOP license, dependency licenses and third-party notices with redistributed files.

The side project defines `V1_47_0` and `LATEST`. It omits the obsolete `IndexMirrorByHash` patch and `MainEffectRenderer` source from the pinned fork. It builds against the game's Mono reference surface and uses the assembly publicizer at build time. Do not ship the reference assemblies.

## Boundaries

The loader requires a nonzero `_windows2021` CRC for the selected 2021 file. Inactive XR, multipass and other graphics APIs stay on Vivify's file loader. Heck debug mode retains its upstream direct loading path. Windows 2019 conversion is outside this integration.

The adapter uses the lighting and color approximations in [the rendering contract](../../docs/VIVIFY.md). Fullscreen draws sample the entire source image even when a material stores zero tiling. The draw uses a temporary property block. Object materials keep their own texture transforms. Eligible mesh and particle base passes use the native URP draw list. Matching warmup entries follow a retagged unlit pass. Eligible unlit shaders can keep global numeric inputs and the optional AudioLink texture. The loader leaves these bindings to Unity. A map can load without a provider and still lack its audio response. Other effects can require the camera color, light inputs or additional draws. Inspect each active draw with the inputs it actually reads.

On Beat Saber `1.47.0_38915` with Unity `6000.3.19f1`, eligible terrain, sprites, note materials and particles can use their authored stereo variants. The adapter can request stock camera depth, use URP environment color and select a shader’s own disabled branch for unavailable light volumes. Soft particles and additional vertex lights must remain off on paths that rely on their absence. A mod that changes these assumptions during playback can invalidate the result. Material references and script components stay in the bundle.

On a verified host the converter can route [ordered and instanced unlit particle passes](../../docs/VIVIFY.md#particle-renderers) through Unity's native renderer. It can also restore a [legacy TextMeshPro material reference](../../docs/VIVIFY.md#textmeshpro-fonts) before Vivify checks for a fallback font. The asset supplies the font, atlas and styling.

The loader reports **degraded** when a qualifying sprite blends with the current destination in place of an anonymous background capture. It checks ownership, both shader variants and chart writes before loading. This can preserve earlier transparent lettering, but multisampling, overlapping fragments in a draw or runtime opacity outside 0 to 1 can change the result. The log identifies this case with `anonymous sprite background uses destination blending`.

A named or per-draw capture can depend on earlier transparent draws. The stock opaque image cannot reproduce that timing. A material kept on its prior route may therefore still be missing or look different.

Packed fullscreen effects are experimental. The loader checks material use and chart ordering before requesting a private two-eye source or history binding. A history effect waits for its first valid write and skips frames where the texture or viewport is incompatible. Shared materials, procedural sources and other texture bindings may retain the original program. Missing shaders and external animation scripts are outside this repair.
