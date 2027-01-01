# Build and run BSLOP

[Overview](../README.md) · [Conversion](CONVERSION.md) · [Unity integration](../RuntimeMod/README.md) · [Tests](../verification/README.md) · [Release checklist](../verification/release-checklist.md)

Run commands from the source root in fish. Replace example paths with your local paths. Building these projects leaves installation to the caller.

## Pick a build

| Goal | Prerequisites |
| --- | --- |
| Portable libraries, CLI and managed tests | .NET 10 SDK and runtime, plus access to the project's NuGet packages or a populated cache. |
| NativeAOT CLI | .NET 11 SDK, the native compiler and linker for the target host, and the project’s NuGet packages. |
| [Shared URP inputs](../ShaderConversion.URP/README.md) | Portable prerequisites and Unity 6.3 / URP 17.3 managed references. You can use the target game's Managed directory. |
| Unity adapter | The portable prerequisites, the target game's `Beat Saber_Data/Managed` assemblies and the [depth shader setup](../ShaderConversion.Unity/README.md#preview-depth-utility). The project restores the .NET Framework 4.7.2 reference assemblies. |
| Runtime plugin | The adapter inputs, BSIPA's `IPA.Loader.dll` in Managed and `0Harmony.dll` in `Libs`. |
| Preview plugin or full solution | The runtime inputs plus the preview's TextMeshPro, `IPA.Injector.dll` and `Newtonsoft.Json.dll` references. See [preview setup](../PreviewMod/README.md#build). |
| [Vivify for Beat Saber 1.47](../Integrations/Vivify/README.md#build-from-source) | The pinned Vivify fork with the supplied patch, game and mod references, the matching converter pair and `ShaderConversion.URP.dll`. This is a separate `net48` build outside the solution. |
| Optional preview scripts | Python and [requirements.txt](../requirements.txt). Keep this environment separate from the game. |

The portable libraries target `netstandard2.0`. The managed CLI and regression runner target `net10.0`. The URP library, Unity adapter, Beat Shader Runtime and the asset preview plugin target `net472`. A .NET 11 SDK with the .NET 10 targeting packs can also build the source. On a machine with only the .NET 11 runtime, the managed tools have been exercised with `env DOTNET_ROLL_FORWARD=Major dotnet run …`. This override applies only to that command.

## Convert from the command line

A portable checkout needs no game installation. Build once, then run the CLI with a local fixture. Pick new output paths for each run.

```fish
dotnet build ConversionCli -c Release
dotnet run --project ConversionCli -c Release --no-build -- \
    "/path/to/input.saber" "/path/to/converted.saber"
```

Read the JSON report on standard output. The CLI creates the destination's parent directory if needed. When requesting measurements, use an existing parent directory.

| Flag | Effect |
| --- | --- |
| `--add-urp-tags` | Requests eligible URP metadata edits. It cannot supply missing scene data. |
| `--allow-partial` | Permits verified partial output. Adds `HasOutput`, `IsPartial`, option values and shader counts to the report. |
| `--measurements NEW_FILE` | Records a separate timing and allocation snapshot. Use a path distinct from both bundle paths. |

Each flag may appear once after the two positional paths. The default is strict conversion. The source, existing destination and existing measurements files are protected against overwrite.

| Exit | Meaning |
| --- | --- |
| `0` | An output bundle was written. In partial mode inspect `IsPartial` and `Success` before loading. |
| `1` | Conversion returned no output. Inspect `Diagnostics` and the ordered `RuleAttempts`. |
| `2` | Invalid usage, a protected path or a handled file-access error. Read standard error. |

[The CLI](../ConversionCli/Program.cs) prints the report before the final file write. Check the exit code even if the report says `Success`. A late measurements-write failure goes to standard error without changing the conversion's exit code. The sidecar reports process-wide managed allocation totals and one working-set observation. It cannot measure peak player memory, GPU work or Unity rendering. See [measurement fields](../ShaderConversion/README.md#optional-conversion-measurements).

### Publish the NativeAOT CLI

Use the .NET 11 SDK on the target OS. For Linux x64 with Clang and the zlib development files installed, run these commands from the repository root.

```fish
dotnet publish ConversionCli -c Release -r linux-x64 -p:NativeAot=true
./ConversionCli/bin/Release/net11.0/linux-x64/publish/ConversionCli \
    "/path/to/input.saber" "/path/to/converted.saber"
```

`NativeAot` sets `PublishAot` on the executable only. The published CLI runs without a separate .NET runtime and accepts the same arguments as the managed CLI. Both retain the [optional liblzma decoder](CONVERSION.md#1-establish-the-input-and-its-limits).

The NativeAOT CLI uses workstation GC by default. For allocation-heavy conversions, opt into Server GC for a single process with the following command.

```fish
env DOTNET_gcServer=1 ./ConversionCli/bin/Release/net11.0/linux-x64/publish/ConversionCli \
    "/path/to/input.saber" "/path/to/converted.saber"
```

The runtime selects the collector before the CLI reads arguments. The published default limits Server GC to four heaps, or fewer when fewer processors are available. A single processor uses workstation GC. An explicit `DOTNET_GCHeapCount` overrides the published setting. Server GC can increase peak memory, especially when several conversions run at once. The library and Unity host retain their own GC settings.

The CLI [JSON context](../ConversionCli/CliJsonContext.cs) generates a write-only serializer for the stdout report. Keep generated property metadata for the streamed measurement sidecar. When testing it, check the JSON file and standard error even after a successful conversion. The [proof comparer generator](../ShaderConversion.Generators/ProofEqualityGenerator.cs) follows the public properties used in Unity 2021 preservation checks. Both run at build time. If a new proof descriptor triggers `BSLOP001`, define how to compare its contents before using it in a report.

## Build the game projects

**First build the [depth shader](../ShaderConversion.Unity/README.md#preview-depth-utility)** for the Unity adapter, runtime, preview or full solution. This step requires a Unity Editor with Windows build support. Skip it for the portable projects, the pass-routing helper and Vivify.

The reference target is Beat Saber `1.47.0_38915` with Unity `6000.3.19f1`, URP `17.3`, active Render Graph and Direct3D 11. Use a local modded game installation. Avoid mixing reference assemblies from different installations.

```fish
set game '/path/to/Beat Saber'
dotnet build ShaderConversion.sln -c Release -p:BeatSaberDir="$game"
dotnet build ShaderConversion.UrpPassRouting -c Release
dotnet run --no-build --project verification/ShaderConversion.RegressionTests -c Release
```

The [solution](../ShaderConversion.sln) includes the shared URP library. The second command builds the separate [pass-routing experiment](../ShaderConversion.UrpPassRouting/README.md). Substitute `Debug` consistently to check that configuration. For a portable-only checkout, run the [managed tests](../verification/README.md#managed-regressions) without building the full solution.

For a narrower build, run only the applicable command.

```fish
dotnet build ShaderConversion -c Release
dotnet build ShaderConversion.Unity -c Release -p:GameManagedDir="$game/Beat Saber_Data/Managed"
dotnet build RuntimeMod -c Release -p:BeatSaberDir="$game"
dotnet build PreviewMod -c Release -p:BeatSaberDir="$game"
```

For repeated development builds, the [adapter](../ShaderConversion.Unity/ShaderConversion.Unity.csproj.user.example) and [preview](../PreviewMod/AssetBundlePreview.csproj.user.example) have example property files. Copy one beside its project, remove the `.example` suffix and edit the copy. Keep local paths out of distributed sources. [Release builds](../Directory.Build.targets) map compiler source paths to repository-relative paths unless the caller provides a `PathMap`. Debug builds retain local paths for debugging.

### Shared URP library

Build this project for any mod that consumes a stereo scene plan. It has no plugin dependency or separate shader build. From the repository root in fish, run

```fish
set game "/absolute/path/to/Beat Saber"
dotnet build ShaderConversion.URP -c Release "-p:BeatSaberDir=$game"
```

The project builds the portable library from source by default. To link a prebuilt converter pair, supply its directory via `-p:BSLOPLibs=/absolute/path/to/Libs`. The URP output is `ShaderConversion.URP/bin/Release/net472/ShaderConversion.URP.dll`. Stage [one matching set](../ShaderConversion.URP/README.md#build-and-install) in the player's `Libs` directory. The portable SDK and prefab packages have their own dependency lists.

### Vivify preview

Follow the [separate build instructions](../Integrations/Vivify/README.md#build-from-source) for `Integrations/Vivify/Vivify.csproj`. Supply the patched checkout through `VivifyDir`, the game through `BeatSaberDir` and, if needed, an alternate mod reference directory through `PluginsDir`. The integration calls the shared loader once during bundle loading. The library owns the converter and renderer feature. It requires neither `ShaderConversion.Unity.dll` nor `BeatShaderRuntime.dll`.

Use one matching converter pair and one copy of the URP library across the game. See the [Vivify setup check](VIVIFY.md#read-the-setup-log) to confirm which loading path ran.

## Optional tooling

- [Asset Bundle Preview](../PreviewMod/README.md) documents configuration, gallery, capture and report commands. For scripted previews, install dependencies in a local environment with `python3 -m venv .venv` followed by `.venv/bin/python -m pip install -r requirements.txt` on Linux. Supply `BEAT_SABER_DIR` or the tool's explicit game path.
- [Offline queue verification](../tools/verify_bundle_queue.py) is Linux-specific and uses the Python standard library. Its `identity` and `run` commands check strict CLI conversion sequentially. A completed queue makes no claim about native rendering.
- [Verification](../verification/README.md) separates structural checks, native loading, live inputs, rendered pixels and performance. Use the [release checklist](../verification/release-checklist.md) before distributing a build.
