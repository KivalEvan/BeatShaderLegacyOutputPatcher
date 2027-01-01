# CustomSabersLite for Beat Saber 1.47

Apply [the patch](SabersCore-1.47.patch) to [SabersCore 1.1.2](https://github.com/qqrz997/SabersCore/tree/a2be20e0931f9710ddd3009a68943a759aec1aaa). Use [CustomSabersLite 1.1.0](https://github.com/qqrz997/CustomSabersLite/tree/3edeb26ca5dfda4560cfeb1fa70b80c15bccabcd) unchanged. The game, menu, model selection, colors and trail generation remain with the original mods. Earlier custom builds that use a different ownership API need a matching pair of plugins.

| Input | Owner and loading path |
| --- | --- |
| `.saber` | SabersCore passes the file to `CompatibleAssetBundle.LoadFromFileAsync` and loads `_CustomSaber`. |
| `.whacker` | SabersCore reads the package metadata and passes the selected PC entry to `LoadFromStreamAsync` before loading `_Whacker`. Existing format restrictions still apply. |
| `.saber2` | SabersCore loads the native URP package directly. BSLOP never opens or converts it. |

The patch re-enables the two legacy extensions in discovery. Neither legacy call supplies a CRC. The mod’s file hash identifies a selection and is unrelated to Unity’s content checksum. BSLOP [checks the shaders in the bundle](../../ShaderConversion.URP/README.md#native-urp-bundles) even when the container uses a legacy extension.

SabersCore [releases the archive into its prefab cache](../../ShaderConversion.URP/README.md#cache-an-extracted-prefab) after extraction. A spawned pair registers both hands with the cache entry. A borrowed trail also registers with its source. BSLOP owns rendering inputs and camera lifetimes. The consumer supplies no render callbacks or shader rules.

## Build the pair

Use disposable, clean copies of the two linked source revisions. Stage a matching Beat Saber reference tree with `Beat Saber_Data/Managed`, `Libs` and `Plugins`. Keep it separate from the playing installation because upstream build tasks can write to their target directories.

The tested reference set uses BSIPA 4.3.8, BSML 1.14.2, SiraUtil 3.5.2 and [AssetComponents 0.1.1](https://github.com/qqrz997/AssetComponents/tree/76df2a55ef12fe3286af5968c23857df24a24a18). Include `Libs/AssetComponents.dll`, `Plugins/AssetComponents.manifest`, the compression libraries required by SabersCore and their manifests. The patched pair has no dependency on AssetBundleLoadingTools. Other installed mods can still need it.

From the BSLOP repository root in fish, set the three paths to your disposable directories.

```fish
set game "/absolute/path/to/Beat Saber references"
set core "/absolute/path/to/SabersCore"
set lite "/absolute/path/to/CustomSabersLite"
set delta "$PWD/Integrations/CustomSabersLite/SabersCore-1.47.patch"
set libs "$PWD/ShaderConversion/bin/Release/netstandard2.0"
set props -c Release "-p:BeatSaberDir=$game" -p:DisableCopyToGame=true \
    -p:DisableZipRelease=true -p:AutomaticallyUseReferenceAssemblyPackages=false

patch --dry-run --batch --fuzz=0 -d "$core" -p1 -i "$delta"
and patch --batch --fuzz=0 -d "$core" -p1 -i "$delta"
and dotnet build ShaderConversion -c Release
and dotnet build ShaderConversion.URP -c Release "-p:BeatSaberDir=$game" "-p:BSLOPLibs=$libs"
and cp "$libs"/{ShaderConversion,ShaderConversion.Core,AssetsTools.NET,K4os.Compression.LZ4}.dll "$game/Libs/"
and cp ShaderConversion.URP/bin/Release/net472/ShaderConversion.URP.dll "$game/Libs/"
and dotnet build "$core/SabersCore/SabersCore.csproj" $props
and cp "$core/SabersCore/bin/Release/net472/SabersCore.dll" "$game/Plugins/"
and dotnet build "$lite/CustomSabers/CustomSabersLite.csproj" $props
and cp "$lite/CustomSabers/bin/Release/net472/CustomSabersLite.dll" "$game/Plugins/"
```

Use one [shared library set](../../ShaderConversion.URP/README.md#build-and-install) for all consumers, including Vivify. Keep the [SabersCore license](LICENSE.SabersCore.txt) with the patch. Check the licenses of the individual mods and dependencies before redistributing binaries.

## Verify the player

1. Start with a fresh metadata cache. Include a legacy file, a packaged PC entry, a native stereo control and an invalid file. Check for one metadata result per distinct file hash. A missing legacy descriptor should report `NullAsset` without interrupting the remaining entries.
2. Put native stereo URP shaders in both a `.saber` file and a `.whacker` PC entry. Both should log `load=native-urp` and `inputs=0`. A native `.saber2` should go directly through SabersCore without a BSLOP load message.
3. Select legacy, native, then the same legacy saber. Inspect both hands in each eye in preview and practice. Check a separately selected trail source as well.
4. Hide and show the preview. Check that hidden instances schedule no input passes. Evicting the prefab must leave live instances usable. After the last instance and source are destroyed, check for zero owners and removal of the temporary renderer feature.

Successful loading does not certify visuals. A native shader built without a stereo variant can still draw in one eye. Legacy rejections include unsupported hardware-tier layouts and capture passes whose ownership cannot be proven. Use the original source for diagnosis and keep the other selections available.
