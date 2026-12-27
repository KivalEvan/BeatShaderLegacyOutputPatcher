using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;

namespace ShaderConversion.Unity
{
    // This proves storage/resource ownership for an untouched native group. It never
    // reconstructs decoder words or grants the input to a private/global provider.
    internal sealed class PreviewOriginalSpsTextureHdrInputs
    {
        internal sealed class Input
        {
            internal readonly string Name, TextureName;
            internal readonly int Offset, BufferBytes;
            internal readonly PreviewNativeShaderPropertyMetadata TextureProperty;
            internal readonly IReadOnlyDictionary<long, long> Cubes;
            internal Input(string name, string textureName, int offset, int bytes,
                PreviewNativeShaderPropertyMetadata property, IDictionary<long, long> cubes)
            {
                Name = name; TextureName = textureName; Offset = offset; BufferBytes = bytes;
                TextureProperty = property;
                Cubes = new System.Collections.ObjectModel.ReadOnlyDictionary<long, long>(new Dictionary<long, long>(cubes));
            }
            internal bool Matches(PreviewMonoShaderContract.Buffer buffer, PreviewMonoShaderContract.Field field)
                => buffer.Name == "$Globals" && buffer.Bytes == BufferBytes && field.Name == Name && field.Offset == Offset
                    && IsVector(field);
            internal static bool IsVector(PreviewMonoShaderContract.Field field)
                => field.Type == 0 && field.Components == 4 && field.Rows == 0 && field.Count == 1 && field.ArraySize == 0;
        }

        private readonly ShaderConversionReport report;
        private readonly Input[] inputs;
        internal PreviewOriginalSpsTextureHdrInputs(ShaderConversionReport report, IEnumerable<Input> inputs)
        { this.report = report; this.inputs = inputs.ToArray(); }

        internal PreviewOriginalSpsTextureHdrOwner Bind(Material source, Material original, long owner,
            Func<long, UnityEngine.Object> getObject, PreviewMonoShaderContract[] contracts)
        {
            // Do not impose a new resource/getter contract on previously accepted
            // native groups whose generated fields are not exposed by this player.
            var needed = inputs.Where(input => source.HasProperty(input.Name)).ToArray();
            if (needed.Length == 0) return null;
            foreach (var contract in contracts)
                if (!ReferenceEquals(contract.Report, report) || contract.NativeMaterialGlobals != PreviewMonoShaderContract.NativeMaterialGroup.OriginalSpsGlobals
                    || !contract.OriginalSpsView || !contract.RetainsNativeMaterialBuffer("$Globals"))
                    throw new System.IO.InvalidDataException("Generated HDR inputs lost their exact retained original-SPS group.");
            foreach (var input in needed)
            {
                var fields = contracts.SelectMany(contract => contract.Buffers.SelectMany(buffer => buffer.Fields
                    .Where(field => field.Name == input.Name).Select(field => new { buffer, field }))).ToArray();
                if (fields.Length == 0 || fields.Any(value => !input.Matches(value.buffer, value.field))
                    || !input.Cubes.ContainsKey(owner))
                    throw new System.IO.InvalidDataException("Generated HDR input differs from its selected group or exact stored Material owner.");
            }
            return new PreviewOriginalSpsTextureHdrOwner(source, original, owner, getObject, needed);
        }
    }

    internal sealed class PreviewOriginalSpsTextureHdrOwner
    {
        private readonly Material source, original;
        private readonly Shader shader;
        private readonly long materialId;
        private readonly Func<long, UnityEngine.Object> getObject;
        private readonly PreviewOriginalSpsTextureHdrInputs.Input[] inputs;
        private readonly Cubemap[] cubes;
        private readonly PreviewNativeShaderPropertyLookup properties;

        internal PreviewOriginalSpsTextureHdrOwner(Material source, Material original, long materialId,
            Func<long, UnityEngine.Object> getObject, PreviewOriginalSpsTextureHdrInputs.Input[] inputs)
        {
            this.source = source; this.original = original; this.materialId = materialId;
            this.getObject = getObject; this.inputs = inputs; shader = source.shader;
            properties = new PreviewNativeShaderPropertyLookup(shader);
            cubes = inputs.Select(input => getObject(input.Cubes[materialId]) as Cubemap).ToArray();
            Validate(source);
        }

