# Source and integration checklist

[Build from source](../docs/DEVELOPMENT.md) · [Managed checks](README.md) · [Player cases](release-cases.md)

## Source

- [ ] Inspect the paths and content of the proposed changes. Keep source, required notices, build definitions, tests and public instructions together.
- [ ] Preserve the [project license](../LICENSE), [dependency licenses](../ShaderConversion/DEPENDENCY-LICENSES.txt), [third-party notices](../ShaderConversion.Core/THIRD-PARTY-NOTICES.txt) and [Vivify license](../Integrations/Vivify/LICENSE.Vivify.txt).
- [ ] Check relative links and heading anchors from a clean checkout. Render each Mermaid diagram and check the examples against the documented entry points.

## Build and test

- [ ] Build the [portable projects](../docs/DEVELOPMENT.md#pick-a-build) and run the [managed suite](README.md#managed-regressions) with matching libraries.
- [ ] For the adapter, prepare the [depth shader](../ShaderConversion.Unity/README.md#preview-depth-utility) and verify its identity. Build the [solution and pass-routing helper](../docs/DEVELOPMENT.md#build-the-game-projects) against the supported references.
- [ ] For [shared URP inputs](../ShaderConversion.URP/README.md), verify one module identity across two separately built clients. Test both enqueue orders, camera selection, conflicting claims and release in either order. Confirm both eyes and final binding retirement from the actual draw.
- [ ] For Vivify, check the patch against the [pinned source](../Integrations/Vivify/README.md#build-from-source) without fuzz and build with the intended game and mod references. Confirm the only changed upstream file is `Managers/AssetBundleManager.cs` and the only direct BSLOP call is `CompatibleAssetBundle.LoadFromFile`. Check original CRC handling and unchanged prep across difficulties on the same target.
- [ ] Review public signatures, default values, target frameworks and plugin manifests. Compile a separate consumer against the intended API.
- [ ] Check repeatability on the same input. Verify preservation of unchanged data, partial conversion behavior, cancellation and rejection.

## Player qualification

- [ ] Run the [relevant scenarios](release-cases.md) with the consuming mod. Mark native loading, input availability, observed rendering and remaining limitations separately.
- [ ] Check repeated activation, camera replacement, second-song entry and teardown. Confirm that resources outlive queued draws.
- [ ] Measure cold and warm load times, time to first visible frame, sustained frame time, managed allocation per frame and peak resident memory. Include sample sizes and controls.
- [ ] State which checks used a desktop view, Mock XR or a physical headset. Identify untested views and approximations. Keep known visual failures separate from conversion results.
- [ ] Verify the release binaries on native Windows D3D11. Record DXVK results separately.
- [ ] On a physical headset, check each eye, move the head and verify that the effect remains aligned through activation and scene changes.
