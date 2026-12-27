# Optional URP pass routing

`ShaderConversion.UrpPassRouting` 0.1.0 is a standalone .NET Standard 2.0
module for a caller that already converts and qualifies compiled shaders for URP.
Reference it explicitly from your writer or conversion tool. The main converter
and Unity adapter run independently of this module.

## Route a qualified pass

Pass the mutable AssetsTools.NET Shader type tree from your converted copy and
the index of the subshader you qualified.

```csharp
using ShaderConversion.UrpPassRouting;

bool routed = UrpForwardPassRouting.TryRouteSingleForwardBase(shaderTree, subShaderIndex);
```

The helper looks for exactly one ordinary pass with a `LightMode` of
`ForwardBase` in that subshader. The tag key and value are matched
case-insensitively. The matching pass must declare the vertex and fragment
bits in its serialized program mask and have a single `LightMode` tag.
On success the helper sets that tag to `UniversalForwardOnly`. A missing,
unsupported or ambiguous match returns `false` and leaves the tree unchanged.

Serialize a successful change with your archive writer. Keep source
qualification, cache identity, program and resource binding, and runtime
validation in your consumer. The rewrite only changes routing metadata.
Compiled programs, legacy lighting and capture behavior remain the
responsibility of the conversion and runtime integration.

## Build

From the repository root, run the .NET SDK build.

```fish
dotnet build ShaderConversion.UrpPassRouting/ShaderConversion.UrpPassRouting.csproj -c Release
```

This module references AssetsTools.NET `3.0.5`. Keep the [project license](../LICENSE)
and the [dependency notices](../ShaderConversion/DEPENDENCY-LICENSES.txt) with the
corresponding components when redistributing them.
