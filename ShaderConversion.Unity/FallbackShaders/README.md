# Fallback shader pack

The fallback shaders provide base color when an original dependency or surface
cannot run. Effects such as toon shading, distortion, glow and reflection still
need their own implementations. A successful mapping is a degraded outcome.

- For literal named dependencies, opt in with
  `OriginalDependencyConversionOptions.UseStockUrpFallbackApproximations`
  and supply the exact base pack. The converted asset retains its authored
  fallback declaration.
- For Material mappings, opt in during [adapter preparation](../README.md#mapped-fallback-for-dependency-graphs).
  Choose a supported stock pack and the policy for the camera target alpha.
  Preparation creates a mapping receipt and separate companion archive.

The [sources](Sources/) are original ShaderLab/HLSL for this project under the
[MIT License](../../LICENSE). They declare the engine inputs, constant buffers
and keywords they use, with no Unity or URP shader includes. The adapter accepts compatible fallback shaders separately from its depth utility.

The stock bundle contains `Toon/Basic` (opaque color with main-light and ambient
lighting plus `ShadowCaster` and `DepthOnly` passes), `Transparent` (straight-alpha
unlit color) and `Hidden/Shader Graph/FallbackError` (constant magenta diagnostic).
A second, optional premultiplied program pack is built from
`PremultipliedTransparent.shader` and contains
`ShaderConversion/URP/BaseColorPremultiplied`.

### Using a shader supplied by the game

Prefer a game-owned equivalent when the consuming mod can supply and retain a
compatible shader. Resolve it at binding time. A lookup by name alone cannot
prove which bundle owns the shader, which variants survived stripping, or
whether its passes can preserve depth, culling, blend and the target alpha
channel. Treat a game-owned binding as a separate input. It cannot stand in for
an authenticated companion shader in a mapped material receipt.

The no-bloom policy uses the project's unlit program
with the original base image, tint, transform and primary render state for
opaque depth-writing surfaces with a verified local base image, an authored
material Color, or a supported recolorable tint. An unrelated Vector or
undeclared white default alone does not select this route. This remains a
degraded approximation. No shader from the installed game is copied into the pack.

The no-bloom policy declines a flat replacement for a straight-alpha
depth-intersection overlay with depth writes off, no declared `_MainTex`,
and a fully opaque Color tint. Each selected primary pass must reference
`_Opacity` and `_IntersectionThresholdMax`, with camera depth as the only
texture in every stored fragment variant. A neutral white texture would
make the whole volume opaque. The original shader remains eligible. When
it cannot run, consumers should isolate the affected group and report
the missing effect as degraded.

### Base images and cutout masks

When an opaque depth-writing material has no declared `_MainTex`, the
no-bloom fallback can borrow a local Texture2D under another property name.
It accepts a saved Color tint or a single texture without a declared tint.
For a tinted material the adapter can skip a stale texture declaration
when its name is absent from every selected primary pass. The remaining
image must still pass the compiled RGB check in every variant. A live
second mask cannot be skipped just because its name is unfamiliar.
The image needs an attribute-free 2D declaration, a white default and
an unambiguous saved local reference. The only allowed flag is
`NoScaleOffset`, which requires identity tiling and zero offset. Nonidentity
transforms require the matching transform input in each selected pass.

During preparation the adapter resolves each primary pixel variant's
binding table against its original D3D11 program. It follows the sampled
channels from UVs through temporary registers to target zero. Registers
can differ between variants. The material property and coverage decision
must agree. Lighting branches that leave the tracked channels unchanged
are allowed. A sole nonzero TEXCOORD interpolator can carry UV0 when
every vertex variant copies the mesh's first UV pair directly into it.
This requires a vertex-to-fragment link without tessellation or geometry
stages. A conditional effect outside this analysis can retain the
previous explicitly labelled `_Tex` convention after a matching image
sample. It cannot qualify a new alias. The adapter caches the result
per pass within this preparation and checks live texture identity, scale
and offset at binding. It never searches instructions while drawing.

For a sampled alpha test, the compared constant-buffer register and
byte offset identify the threshold property. Cutout-capable packs require
one corresponding saved scalar in [0, 1]. This covers a shader tagged
Opaque that actually clips pixels. A separate, unassigned white texture
can feed a reduced lighting scalar. An unassigned black texture can
supply a second screen-space discard with unit opacity, including the
night tint when declared. The approximation preserves the base image
and its alpha test. It omits extra lighting, dither and UV animation.
An assigned second mask or an external texture does not qualify by this
rule. Neutral materials with multiple references to one identical image
retain their separate shared-image policy.

For a depth-writing cutout on a bloom-in-alpha target, pass the extended
stock pack identified by `PreparedUrpMaterialFallbackBundle.CutoutStockPackSha256`
in the existing `stockPack` argument. The original three-shader pack lacks
the cutout program. Consumers that pin that pack must explicitly support
an extended pack before they can use its cutout mappings.

For materials with a declared `_MainTex`, the existing tag-based policy
applies. Each selected color pass must reference the verified local base
texture and one consistent scalar, `_Cutoff` or `_Cutout`. A
`TransparentCutout` subshader qualifies directly. An `Opaque` subshader
also qualifies when the material overrides RenderType to
`TransparentCutout` and enables `_ALPHATEST_ON`. Modern valid keywords
take precedence over the legacy keyword string. Conflicting or duplicate
RenderType tags disqualify clipping. The mapped `/unlit/cutout` program
discards samples below the native threshold before writing color or depth.
The original render queue is preserved.

The extended pack adds `fallback/base-color-cutout` from `BaseColorCutout.shader`. Its vertex and sampling code lives in `BaseColorUnlit.hlsl`, shared with `Transparent.shader`. Only the cutout program enables `FB_ALPHA_TEST`. Use the original pack for named shader dependencies. The extended pack is a separate input for mapped materials.

### Particle color and opacity

The optional particle color pack includes the cutout programs. Verify its identity against
[`ParticleColorStockPackSha256`](../Contracts/PreparedUrpMaterialFallbackBundle.cs).
Pass its bytes in the existing `stockPack` argument. The adapter selects
`/particle-color` during preparation for a non-instanced `Particles/Standard Unlit`
material with straight alpha, depth writes off, a 2D `_MainTex`, a Color
`_Color`, a saved float `_ColorMode` of zero and only `_ALPHABLEND_ON` active.
Every stored vertex variant of each selected primary pass must bind the
mesh color channel to COLOR. This includes regular meshes using the same
particle shader. The shader multiplies sampled RGBA by material tint and
vertex RGBA before fog. Unity supplies the changing vertex values, including
particle color over lifetime. No CPU particle enumeration is required.

Other standard particle color modes and previous packs keep their existing
mapping. This remains a degraded material. It does not recreate soft
particles, camera fade, flipbook blending or distortion.

### Blended images with custom property names

Under `BaseColorWithoutBloom`, a depth-write-off material without a declared
`_MainTex` can borrow a local 2D image and its tiling and offset. Each selected
primary pass and variant must agree on one base image, with UV0 forwarded
by the vertex program. The property name alone cannot establish this role.

* For One/One additive blending, the sampled RGB channels must reach their
  corresponding output channels. The material must supply a saved Color
  tint. Source alpha does not control visibility in this path.
* For straight alpha and SrcAlpha/One, the color pack above and a
  non-instanced material are required. The program must multiply sampled
  RGBA by unmodified vertex color and a material Color, lane for lane.
  A custom tint in place of `_Color` must be white both in the bundle and
  on the loaded material. The existing particle program supplies the product.

An ambiguous binding, a second active material image or opacity derived
from red stays on the previous path. These are fallback recipes only.
Preparing a recipe does not imply that a renderer used it.

### Host bindings

A text-only world prefab can use glyphs baked against a live host-owned
TextMeshPro font, with its matching material and atlas. Borrow the exact pair
from its owner at load time and retain it through glyph draws. This binding
applies to glyph meshes. The font, atlas and shader remain game assets.

### Compiled packs

The pinned packs were compiled using Unity 6000.3.13f1 and URP 17.3.0 for
Windows Direct3D11. They retain MONO, ordinary instancing and Single Pass
Instanced variants. A pack built from the same sources must still match the
archive and payload identities required by the consuming version.

| Pack | Consumer contract |
| --- | --- |
| Base | Required by the named fallback descriptors. Also supports mapped base color. |
| Cutout | Adds `fallback/base-color-cutout` for mapped alpha-tested surfaces. |
| Particle color | Adds vertex RGBA for eligible mapped Standard Unlit materials and includes cutout. |
| Premultiplied | Optional companion input under `premultipliedPack` for supported mapped surfaces. |

Use the exact hash and address in the
[`StockUrpNamedFallbackApproximation` descriptor](../../ShaderConversion/Contracts/StockUrpNamedFallbackApproximation.cs)
to verify the stock pack and load each shader. The optional premultiplied program
pack and its embedded Shader payload are pinned by
[`PreparedUrpMaterialFallbackBundle`](../../ShaderConversion.Unity/Contracts/PreparedUrpMaterialFallbackBundle.Premultiplied.cs),
with the base stock pack checked against the same stock descriptor. A matching
shader name does not establish native owner association. The consumer must
establish fallback linkage, subshader selection and any inherited-pass scheduling
before using the replacement. Loading this bundle alone does not fulfill an
original replacement requirement. Verify linkage and appearance in the target camera.

Other unavailable names, including literal `False`, literal `True` and the
custom fire fallback, remain unresolved declarations. They are not treated as
`Fallback Off`. The converter can preserve those declarations while converting
the main stored programs with `PreserveUnresolvedNamedFallbacks`. Rootless
parsed labels in the qualified Unity 2019 schemas require the separate
`PreserveUnresolvedParsedDependencies` option and remain unfulfilled obligations.
