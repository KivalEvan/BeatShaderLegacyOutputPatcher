using System;
using System.Collections.Generic;
using System.IO;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.Unity.UrpMaterialFallbackMetadata;

namespace ShaderConversion.Unity
{
    // One preparation owns the decisions for its exact pass trees. Never retain program
    // bytes or material values. A material can select a different subset of passes.
    internal sealed class FallbackBaseImageProof
    {
        internal enum Use { Opaque, Additive, VertexTint }
        internal readonly struct Result
        {
            public readonly bool Matched, HasTransform, Conditional;
            public readonly string Threshold, Tint;
            public Result(bool transform, string threshold, bool conditional, string tint)
            { Matched = true; HasTransform = transform; Threshold = threshold; Conditional = conditional; Tint = tint; }
        }

        private readonly Dictionary<(AssetTypeValueField pass, string image, string secondary, bool mask, Use use), Result> results =
            new Dictionary<(AssetTypeValueField, string, string, bool, Use), Result>();
        private readonly Dictionary<AssetTypeValueField, Dictionary<long, string>> passNames =
            new Dictionary<AssetTypeValueField, Dictionary<long, string>>();

        private Dictionary<long, string> Names(AssetTypeValueField pass)
        {
            if (!passNames.TryGetValue(pass, out var names))
            {
                try { names = FallbackShaderBindingInventory.NameIndices(pass); }
                catch (Exception e) when (e is InvalidDataException || e is ArgumentException || e is OverflowException || e is NotSupportedException)
                { names = null; }
                passNames.Add(pass, names);
            }
            return names;
        }

        // Absence can eliminate a stale property. Presence alone never selects an image.
        internal bool Referenced(AssetTypeValueField shader, UrpMaterialFallbackPassSelection selection, string name)
        {
            var subs = Items(Field(Field(shader, "m_ParsedForm"), "m_SubShaders"));
            foreach (var primary in selection.PrimaryPasses)
            {
                var pass = Items(Field(subs[primary.SubShaderIndex], "m_Passes"))[primary.PassIndex];
                var names = Names(pass);
                if (names == null || names.ContainsValue(name)) return true;
            }
            return false;
        }

        internal Result Resolve(AssetTypeValueField shader, UrpMaterialFallbackPassSelection selection,
            string image, string secondary, bool mask, Use use)
        {
            var subs = Items(Field(Field(shader, "m_ParsedForm"), "m_SubShaders"));
            ShaderProgramLayout layout = null;
            Result result = default;
            foreach (var primary in selection.PrimaryPasses)
            {
                var pass = Items(Field(subs[primary.SubShaderIndex], "m_Passes"))[primary.PassIndex];
                var key = (pass, image, secondary, mask, use);
                if (!results.TryGetValue(key, out var role))
                {
                    try { role = Inspect(shader, pass, image, secondary, mask, use, ref layout); }
                    catch (Exception e) when (e is UnsupportedProgramException || e is UnsupportedShaderException
                        || e is ShaderValidationException || e is InvalidDataException || e is ArgumentException
                        || e is KeyNotFoundException || e is NotSupportedException || e is OverflowException)
                    { role = default; }
                    results.Add(key, role);
                }
                if (!role.Matched || result.Matched && (result.Threshold != role.Threshold || result.Tint != role.Tint
                    || result.HasTransform != role.HasTransform))
                    return default;
                result = new Result(role.HasTransform, role.Threshold, result.Conditional || role.Conditional, role.Tint);
            }
            return result;
        }

