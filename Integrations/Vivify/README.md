# Vivify for Beat Saber 1.47

This experimental integration lets [Vivify at e808fab](https://github.com/StevenTheDemon/Vivify/tree/e808fab0e39b5ce298d4d511fc6045c2ba0fb4d4) load legacy Windows 2021 bundles on Beat Saber 1.47. It calls BSLOP when a level loads. Keep the original bundle and its declared checksum in the map. There is no offline conversion step.

The [patch](Vivify-1.47.patch) changes only `Managers/AssetBundleManager.cs`. It selects the checksum for the chosen file and calls [`CompatibleAssetBundle.LoadFromFile(path, crc)`](../../ShaderConversion.URP/README.md#load-a-bundle). The result is a normal Unity `AssetBundle`.

The shared library owns conversion, automatic shader inputs and their cleanup. Vivify keeps its existing asset enumeration, chart events, cameras, effects and `Unload(true)`. The same bundle and target produce the same conversion across difficulties.

The manifest still lists AssetBundleLoadingTools (ABLT). The [pinned bundle manager](https://github.com/StevenTheDemon/Vivify/blob/e808fab0e39b5ce298d4d511fc6045c2ba0fb4d4/Vivify/Managers/AssetBundleManager.cs#L121-L131) calls Unity directly, so changing [ABLT’s loading helpers](https://github.com/BeatSaber-Latest-Modpack/AssetBundleLoadingTools/blob/83b6d9f7bb904356e319f493bf4a5df06a54359c/AssetBundleLoadingTools/Utilities/AssetBundleExtensions.cs#L19-L85) alone would miss this path. Give one converter the original archive. Passing already converted bytes to another converter risks changing the shaders twice.

## Use the integration

Use Beat Saber `1.47.0_38915`, Unity `6000.3.19f1`, Direct3D 11 and active Single Pass Instanced XR. The [manifest](Vivify.manifest.json) lists the required mods. Map dependencies are separate.

1. [Build the plugin](#build-from-source) against the matching game and mod references. With the game closed, back up any files you will replace. Keep one `Plugins/Vivify.dll`. Put the matching `ShaderConversion.dll`, `ShaderConversion.Core.dll`, `ShaderConversion.URP.dll` and [player-compatible dependencies](../../ShaderConversion/DEPENDENCY-LICENSES.txt) in `Libs`.
2. Load a level normally with Heck debug mode off. Look for `[BSLOP] source=` in the game log. Use the table below if the line is missing.
3. Inspect the scene and fullscreen effects in each eye at the times the chart uses them. Check any `[BSLOP] degraded:` lines against the [rendering contract](../../docs/VIVIFY.md#read-the-setup-log).

## Which bundle loads

The pinned build looks for `bundleWindows6000_3.vivify` first. If that file is absent, the fallback order is Windows 2021, 2022, 6000_0 and 2019. Only `bundleWindows2021.vivify` enters the BSLOP loader.

| Selected path | Behavior |
| --- | --- |
| Normal Windows 2021 load on D3D11 with URP and active Single Pass Instanced XR | The shared loader checks the source CRC and prepares the bundle and its shader inputs in memory. |
| Normal Windows 2021 load outside that rendering configuration | Unity loads the original file with the declared CRC. There is no conversion setup line. |
| Any other selected bundle | Vivify uses its normal file loader. |
| Heck debug mode | Vivify loads the selected file directly, bypassing conversion and the chart CRC check. |

Both normal Windows 2021 paths require a nonzero `_windows2021` checksum. A missing or mismatched checksum stops the load. Keep the chart's original value. A failed conversion does not trigger a retry with unchecked bytes.

## Build from source

Use a clean, disposable copy of the pinned fork. The project reads the patched source directly and emits one plugin. It never runs the upstream installer. Supply a matching game with the mod references available under `Plugins`. Set `-p:PluginsDir=/path/to/refs` to supply them from another directory. Use one .NET SDK for the converter, shared library and plugin.

From the BSLOP root in fish, set `fork` to the directory containing the fork's `Vivify.sln`.

```fish
set fork "/absolute/path/to/Vivify-e808fab"
set game "/absolute/path/to/Beat Saber"
set patchfile "$PWD/Integrations/Vivify/Vivify-1.47.patch"
set libs "$PWD/ShaderConversion/bin/Release/netstandard2.0"
set urp "$PWD/ShaderConversion.URP/bin/Release/net472/ShaderConversion.URP.dll"

patch --dry-run --fuzz=0 --batch -d "$fork" -p1 -i "$patchfile"
and patch --fuzz=0 --batch -d "$fork" -p1 -i "$patchfile"
and dotnet build ShaderConversion/ShaderConversion.csproj -c Release
and dotnet build ShaderConversion.URP -c Release "-p:BeatSaberDir=$game" "-p:BSLOPLibs=$libs"
and dotnet build Integrations/Vivify/Vivify.csproj -c Release \
    "-p:VivifyDir=$fork" "-p:BeatSaberDir=$game" "-p:SceneInputsAssembly=$urp"
```

The plugin is written to `Integrations/Vivify/bin/Release/net48/Vivify.dll`. The converter pair is in `ShaderConversion/bin/Release/netstandard2.0/`.

Use one copy of the URP library for all mods. For a prebuilt set, pass `-p:BSLOPLibs=/path/to/Libs` to the Vivify build. The plugin references only `ShaderConversion.URP.dll` from that set. Use `SceneInputsAssembly` to override its path. The shared library still needs the portable pair at runtime. Check for compatible copies of `AssetsTools.NET`, `K4os.Compression.LZ4`, `System.Buffers`, `System.Memory`, `System.Numerics.Vectors` and `System.Runtime.CompilerServices.Unsafe` in the player. Use .NET Framework compatible builds of these dependencies. The .NET Standard build can select different NuGet binaries.

Keep [the upstream license](LICENSE.Vivify.txt), the [BSLOP license](../../LICENSE), [dependency licenses](../../ShaderConversion/DEPENDENCY-LICENSES.txt) and [third-party notices](../../ShaderConversion.Core/THIRD-PARTY-NOTICES.txt) with redistributed files.

The side project defines `V1_47_0` and `LATEST`. It omits the obsolete `IndexMirrorByHash` patch and `MainEffectRenderer` source from the pinned fork. It builds against the game's Mono reference surface and uses the assembly publicizer at build time. Do not ship the reference assemblies.

## What to check in the player

| Effect | Expected behavior and limits |
| --- | --- |
| [Meshes and particles](../../docs/VIVIFY.md#particle-renderers) | Eligible passes draw through URP. Check the body and trail separately. Conversion preserves references but cannot supply missing geometry, script behavior or an absent AudioLink feed. |
| [Text](../../docs/VIVIFY.md#textmeshpro-fonts) | Check the authored atlas and material, inline sprites and word wrapping. The `text` count covers rewritten shaders. Serialized field changes have their own result count. The loader reports non-emissive bloom blending as degraded. |
| [Lighting](../../docs/VIVIFY.md#which-lighting-settings-apply) | A visible surface can still lack shadows. Check directional, spot and per-object lights separately. |
| Realtime reflections | Compare the mono cubemap faces and the stereo receiver. Only eligible cameras and layers receive lighting inputs. |
| [Transparency](../../docs/VIVIFY.md#a-transparent-draw-before-refraction) | Compare the sampled background with the draws already submitted. The opaque image can omit earlier transparent surfaces. |
| [Fullscreen effects](../../docs/VIVIFY.md#fullscreen-sources-and-history) | Check actual texture slices, both eyes and animated captures. The loader leaves blit scheduling, source assignment and history with the host. |

The shared loader cannot infer future events from the bundle. Test renamed or reassigned material inputs, changes in light settings and camera transitions where they occur. The build does not add any compatibility callbacks to those paths.