        internal bool Contains(string name) => inputs.Any(input => input.Name == name);
        internal void Validate(Material current)
        {
            if (!source || !original || !shader || current != source || source.shader != shader || original.shader != shader
                || getObject(materialId) != original)
                throw new System.IO.InvalidDataException("Generated HDR input lost its exact native Shader/Material owner.");
            for (int index = 0; index < inputs.Length; index++)
            {
                var input = inputs[index]; var cube = cubes[index];
                if (!source.HasProperty(input.Name) || properties.Contains(input.Name) || !properties.Contains(input.TextureName)
                    || !input.TextureProperty.EquivalentTo(PreviewNativeShaderPropertyMetadata.Read(shader, properties.GetIndex(input.TextureName))))
                    throw new NotSupportedException("Generated HDR input changed its implicit property class or declared Cube metadata: " + input.Name + ".");
                if (!cube || cube.dimension != UnityEngine.Rendering.TextureDimension.Cube
                    || getObject(input.Cubes[materialId]) != cube || original.GetTexture(input.TextureName) != cube
                    || source.GetTexture(input.TextureName) != cube)
                    throw new NotSupportedException("Generated HDR input changed its exact authored Cube owner: " + input.Name + ".");
            }
        }
        internal void ValidateCopy(Material copy)
        {
            Validate(source);
            if (!copy || copy.shader != shader || inputs.Where((input, index) => copy.GetTexture(input.TextureName) != cubes[index]).Any())
                throw new NotSupportedException("The retained native HDR group copy lost its exact Shader/Cube association.");
        }
        internal object Diagnostics() => inputs.Select((input, index) => new
        {
            input.Name, input.TextureName, input.Offset, input.BufferBytes,
            storedMaterialPathId = materialId, storedCubemapPathId = input.Cubes[materialId], nativeCubemapId = cubes[index] ? cubes[index].GetInstanceID() : 0,
            policy = "Exact implicit native input and original local Cube retained with the complete native material group; no decoder words read or supplied"
        }).ToArray();
    }

    public sealed partial class PreviewMonoShaderContract
    {
        private static PreviewOriginalSpsTextureHdrInputs ReadOriginalSpsTextureHdrInputs(AssetTypeValueField tree,
            AssetsFileInstance assets, AssetsManager manager, ShaderConversionReport report, PreviewMonoShaderContract[] contracts)
        {
            var properties = Items(Get(Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props");
            var candidates = contracts.SelectMany(contract => contract.Buffers.Where(buffer => buffer.Name == "$Globals")
                .SelectMany(buffer => buffer.Fields.Select(field => new { buffer, field })))
                .Where(value => value.field.Name.EndsWith("_HDR", StringComparison.Ordinal)
                    && !properties.Any(property => Get(property, "m_Name").AsString == value.field.Name))
                .GroupBy(value => value.field.Name, StringComparer.Ordinal).ToArray();
            if (candidates.Length == 0) return null;
            var owners = assets.file.GetAssetsOfType(AssetClassID.Material)
                .Select(info => new { info.PathId, Tree = manager.GetBaseField(assets, info) })
                .Where(owner => Number(Get(owner.Tree, "m_Shader"), "m_FileID") == 0
                    && Get(Get(owner.Tree, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
            var cubes = new HashSet<long>(assets.file.GetAssetsOfType(AssetClassID.Cubemap).Select(info => info.PathId));
            var inputs = new List<PreviewOriginalSpsTextureHdrInputs.Input>();
            foreach (var group in candidates)
            {
                string name = group.Key, textureName = name.Substring(0, name.Length - 4);
                var first = group.First();
                if (textureName.Length == 0 || !PreviewOriginalSpsTextureHdrInputs.Input.IsVector(first.field)
                    || group.Any(value => value.buffer.Bytes != first.buffer.Bytes || value.field.Key != first.field.Key || value.field.ArraySize != 0)) continue;
                var parents = properties.Where(property => Get(property, "m_Name").AsString == textureName).ToArray();
                if (parents.Length != 1 || parents.Any(property => Number(property, "m_Type") != 4
                    || Number(Get(property, "m_DefTexture"), "m_TexDim") != 4)
                    || contracts.Any(contract => !contract.Textures.Any(texture => texture.Name == textureName && texture.Dimension == 4))) continue;
                // The existing group qualifier validates complete original/added stage
                // metadata. Require the Cube in each exact source stage owning this field.
                var sources = report.RuntimeRequirements.Select(SelectedOriginalSource).Where(source => source != null && source.StereoInstancing
                    && source.Buffers.Any(buffer => buffer.Layout.SourceBufferName == "$Globals"
                        && buffer.Layout.Members.Any(member => member.Parameter.Semantic == name))).ToArray();
                if (sources.Length == 0 || sources.Any(source => source.Textures.Count(texture => texture.BindingName == textureName && texture.UnityDimension == 4) != 1)) continue;
                var assignments = new Dictionary<long, long>(); bool complete = owners.Length != 0;
                foreach (var owner in owners)
                {
                    var saved = Get(owner.Tree, "m_SavedProperties");
                    var textures = Items(saved, "m_TexEnvs").Where(entry => Get(entry, "first").AsString == textureName).ToArray();
                    if (textures.Length != 1) { complete = false; break; }
                    var pointer = Get(Get(textures[0], "second"), "m_Texture"); long path = Get(pointer, "m_PathID").AsLong;
                    if (Number(pointer, "m_FileID") != 0 || !cubes.Contains(path)) { complete = false; break; }
                    if (new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(bank => saved.Children.Any(child => child.FieldName == bank))
                        .Any(bank => Items(saved, bank).Any(entry => Get(entry, "first").AsString == name))) { complete = false; break; }
                    assignments.Add(owner.PathId, path);
                }
                if (complete) inputs.Add(new PreviewOriginalSpsTextureHdrInputs.Input(name, textureName, first.field.Offset,
                    first.buffer.Bytes, PreviewNativeShaderPropertyMetadata.ReadSerialized(parents[0]), assignments));
            }
            return inputs.Count == 0 ? null : new PreviewOriginalSpsTextureHdrInputs(report, inputs);
        }
    }
}
