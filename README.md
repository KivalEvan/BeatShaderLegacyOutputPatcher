# Beat Shader Legacy Output Patcher (BSLOP)

probably the most ambitious vibeslop i've gotten myself into. it's taken a lot of design decisions, engineering, and trial and error. i don't know of a single best approach yet. these are my proposed solutions.

the goal is simple, revive any legacy beat saber asset (SP/SPI BIRP) to SPI URP and keep things as minimal.

you probably won't care but i strictly forbid any claude contribution.

---

Convert supported shaders from Unity's Built-in Render Pipeline (BiRP) for use in Beat Saber's Universal Render Pipeline (URP). The `ShaderConversion` libraries work directly on serialized Shader objects and compiled Direct3D bytecode in UnityFS AssetBundles. You can use them without the original Unity project or shader source.

BSLOP can run in a tool or inside a mod while a level loads. It inspects the original archive, rewrites eligible programs and checks the result before Unity loads it. URP then draws compatible materials through its normal passes. Effects that read a live camera image, per-eye matrices or lighting still need a producer at draw time.

BSLOP adapts the bundle to the current game. If a new game version changes how its own objects render, leave that behavior intact. Record the difference separately when [comparing versions](verification/release-cases.md).

**Prefab mods** can [prepare a saber, note, wall or environment](docs/RENDERING.md#prepare-before-loading) from the original bundle in one call. The Unity adapter shares the scene planner's checks for [static mesh passes](docs/RENDERING.md#static-mesh-scene-inputs). Beat Shader Runtime can supply camera inputs to eligible draws without a chart.

**Vivify** uses the [chart-aware loader](Integrations/Vivify/README.md#which-bundle-loads) for Windows 2021 bundles. It verifies the original checksum, prepares the selected chart in memory and leaves the map files untouched. Vivify and other mods that own a renderer feature can request scene inputs from [ShaderConversion.URP](ShaderConversion.URP/README.md).

**0.1.0 · experimental** · Runtime target **Beat Saber 1.47.0** (build 38915), Unity 6000.3.19f1, URP 17.3 with Render Graph, Windows Direct3D 11. Shader coverage depends on the compiled programs, serialized layout and available inputs.

[Conversion coverage](docs/COVERAGE.md) · [Architecture](docs/ARCHITECTURE.md) · [Conversion pipeline](docs/CONVERSION.md) · [Rendering pipeline](docs/RENDERING.md) · [Build from source](docs/DEVELOPMENT.md) · [Verification](verification/README.md)

Start with the **portable converter** for an individual bundle. Mod authors can [choose a loading path](#choose-an-integration) based on who owns the objects and cameras. For a Vivify chart, use the [Vivify integration](Integrations/Vivify/README.md) so the converter sees the actual effect order and texture bindings.

The repository contains source and tests. Building the Unity adapter, shared runtime or preview requires the [stereo depth shader setup](ShaderConversion.Unity/README.md#preview-depth-utility). The CLI, managed tests and Vivify integration build independently of that step.

## Try one bundle

From the repository root, use the .NET 10 SDK and a local UnityFS bundle you are allowed to inspect. Replace the input path and choose a new output name.

```fish
dotnet build ConversionCli -c Release
dotnet run --project ConversionCli -c Release --no-build -- \
    "/path/to/input.saber" "/path/to/converted.saber"
```

The CLI writes JSON to standard output. It refuses to overwrite the input or an existing output. No game, Unity Editor or Python installation is needed for this path.

| Report | What to do next |
| --- | --- |
| `Success` is true | Inspect `RuntimeRequirements`, `RuntimeBufferPlans` and `RuntimeBufferPlanConflicts` before loading. Test the selected materials in the target player. |
| `Success` is false | Read `Diagnostics` and the ordered `RuleAttempts`. A strict run writes no bundle. |
| `IsPartial` is true with `--allow-partial` | Output contains unchanged shaders. Isolate affected renderer groups before rendering. The CLI can exit successfully with partial output. |

See [CLI behavior](docs/DEVELOPMENT.md#convert-from-the-command-line) for flags, exit codes and profiling limits. You can also [publish a NativeAOT executable](docs/DEVELOPMENT.md#publish-the-nativeaot-cli) with the .NET 11 SDK.

## Choose an integration

```mermaid
flowchart TD
    Input["Original UnityFS bytes"] --> Tool["Convert for inspection"]
    Input --> Direct["Try direct loading"]
    Input --> Prepared["Prepare prefab inputs"]
    Input --> Chart["Prepare with chart events"]
    Chart --> Vivify["Vivify loads and schedules effects"]
    Input --> Scene["Custom mod prepares a scene"]
    Scene --> Shared["ShaderConversion.URP<br/>Requested camera inputs"]
    Vivify --> Shared
    Shared --> Views["Check each target view"]
    Tool --> Report["Bytes and diagnostics"]
    Direct -->|Service-free| Load["Mod loads the archive"]
    Prepared -->|Load and bind| Host["Unity adapter and runtime host"]
    Host --> Views
    Load --> Views
```

| Goal | Start with |
| --- | --- |
| Convert or inspect a bundle in a tool | [`BundleConverter.ConvertAsync`](ShaderConversion/README.md#start-here) and the .NET Standard 2.0 libraries. |
| Supply scene color, depth or lighting from a mod's own renderer feature | [Shared URP inputs](ShaderConversion.URP/README.md). Each mod keeps its own asset handles and shares the installed producer library. |
| Load Windows 2021 Vivify scenes and fullscreen effects in Beat Saber 1.47 | [Vivify integration](Integrations/Vivify/README.md), [stereo preparation contract](docs/VIVIFY.md) and [scene limitations](docs/COVERAGE.md#what-still-blocks-a-load-or-draw). |
| Load only a complete conversion that needs no extra shader services | [`BundleConverter.ConvertForDirectLoad`](docs/CONVERSION.md#choosing-an-entry-point). A rejection can still qualify for a prepared route. |
| Handle a bundle without shaders or explicitly strip serialized scripts | [`BundleUpdater`](ShaderConversion/Bundles/BundleUpdater.cs). Script removal is opt-in and cannot recreate the original behavior. |
| Bind prepared prefab groups, manage camera registrations or handle partial rendering | [Integrate a consuming mod](RuntimeMod/README.md#prepared-consumer-flow) with the [Unity adapter](ShaderConversion.Unity/README.md#prepared-compatibility-groups). |
| Diagnose a specific rendering failure | [Trace one renderer](docs/RENDERING.md#trace-one-renderer) and check the [preview tool](PreviewMod/README.md). |

### Calling the library

Reference `ShaderConversion.dll`, `ShaderConversion.Core.dll` and their [dependencies](ShaderConversion/DEPENDENCY-LICENSES.txt) from the same build. This strict example returns a complete conversion report for the caller to inspect.

```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using ShaderConversion;

public static class BundleImport
{
    public static async Task<BundleConversionResult> ConvertAsync(
        byte[] original, CancellationToken cancellationToken)
    {
        var result = await BundleConverter.ConvertAsync(
            original, cancellationToken: cancellationToken);
        foreach (var item in result.Diagnostics)
            Console.Error.WriteLine($"{item.Code} — {item.Message}");
        return result;
    }
}
```

Check `result.Success` before using `result.BundleBytes`. If your mod needs a prepared runtime plan, start with the [standalone preparation API](docs/RENDERING.md#prepare-before-loading) on the original bytes. It already runs conversion.

## What the player can show

A **prefab** registration reports **Working**, **Degraded** or **Blocked** for each group of renderers that must share a decision. For example, a blade can keep drawing while a separate unsupported effect is held. `Ready` reports whether the chosen path can run now.

**Vivify** logs [which bytes Unity loaded](docs/VIVIFY.md#read-the-setup-log). A level can load while a particular effect still differs. Check the [particle body and trail](docs/VIVIFY.md#particle-renderers), [font and atlas](docs/VIVIFY.md#textmeshpro-fonts), [lighting](docs/VIVIFY.md#which-lighting-settings-apply) and [fullscreen requests](docs/VIVIFY.md#read-the-result) at their authored times in both eyes.

## Develop and verify

```fish
dotnet run --project verification/ShaderConversion.RegressionTests -c Release
```

The portable checks run without the game. Use the [standalone Unity harness](verification/StandaloneUnity/README.md) to compare a prefab or material across legacy BiRP, Unity 6.3 BiRP and Unity 6.3 URP. Then use [in-game checks](verification/release-cases.md) for authored events, live camera inputs and gameplay. The [development guide](docs/DEVELOPMENT.md) covers the full solution, the optional [pass-routing helper](ShaderConversion.UrpPassRouting/README.md) and game references.

## License

Original project code and shaders use the [MIT License](LICENSE). Keep the [dependency licenses](ShaderConversion/DEPENDENCY-LICENSES.txt) and the [DirectXShaderCompiler notice](ShaderConversion.Core/THIRD-PARTY-NOTICES.txt) with redistributed copies. The [fallback shader sources](ShaderConversion.Unity/FallbackShaders/README.md) and [depth shader](ShaderConversion.Unity/Assets/PackRawDepthSlice.shader) are included for inspection.