        private Result Inspect(AssetTypeValueField shader, AssetTypeValueField pass, string image, string secondary,
            bool mask, Use use, ref ShaderProgramLayout layout)
        {
            var programs = Items(Field(Field(pass, "progFragment"), "m_SubPrograms"));
            if (programs.Count == 0 || !ShaderSerializationSchema.TryRead(shader, out var schema) || schema.IsPlayer) return default;
            var names = Names(pass);
            if (names == null) return default;
            bool transform = names.ContainsValue(image + "_ST");
            uint? forwarded = null;
            Result result = default;
            foreach (var program in programs)
            {
                var nested = program["m_Parameters"];
                var parameters = nested.IsDummy ? program : nested;
                var textures = parameters["m_TextureParams"];
                if (textures.IsDummy) return default;
                int color = -1, other = -1;
                foreach (var input in Items(textures))
                {
                    int slot = Integer(input, "m_Index");
                    if (slot < 0 || slot >= 128) return default;
                    string name = names[Integer(input, "m_NameIndex")];
                    if (name != image && name != secondary)
                    {
                        // Engine-supplied lighting can modulate the draw, never own its base image.
                        foreach (var property in Items(Field(Field(Field(shader, "m_ParsedForm"), "m_PropInfo"), "m_Props")))
                            if (Text(property, "m_Name") == name) return default;
                        continue;
                    }
                    if (Integer(input, "m_Dim") != 2) return default;
                    if (name == image && color < 0) color = slot;
                    else if (name == secondary && other < 0) other = slot;
                    else return default;
                }
                if (color < 0 || secondary != null && (other < 0 || color == other)) return default;
                layout ??= ShaderMetadataAccess.ReadLayout(shader, schema.EntrySize, failureContext: null);
                if (layout.IsMixed) return default;
                int index = Integer(program, "m_BlobIndex");
                if ((uint)index >= layout.TargetPrograms.Count) return default;
                var envelope = ShaderMetadataAccess.ParseProgram(layout.TargetPrograms[index], failureContext: null);
                if (envelope.ProgramType != Integer(program, "m_GpuProgramType")) return default;
                UnityBindings.Validate(envelope, program, id => names[id]);
                bool vertexTint = use == Use.VertexTint;
                bool matches = DxbcBaseImage.MatchPixel(envelope.Dxbc, color, mask ? other : -1, mask ? -1 : other,
                    out var clip, out bool conditionalImage, out uint semantic, vertexTint, out var tint);
                if (!matches && !conditionalImage) return default;
                if (use != Use.Opaque && clip.Buffer >= 0) return default;
                if (semantic != 0 || use != Use.Opaque)
                {
                    if (!matches || forwarded.HasValue && forwarded.Value != semantic) return default;
                    if (!forwarded.HasValue && !ForwardsInputs(pass, layout, names, semantic, vertexTint)) return default;
                    forwarded = semantic;
                }
                string threshold = null, tintName = null;
                if (matches && clip.Buffer >= 0)
                {
                    threshold = ParameterAt(parameters, names, clip.Buffer, clip.Offset, 1);
                    if (string.IsNullOrEmpty(threshold)) return default;
                }
                if (vertexTint)
                {
                    tintName = ParameterAt(parameters, names, tint.Buffer, tint.Offset, 4);
                    if (string.IsNullOrEmpty(tintName)) return default;
                }
                if (result.Matched && (result.Threshold != threshold || result.Tint != tintName)) return default;
                result = new Result(transform, threshold, result.Conditional || !matches, tintName);
            }
            return result;
        }

        private static bool ForwardsInputs(AssetTypeValueField pass, ShaderProgramLayout layout,
            Dictionary<long, string> names, uint semantic, bool vertexTint)
        {
            if (Items(Field(Field(pass, "progGeometry"), "m_SubPrograms")).Count != 0
                || Items(Field(Field(pass, "progHull"), "m_SubPrograms")).Count != 0
                || Items(Field(Field(pass, "progDomain"), "m_SubPrograms")).Count != 0) return false;
            var vertices = Items(Field(Field(pass, "progVertex"), "m_SubPrograms"));
            if (vertices.Count == 0) return false;
            foreach (var record in vertices)
            {
                // Unity vertex channel 4 is mesh UV0. Target 5 is the TEXCOORD0 input.
                bool found = false, color = false;
                foreach (var channel in Items(Field(Field(record, "m_Channels"), "m_Channels")))
                {
                    int target = Integer(channel, "target");
                    if (vertexTint && target == 3)
                    {
                        if (color || Integer(channel, "source") != 3) return false;
                        color = true;
                    }
                    if (target != 5) continue;
                    if (found || Integer(channel, "source") != 4) return false;
                    found = true;
                }
                int index = Integer(record, "m_BlobIndex");
                if (!found || vertexTint && !color || (uint)index >= layout.TargetPrograms.Count) return false;
                var envelope = ShaderMetadataAccess.ParseProgram(layout.TargetPrograms[index], failureContext: null);
                if (envelope.ProgramType != Integer(record, "m_GpuProgramType")) return false;
                UnityBindings.Validate(envelope, record, id => names[id]);
                if (!DxbcBaseImage.ForwardsInputs(envelope.Dxbc, semantic, vertexTint)) return false;
            }
            return true;
        }

        // Resolve a threshold or tint from the exact constant-buffer read.
        private static string ParameterAt(AssetTypeValueField parameters, Dictionary<long, string> names, int slot, int offset, int dimension)
        {
            string found = null;
            foreach (var binding in Items(Field(parameters, "m_ConstantBufferBindings")))
            {
                if (Integer(binding, "m_Index") != slot) continue;
                foreach (var buffer in Items(Field(parameters, "m_ConstantBuffers")))
                {
                    if (Integer(buffer, "m_NameIndex") != Integer(binding, "m_NameIndex")) continue;
                    foreach (var vector in Items(Field(buffer, "m_VectorParams")))
                    {
                        if (Integer(vector, "m_Index") != offset) continue;
                        if (found != null || Integer(vector, "m_Dim") != dimension || Integer(vector, "m_ArraySize") != 0) return null;
                        found = names[Integer(vector, "m_NameIndex")];
                    }
                }
            }
            return found;
        }
    }
}
