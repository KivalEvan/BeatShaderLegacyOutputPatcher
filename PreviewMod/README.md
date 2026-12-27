# Asset Bundle Preview

Asset Bundle Preview is a BSIPA development plugin for inspecting local Unity
AssetBundles in Beat Saber's menu. It discovers custom assets, runs compiled
shader conversion when requested, and reports what Unity loaded and rendered.
Use the [converter](../ShaderConversion/README.md) and
[Unity adapter](../ShaderConversion.Unity/README.md) for integration into
another consumer. The preview plugin is a separate development tool.

> [!WARNING]
> `autoAgreeInVr` defaults to `true` in every mode,
> including startup without a mode file. When the preview initializes
> successfully on an active XR device, it can invoke the game's health-warning
> **Agree** button once after the button becomes ready. The game's normal
> startup flow can record the agreement. Set `autoAgreeInVr` to `false` in [preview-mode.json](#choose-a-preview-mode)
> before launch to keep the button manual. The helper skips `fpfc`, ends after a
> 120-second readiness window, and leaves other prompts to the user.

## Build

Use the .NET 10 SDK and a local Windows installation of Beat Saber
`1.47.0_38915` with Unity `6000.3.19f1`, URP 17.3, Direct3D 11, and BSIPA
(`^4.3.7` in the plugin manifest). The build references the game's managed and
URP assemblies, TextMeshPro, BSIPA, Harmony and Newtonsoft.Json. Restore also
requires the projects' NuGet dependencies, including the .NET Framework
reference assemblies and the BSIPA manifest-generation task.

Prepare the adapter's [depth shader](../ShaderConversion.Unity/README.md#preview-depth-utility), then build from the repository root.

```fish
dotnet build PreviewMod/AssetBundlePreview.csproj -c Release \
  '-p:BeatSaberDir=/absolute/path/to/Beat Saber'
```

For repeated builds, copy
[`AssetBundlePreview.csproj.user.example`](AssetBundlePreview.csproj.user.example)
to `PreviewMod/AssetBundlePreview.csproj.user` and edit `BeatSaberDir`.
Command-line properties take precedence. Advanced builds can override
`GameManagedDir`, `NewtonsoftPath`, `AnimationModulePath`,
`ShaderConversionAssemblyPath` and `ShaderConversionUnityAssemblyPath`. Use
matching converter, core, Unity adapter and dependency assemblies when building
against files.

Build outputs are in `PreviewMod/bin/Release/net472/`. The plugin DLL includes
its generated BSIPA manifest, which is also written to that directory. Build
and installation are separate steps. In a test game install, place
`AssetBundlePreview.dll` in `Plugins/` and use the matching converter, core,
Unity adapter, and their required dependencies in `Libs/`. The
[manifest](manifest.json) lists the preview's tracked library files. Use the
installed game's Unity, BSIPA, Harmony and Newtonsoft.Json assemblies. Retain
the [license](../LICENSE) and included
[third-party](../ShaderConversion.Core/THIRD-PARTY-NOTICES.txt) and
[dependency notices](../ShaderConversion/DEPENDENCY-LICENSES.txt) with
redistributed assemblies.

## Choose a preview mode

Configuration and results live under `UserData/AssetBundlePreview/` in the game
installation. Create the directory if you need to configure the plugin before
its first launch. Set the mode in `preview-mode.json` before starting the game.

| Mode | Input while the game runs | Output |
| --- | --- | --- |
| `folders` (default) | Custom asset folders and optional `folder-page.json` | `folder-inventory.json`, `gallery-progress.json`, `gallery-result.json`, `gallery.png` |
| `gallery` | `gallery.json` | `gallery-result.json`, `gallery.png` |
| `single` | `request.json` | `results/<id>.json`, `results/<id>.png` on capture, `request-error.json` when the input has no usable ID |

```json
{"mode": "folders", "pageSize": 16, "layout": "compact", "autoAgreeInVr": false}
```

Folder mode accepts page sizes 16, 32 and 64, with 32 as the default. Layouts
are `arc` (default), `compact` and `surround`. Explicit galleries set their own
layout in `gallery.json`. Restart after changing the startup file. An invalid
startup file disables the preview and logs the cause.

Use `fpfc` for desktop inspection. The screenshot is Unity's game view.
`captured` confirms PNG publication. Compatibility in both SPI eyes,
hardware VR presentation and fidelity to the original asset require their
own checks.

## Live folder preview

Place the files directly in the matching folders in the game installation.
Discovery checks UnityFS headers and reads prefab addresses from serialized
`AssetBundle.m_Container` entries. It scans the immediate children of each
folder, groups byte-identical files, and records ambiguous prefab selections
as per-file errors.

| Folder | Preview selection |
| --- | --- |
| `CustomNotes` | One prefab. A direct `NoteLeft` child is preferred. A direct `LeftSaber`/`RightSaber` pair is shown separately. Otherwise the gallery shows the whole prefab. |
| `CustomSabers` | One prefab, with direct saber pairs shown separately at unit scale. Also accepts `.whacker` PC packages. |
| `CustomPlatforms` | The complete `_CustomPlatform` hierarchy in static isolation. |
| `CustomAvatars` | The complete `_CustomAvatar` hierarchy and authored bones in static isolation. |
| `CustomWalls` | The first shared material of the unique active `Pixie` renderer under `_CustomMaterial`, displayed on a cube. |

Static extension conventions apply to `.plat`, `.avatar`, `.pixie` and `.wall`.
For other extensions the folder supplies the preview kind. Live discovery
limits each input to 128 MiB and each decompressed bundle to 256 MiB.

Use the Left and Right arrows while the menu has keyboard focus or atomically
write `folder-page.json` with `{"page": 0}` to choose a zero-based page. An
out-of-range page clamps to the last page. Removing the file returns to page
zero. Larger pages retain more assets in memory. Only the selected page is
loaded, with one conversion at a time. Use `folder-inventory.json` for
discovery, canonical addresses, source hashes, and duplicate paths.
`gallery-progress.json` tracks pending, visible and blocked cards.
`gallery-result.json` includes final loading and shader diagnostics.

Live note coloring reads the serialized `CustomNotes.NoteDescriptor`. Where
`UsesNoteColor` is set, the preview uses RGBA `[0.85, 0, 0, 1]` multiplied by
`NoteColorStrength`, preserving the authored colors of renderer objects
marked with `DisableNoteColorOnGameobject`. A material named `target_replace`
can select an owned copy of the exact in-game material named `target`. The
preview carries over the authored `_Color` and records the lookup in
`materialReplacement`.

### Whacker packages

Place a `.whacker` file under `CustomSabers` or point a manual request to it.
The reader requires one ZIP entry ending in lowercase `.json` and selects
the exact entry named by that manifest's `pcFileName`. The PC bundle must
contain one `_Whacker` prefab with direct `LeftSaber` and `RightSaber` children.
Duplicate names, duplicate JSON properties, missing PC data and
`config.isLegacy: true` are errors. The archive and selected entry each have a
128 MiB limit, the ZIP is limited to 1,024 entries, and the manifest is limited
to 64 KiB and 32 levels of JSON nesting. The reader uses the selected bytes
without extracting ZIP paths. Reports distinguish the package
`sourceSha256` from its PC bundle's `selectedBundleSha256`.

## Explicit gallery

Start with `{"mode": "gallery", "autoAgreeInVr": false}` in `preview-mode.json`.
Create `gallery.json` with local paths and exact prefab addresses for the
assets you want to compare.

```json
{
  "id": "compare-assets",
  "layout": "compact",
  "columns": 2,
  "radius": 1.5,
  "spacingDegrees": 24,
  "size": 0.45,
  "continueOnItemError": true,
  "items": [
    {
      "label": "Converted note",
      "status": "SPI candidate",
      "bundlePath": "CustomNotes/example.bloq",
      "assetAddress": "assets/_customnote.prefab",
      "childName": "NoteLeft",
      "convertShaders": true
    },
    {
      "label": "Saber pair",
      "status": "SPI candidate",
      "bundlePath": "CustomSabers/example.saber",
      "convertShaders": true,
      "rotationEuler": [-90, 0, 0]
    }
  ]
}
```

A loaded bundle is reused by path. Repeated items must use the same conversion
option and preview kind. Repeated wall items must also use the same wall
selector. To compare converted and original views of one file, change the
conversion option between captures. Loading different files that share a
serialized member or CAB name requires the configured dependency graph and
its ownership checks.

Each gallery accepts 1–64 items and a 64 KiB configuration. Every item needs
a local `bundlePath`, plain-text `label` of 1–100 characters, and one of these
`status` values. See the result for the actual conversion and runtime outcome.

- `SPI candidate`
- `Partial SPI candidate`
- `Original: SPI unconverted`
- `URP tags only: SPI unconverted`

By default the gallery uses one row, a 3.5 m radius, 12.5° item spacing,
a 0.65 m target model size and 1.1 m between rows. Supply 1–64 `columns` to
bound row width. `radius`, `spacingDegrees`, `size` and `rowSpacing` must be
positive finite values, at most 10 m, 30°, 2 m and 4 m respectively. `compact`
places the arcs near the viewer's initial height. `surround` uses full rings
with equal angular spacing. `fitSaberPairCards: true` in a compact gallery
fits saber pairs by scaling the owned card wrapper for inspection.

The gallery waits for a ready main-menu camera, places world-space cards
and refreshes the configuration about every half second. Changed content
cancels the stale gallery. Leaving the menu removes the scene preview and
returning rebuilds it. With `continueOnItemError: true`, individual failures
leave status cards while other assets continue loading. Capture errors can
leave a usable gallery on screen.

### Optional folder snapshot

For an explicit gallery of 1–32 direct UnityFS files with one prefab each,
the snapshot helper stages verified copies and writes `folder-gallery.json`.
Use Python 3.11+ and the dependencies in
[`requirements.txt`](../requirements.txt). Run from the repository root.

```fish
python3 tools/prepare_folder_preview.py \
  --game-dir '/absolute/path/to/Beat Saber' \
  '/absolute/path/to/notes'
```

`--activate` writes `gallery.json` and backs up any existing gallery file.
Select `gallery` mode before launching. The helper stages copies in
`UserData/AssetBundlePreview/folder-bundles/<id>/`, opts into conversion,
and preserves authored colors. Use `--child NAME` to choose a direct child in
each source. The live reader and manual gallery requests support `.whacker`.

## Single capture

Start with `{"mode": "single", "autoAgreeInVr": false}` in `preview-mode.json`.
Once the game is rendering, atomically write `request.json` with a new ID.

```json
{
  "id": "note-example-001",
  "bundlePath": "CustomNotes/example.bloq",
  "assetAddress": "assets/_customnote.prefab",
  "childName": "NoteLeft",
  "distance": 2,
  "scale": 1,
  "centerBounds": true,
  "convertShaders": true
}
```

The controller polls roughly every half second and handles one request at a
time. Use a fresh ID for every attempt, including retries. A result file
causes the controller to skip a completed ID, including after restart. The
request limit is 64 KiB. Results record the source hash, camera and pose,
materials, shader pass and keyword diagnostics, and runtime registration
outcome. Keep the game rendering through capture and PNG completion.

For a CustomNotes capture, the optional helper stages a verified copy under
`UserData/AssetBundlePreview/bundles/`, submits the request, verifies the PNG
and source hash, and copies the capture and enriched JSON to the chosen
output directory. The helper expects an installed plugin, `single` mode, and
a state directory without `gallery.json`. It targets
`assets/_customnote.prefab` and defaults to `NoteLeft`. Use Python 3.11+ and
the pinned dependencies in [`requirements.txt`](../requirements.txt).

```fish
python3 tools/preview_in_game.py '/absolute/path/to/example.bloq' \
  --game-dir '/absolute/path/to/Beat Saber' \
  --output-dir '/absolute/path/to/captures'
```

The helper waits up to 120 seconds for a running game by default.
Choose the destination with `--output-dir`. It submits a raw shader preview with optional note
coloring. Use `--color R G B A` to override the helper's color preset or
`--raw-material-colors` to keep authored colors. `--launch` starts Steam app
620980 on Linux with `fpfc` and
Direct3D 11 in a 1280 × 720 window. Add `--fpfc-in-steam` if Steam launch
options already include `fpfc`.

### Request fields

Use IDs of 1–64 ASCII letters, digits, underscores or hyphens. Local
`bundlePath` values are relative to the game directory or absolute as seen
by the game process. For Proton, use game-relative paths or Windows paths
mapped into the prefix. The controller rejects URLs, network shares,
duplicate JSON keys and unknown fields.

| Field | Behavior |
| --- | --- |
| `assetAddress`, `childName` | Select the exact prefab address and direct child. A generic asset defaults to `assets/_customnote.prefab` and `NoteLeft`. |
| `wholePrefab`, `saberPair` | Show the whole hierarchy or separate direct `LeftSaber` and `RightSaber` roots. Saber pairs require `scale: 1` and omit child, whole-prefab and color overrides. `.saber` defaults to `_CustomSaber` and pair mode unless you select a child or the whole prefab. `.whacker` requires pair mode and defaults to `_Whacker`. |
| `previewKind` | `asset`, `platform`, `avatar` or `wall`. The extension supplies the default for known static formats. Use the latter three kinds with renamed bundles of those types. They use the expected named prefab and disallow child, pair and note-color overrides. |
| `wallRendererPath` | For walls, optionally select a `Pixie` renderer by its child-index path from the holder root. This also allows an inactive Pixie. The target must have exactly one Renderer with a first shared material. |
| `convertShaders` | Enables conversion for the request. Defaults to `false` in manual requests and is enabled by live folder discovery. |
| `scale`, `rotationEuler` | Scale the owned wrapper by a positive finite factor (default 1) and optionally rotate it with three angles in degrees, each within ±360°. |
| `distance`, `centerBounds` | Single capture only. Set positive finite camera-relative distance (default 2 world units) and optionally center active renderer bounds by moving the wrapper. |
| `noteColor`, `colorTargets` | Apply a final RGBA value to selected preview renderers. Supply four finite nonnegative float32 components and a list of unique child-index paths from the selected child. `[]` as a path selects that child itself. The preview copies the first eligible material and sets `_Color` when the slot exposes it. |
| `cameraPrefabAddress` | Single capture only. Select a separate qualifying producer prefab with an exact consumer `assetAddress`, `wholePrefab: true`, `convertShaders: true` and the dependency graph configured. |
| `measureConversion`, `diagnosticFormat`, `allowTagOnlyConsumerIdentity` | Optional diagnostic controls described below. In gallery mode, set `diagnosticFormat` on the gallery root. |

For a normal manual platform, avatar or wall example, use
`{"id":"avatar-example","bundlePath":"CustomAvatars/example.avatar","convertShaders":true}`
and change the input path to match the asset. For a whacker request, use
`{"id":"whacker-example","bundlePath":"CustomSabers/example.whacker","convertShaders":true,"rotationEuler":[-90,0,0]}`.
Gallery items use these selection fields with their own labels and statuses.

## Preview pipeline

1. **Inspect.** The loader reads the selected bytes under file and decoded
   size limits. It binds the request to source identity, canonical prefab
   address and, for Whacker assets, the exact PC ZIP entry. The source archive
   is read-only.
2. **Prepare.** The preview strips scripts from an owned derivative before
   loading. On the matching Unity player it applies supported mesh-schema
   updates before conversion. The result records distinct source and
   prepared bytes. Static platforms and avatars keep their authored hierarchy
   under an inactive parent while the preview removes residual script
   components and disables native behaviors, physics, particles and cloth.
   This isolation is for static display. Use trusted local bundles.
3. **Convert and check safety.** The preview requests partial conversion.
   Supported compiled programs can be converted while unconverted Shader
   objects are preserved. A supported dependency graph can provide exact
   serialized ownership where a standalone load cannot. If conversion or
   runtime preparation rejects, the preview can try the original shader
   bytes in the prepared preview derivative and report them as unconverted.
   The active SRP gate inspects the actual chosen bytes, including raw and
   fallback choices. Native GrabPass or an uninspectable shader schema
   blocks the load.
4. **Load and register.** Unity loads the prepared asset on its main thread.
   Runtime registration uses serialized prefab, renderer, material and shader
   identity and validates the actual camera, inputs and selected passes.
   The preview can service qualified single-view and two-eye SPI paths,
   including selected camera-color and depth inputs. Missing producers,
   unproved native bindings, and unsupported material, particle or pass
   layouts remain visible as diagnostics. Authored-active clone cameras
   without targets are disabled, and unqualified render-texture producers
   can block activation. Gameplay scripts, original AudioLink and other
   external producer behavior are outside the preview pipeline.
5. **Capture and retire.** Unity captures the game view after scene and
   preview settling. Results distinguish asset discovery, conversion,
   runtime registration and capture. The preview hides and destroys its
   hierarchy and retires its render registrations before releasing bundles,
   staged resources and material copies. Cancellation can require additional
   frames to release native ownership.

### Original dependencies and optional preview routes

Standalone preview works without a dependency file. For assets that need
original Unity default or built-in resources, configure
`dependency-resources.json` and restart the game. Supply files from the
asset's source Unity version and platform with SHA-256 pins. Supply the
matching native type records by serialized type-table index when their
embedded trees are absent. The files and staging workspace must be visible
to the game process. The workspace must already exist outside the game
installation and beneath the physical `trustedWorkspaceAnchor` you specify.
The preview owns the uniquely named staging children and releases them
after native ownership drains.

```json
{
  "trustedWorkspaceAnchor": "D:/preview-data",
  "workspaceDirectory": "D:/preview-data/staging",
  "default": {
    "path": "D:/preview-data/original-default-resources",
    "sha256": "<64 hexadecimal digits for this resource file>",
    "version": "<exact original Unity version>",
    "platform": 5,
    "sourceAssertion": "<how you identified the original resource>",
    "trees": [
      {
        "index": 0,
        "path": "D:/preview-data/original-type-record.bin",
        "sha256": "<64 hexadecimal digits for this type record>"
      }
    ]
  }
}
```

Replace the illustrative paths, version, platform, hashes and record index
with the actual values. The optional `builtin` entry uses the same schema
for `unity_builtin_extra`. Paths relative to this configuration are resolved
beside it. Invalid initialization is logged and recorded under
`shaderDependencies`. Ordinary standalone previews remain available.

Use these settings to opt into additional dependency and preview behavior.

- `meshSchemaCacheBytes` sets the byte budget for mesh-schema update reuse.
  Zero disables the cache.
- `vertexGraphicsCarrier` takes a hash-pinned local carrier `path`,
  `sha256` and zero-based `pass` for supported offscreen camera diagnostics.
- `allowCurrentUrpForwardPreview` opts into the exact qualified static
  current-lighting path. It uses current paired-camera inputs and can add a
  private native lease per card.
- `materialFallbackPack` and optional `premultipliedFallbackPack` take
  `path` and `sha256`. These opt into a stock URP material approximation
  under its own diagnostics. See the [fallback pack guide](../ShaderConversion.Unity/FallbackShaders/README.md).
- `allowTessellationPointTopologyApproximation`,
  `allowOriginalSpiLayerParityRepair` and
  `allowOriginalSpiTwoElementArrayBoundsRepair` opt into bounded experimental
  routes. Each route still requires its source and runtime checks.

## Diagnostic controls

`measureConversion: true` on a single request or gallery item adds
`conversionMeasurements` for preparation, queueing, conversion and native
load and registration intervals. At the gallery root it enables measurements
for items by default and writes `gallery-measurements.json` with publication
timings. An explicit item value can override root item recording. Measurements
cover instrumented scopes. GPU timing, first usable stereo frame and deferred
retirement require their own observations.

`diagnosticFormat` defaults to `inline`. Choose `definitions` on a single
request, gallery root or audit request to store repeated immutable snapshots
once. The self-contained report describes definitions and their exact original
paths in `$diagnosticEvidence`. To restore inline paths, give the expander a
saved report and a new output path.

```fish
python3 tools/expand_preview_report.py 'gallery-result.json' 'gallery-result-inline.json'
```

`allowTagOnlyConsumerIdentity: true` opts into the experimental identity-only
path for a complete dependency graph when `convertShaders` is enabled. It
requires exact consumer-local prefab and material-to-shader mappings and
retains the native shared and consumer owners for their full lifetimes.

### Frozen folder audits

In folder mode with `pageSize: 16`, an optional `folder-audit.json` selects a
fixed manifest instead of live discovery. Give it `manifestPath`,
`manifestSha256`, a new `requestId` of 1–16 safe ASCII characters, an
`offset` of 0–15 and a `count` of 1–32. Selection starts at the current page
times 16 plus the offset and can span logical pages. A minimal manifest has
`schema: 1`, a 12-digit lowercase hexadecimal `id`, `pageSize: 16`, and a
nonempty `files` array. Each file records the exact direct child `path`,
its custom `folder` name and a boolean `inventoryOnly`. Order files
ordinally by folder and path with unique paths. Optional `holdReason` and
`holdSourceSha256` bind a native audit hold to the source hash. Compact
audits can set `fitSaberPairCards: true` on the audit request.

## Format references

- [CustomPlatforms](https://github.com/qqrz997/CustomPlatforms/tree/c34ec9957787e0bd2765ad599592e6fa056d3ac6), [Custom Avatars](https://github.com/nicoco007/BeatSaberCustomAvatars/tree/2a4f4ed68cc51aeac0d3a27320e60c07faf5f704), [Custom Walls](https://github.com/qqrz997/BeatSaberCustomWalls/tree/5b56ac048d128c35c7ea082d892404b183a1b4da)
- [SabersCore package loader](https://github.com/qqrz997/SabersCore/blob/929a3cb9df3a15fd0865b88982a28d244eda5188/SabersCore/Services/WhackerLoader.cs), [SabersCore direct saber loader](https://github.com/qqrz997/SabersCore/blob/929a3cb9df3a15fd0865b88982a28d244eda5188/SabersCore/Services/SaberLoader.cs)
