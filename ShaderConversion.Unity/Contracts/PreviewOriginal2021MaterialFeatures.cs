using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        /// <summary>Tries the supported original-player family for conditional lighting/layouts or a complete current-camera Vertex proof.</summary>
        /// <param name="convertedArtifactBytes">Verified converted artifact containing the exact report Shader and local Material owners.</param>
        /// <param name="report">Complete report-bound original-player source metadata. No source provider or native admission is supplied.</param>
        /// <param name="family">Source-proved family, or null outside this profile. Existing successful default readers keep their route.</param>
        /// <returns>True after complete source/added associations and all stored stage links are validated, without selecting a native Material.</returns>
        /// <exception cref="ArgumentNullException">Either input is null.</exception>
        /// <exception cref="InvalidDataException">Typed metadata, bytecode, selectors or source associations disagree.</exception>
        /// <exception cref="NotSupportedException">The player topology or source layout is unsupported.</exception>
        /// <remarks>ResolveOriginal2021Features requires exact native owner association and snapshots effective selectors.
        /// Selection does not enable generic material/global input substitution. The Vertex profile requires its separate current-camera executable/input proof and exact stored owner.
        /// The pass-scoped player shape retains its verified 2021.3.16f1 restriction. Recognized stage-scoped player shapes additionally require complete typed original-source descriptors
        /// and no declared RenderPipeline; the full source/added program, parameter, binding and selector proofs still run before a family is returned.
        /// Current vertex lights and original object-instanced execution remain unsupported. Capture and trail readers retain their separate source restrictions.</remarks>
        public static bool TryReadOriginal2021MaterialFeatureFamily(byte[] convertedArtifactBytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family)
            => TryReadOriginal2021MaterialFeatureFamily(convertedArtifactBytes, report, out family, null);

        internal static bool TryReadOriginal2021MaterialFeatureFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, PreviewMaterialArtifactSnapshot snapshot)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            family = null;
            if (!report.RuntimeRequirements.Any(requirement => requirement.Original2021Source != null)) return false;
            family = WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var metadata = Preview2021PlayerProgramReader.ReadFeatureFamily(tree, report);
                if (metadata.VertexCamera)
                {
                    var contract = ReadPlayerTree(tree, report);
                    ReadVertexCameraStoredInputs(contract, tree, assets, manager);
                    return new PreviewMaterialPassFamily(bytes, report, new[] { metadata.PassIndex }, metadata.Features, contract.VertexCamera.UnexposedInputs,
                        snapshot: snapshot, original2021Features: true, keywordOverridability: metadata.KeywordOverridability);
                }
                if (metadata.Features.Length == 0)
                {
                    ReadPlayerTree(tree, report);
                    return null;
                }
                if (!Preview2021PlayerProgramReader.TryReadUnionForFeatureRouting(tree, report, out var union, out var extentConflict))
                {
                    var selectableStates = metadata.States.Where(state => !state.Any(feature => feature.Value
                        && (feature.Key == "INSTANCING_ON" || feature.Key == "PROCEDURAL_INSTANCING_ON"
                            || feature.Key == "DOTS_INSTANCING_ON" || feature.Key == "VERTEXLIGHT_ON"))).ToArray();
                    if (selectableStates.Length == 0 || extentConflict.BufferName != "$Globals"
                        || !extentConflict.IsSeparatedAcross(selectableStates, metadata.StageDomains))
                        throw extentConflict.ToInvalidDataException();
                    // The source-bound reader has already validated every record and link. Recompose each
                    // report-bound selectable cohort independently; any conflict inside a cohort remains a hard failure.
                    foreach (var state in selectableStates) Preview2021PlayerProgramReader.ReadSelected(tree, report, state);
                    return new PreviewMaterialPassFamily(bytes, report, new[] { metadata.PassIndex }, metadata.Features, Array.Empty<string>(),
                        snapshot: snapshot, original2021Features: true, keywordOverridability: metadata.KeywordOverridability);
                }
                var blockers = union.Buffers.Where(buffer => buffer.Name == "UnityLighting").SelectMany(buffer => buffer.Fields)
                    .Where(field => !field.UnreadByProgram && !field.UnconsumedVarying && Preview2021PlayerProgramReader.IsLightingBlocker(field.Name)).ToArray();
                if (blockers.Length == 0 || !blockers.Any(field => metadata.ReadLightingBlockers.Contains(field.Name))) return null;
                return new PreviewMaterialPassFamily(bytes, report, new[] { metadata.PassIndex }, metadata.Features, Array.Empty<string>(),
                    snapshot: snapshot, original2021Features: true, keywordOverridability: metadata.KeywordOverridability);
            }, original2021Player: true, structuralPlayerFeatures: true);
            return family != null;
        }

        internal static PreviewMonoShaderContract[] ReadOriginal2021MaterialPasses(byte[] bytes, ShaderConversionReport report,
            int[] passes, IReadOnlyDictionary<string, bool> states)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var contract = ReadPlayerTree(tree, report, states);
                Require(passes.Length == 1 && passes[0] == contract.PassIndex && contract.Original2021DiagnosticView
                    && contract.HasNonInstancedViewer && !contract.Buffers.Any(buffer => buffer.DeferredOriginalInstancing),
                    "Original-2021 features require the exact non-instanced selected viewer pass.");
                ReadStoredNullTextureOwners(contract, tree, assets, manager);
                if (contract.VertexCamera != null) ReadVertexCameraStoredInputs(contract, tree, assets, manager);
                return new[] { contract };
            }, original2021Player: true, structuralPlayerFeatures: true);
    }

    internal static partial class Preview2021PlayerProgramReader
    {
        internal static bool IsLightingBlocker(string name)
        {
            switch (name)
            {
                case "unity_SHAr": case "unity_SHAg": case "unity_SHAb": case "unity_SHBr": case "unity_SHBg": case "unity_SHBb": case "unity_SHC":
                case "unity_4LightPosX0": case "unity_4LightPosY0": case "unity_4LightPosZ0": case "unity_4LightAtten0": case "unity_LightColor": return true;
                default: return false;
            }
        }

        private static FeatureFamily ReadFeatureCohorts(int passIndex, Variant[] vertices, Variant[] pixels, string[] names, byte[] flags)
        {
            const int maximumCohorts = 2048, maximumSelectorCells = 16 * maximumCohorts;
            var full = new[] { vertices, pixels };
            Require(full.All(records => records.Length > 0 && records.Length <= maximumCohorts), "Original-2021 feature stages exceed their bounded record domain.");
            Require(full[0].All(record => record.Bucket == 3) && full[1].All(record => record.Bucket == 3),
                "Original-2021 features require collapsed tier-independent player vertex/fragment records.");
            foreach (var record in full.SelectMany(records => records)) ProgramShaderModel(record);
            var domains = full.Select(records => new HashSet<string>(records.SelectMany(record => record.Keywords), StringComparer.Ordinal)).ToArray();
            var stages = full.Select(records => records.Where(record => !record.Keywords.Any(Instanced))
                .GroupBy(record => new
                {
                    ShaderModel = ProgramShaderModel(record),
                    Selector = string.Join(";", record.Keywords.OrderBy(key => key, StringComparer.Ordinal))
                })
                .Select(group => group.First()).ToArray()).ToArray();
            Require(stages.All(records => records.Length != 0), "Original-2021 features have no complete non-instanced stage pair.");
            var all = stages.SelectMany(records => records).ToArray();
            var common = new HashSet<string>(all[0].Keywords, StringComparer.Ordinal);
            foreach (var variant in all) common.IntersectWith(variant.Keywords);
            var features = all.SelectMany(variant => variant.Keywords).Distinct(StringComparer.Ordinal).Where(key => !common.Contains(key))
                .Concat(domains.SelectMany(domain => domain).Where(Instanced)).Distinct(StringComparer.Ordinal).OrderBy(key => key, StringComparer.Ordinal).ToArray();
            Require(!features.Any(key => key == "UNITY_SINGLE_PASS_STEREO" || key == "STEREO_MULTIVIEW_ON")
                && (long)features.Length * Math.Max(stages[0].Length, stages[1].Length) <= maximumSelectorCells,
                "Original-2021 feature selectors exceed the supported bounded stereo domain.");
            var shared = new HashSet<string>(domains[0], StringComparer.Ordinal); shared.IntersectWith(domains[1]);
            var states = new Dictionary<string, IReadOnlyDictionary<string, bool>>(StringComparer.Ordinal);
            foreach (var vertex in stages[0])
            foreach (var pixel in stages[1])
            {
                if (ProgramShaderModel(vertex) != ProgramShaderModel(pixel)) continue;
                if (shared.Any(key => vertex.Keywords.Contains(key) != pixel.Keywords.Contains(key))) continue;
                var state = features.ToDictionary(key => key, key => vertex.Keywords.Contains(key) || pixel.Keywords.Contains(key), StringComparer.Ordinal);
                states[string.Join("", features.Select(key => state[key] ? "1" : "0"))] = state;
                Require(states.Count <= maximumCohorts && (long)states.Count * features.Length <= maximumSelectorCells,
                    "Original-2021 feature cohort storage exceeds its bound.");
            }
            Require(states.Count != 0, "Original-2021 features have no compatible stage pair.");
            return new FeatureFamily
            {
                PassIndex = passIndex, Features = features,
                StageDomains = domains.Select(domain => domain.OrderBy(key => key, StringComparer.Ordinal).ToArray()).ToArray(),
                States = states.Values.ToArray(),
                KeywordOverridability = features.ToDictionary(key => key, key => flags[Array.IndexOf(names, key)] == 0, StringComparer.Ordinal),
                ReadLightingBlockers = full.SelectMany(records => records).Where(record => !record.Keywords.Any(Instanced))
                    .SelectMany(ReadLightingBlockers).Distinct(StringComparer.Ordinal).ToArray()
            };
        }

        private static Variant[] SelectFeatures(Variant[] records, IReadOnlyDictionary<string, bool> states)
        {
            var domain = new HashSet<string>(records.SelectMany(record => record.Keywords), StringComparer.Ordinal);
            return records.Where(record => states.All(state => !domain.Contains(state.Key) || record.Keywords.Contains(state.Key) == state.Value)).ToArray();
        }

        private static void ValidateCompleteLinks(Variant[] vertices, Variant[] pixels)
        {
            if (vertices.Length == 0 && pixels.Length == 0) return;
            Require(vertices.Length != 0 && pixels.Length != 0, "Original-2021 player additions lack a complete opposite stage.");
            var shared = new HashSet<string>(vertices.SelectMany(variant => variant.Keywords), StringComparer.Ordinal);
            shared.IntersectWith(pixels.SelectMany(variant => variant.Keywords));
            string Selector(Variant variant) => string.Join(";", variant.Keywords.Where(shared.Contains).OrderBy(key => key, StringComparer.Ordinal));
            foreach (var variant in vertices.Concat(pixels))
            {
                var peers = variant.StageName == "progVertex" ? pixels : vertices;
                var linked = peers.Where(peer => peer.Bucket == variant.Bucket && Selector(peer) == Selector(variant)
                    && ProgramShaderModel(peer) == ProgramShaderModel(variant))
                    .Select(peer => peer.OriginalSource.OriginalProgramIndex).Distinct().OrderBy(index => index).ToArray();
                Require(linked.Length != 0 && variant.OriginalSource.LinkedOriginalProgramIndices.OrderBy(index => index).SequenceEqual(linked),
                    "Original-2021 source links differ from the complete preserved model/tier/keyword stage cohort.");
            }
        }

        private static void ValidateUnobservedCarrierPrograms(Variant[] vertices, Variant[] pixels)
        {
            var paired = vertices.Where(variant => Added(variant) && variant.OriginalSource.UnobservedInstanceCarrier).ToArray();
            if (paired.Length == 0) return;
            var originalVertices = vertices.Where(variant => !variant.Keywords.Contains(SupportContract.Keyword)).ToArray();
            var originalPixels = pixels.Where(variant => !variant.Keywords.Contains(SupportContract.Keyword)).ToArray();
            var addedPixels = pixels.Where(Added).ToArray();
            // Use every preserved source record to derive the backend's complete
            // same-pass selector domain; an omitted compatibility peer grants no proof.
            var shared = new HashSet<string>(originalVertices.SelectMany(variant => variant.Keywords), StringComparer.Ordinal);
            shared.IntersectWith(originalPixels.SelectMany(variant => variant.Keywords));
            string Selector(Variant variant) => string.Join(";", variant.Keywords.Where(shared.Contains).OrderBy(key => key, StringComparer.Ordinal));
            foreach (var vertex in paired)
            {
                var source = vertex.OriginalSource;
                var retained = originalVertices.Where(variant => variant.ProgramIndex == source.OriginalProgramIndex
                    && variant.ParameterIndex == vertex.ParameterIndex && variant.Bucket == vertex.Bucket
                    && ReferenceEquals(variant.Common, vertex.Common)).ToArray();
                Require(retained.Length == 1, "Original 2021 unobserved carrier lacks its exact same-pass vertex source.");
                uint pixelType = ProgramShaderModel(vertex) == 4 ? 17u : 18u;
                var originals = originalPixels.Where(pixel => pixel.Bucket == vertex.Bucket
                    && pixel.Keywords.Contains("STEREO_INSTANCING_ON") && Convert.ToUInt32(Member(pixel.Program, "ProgramType")) == pixelType
                    && Selector(pixel) == Selector(retained[0])).ToArray();
                Require(originals.Length != 0 && source.LinkedOriginalProgramIndices.OrderBy(index => index)
                    .SequenceEqual(originals.Select(pixel => pixel.ProgramIndex).Distinct().OrderBy(index => index)),
                    "Original 2021 unobserved carrier requires its complete preserved fragment cohort.");
                var peers = originals.Select(original =>
                {
                    var matches = addedPixels.Where(pixel => pixel.OriginalSource.OriginalProgramIndex == original.ProgramIndex
                        && pixel.ParameterIndex == original.ParameterIndex && pixel.Bucket == original.Bucket
                        && ReferenceEquals(pixel.Common, original.Common)).ToArray();
                    Require(matches.Length == 1 && !matches[0].OriginalSource.UnobservedInstanceCarrier
                        && matches[0].OriginalSource.LinkedOriginalProgramIndices.Contains(source.OriginalProgramIndex),
                        "Original 2021 unobserved carrier requires every exact mutually linked added fragment.");
                    return matches[0];
                }).ToArray();
                var proof = D3D11Original2021Source.PreserveWithUnobservedCarrier((byte[])Member(vertex.OriginalProgram, "Dxbc"),
                    source.Plan, peers.Select(peer => (byte[])Member(peer.OriginalProgram, "Dxbc")).ToArray(),
                    peers.Select(peer => peer.OriginalSource.Plan).ToArray());
                Require(proof.RejectionKind == ProgramRejectionKind.None && proof.Program.SequenceEqual((byte[])Member(vertex.Program, "Dxbc")),
                    "Original 2021 appended bytecode differs from its exact paired unobserved-carrier source proof.");
            }
        }

        private static void ValidateSelectedLinks(Variant[] vertices, Variant[] pixels,
            Variant[] orderedVertices, Variant[] orderedPixels)
        {
            Require(vertices.Length != 0 && pixels.Length != 0 && vertices.Concat(pixels).All(variant => !variant.Keywords.Any(Instanced)),
                "Original-2021 native selectors have no complete non-instanced added stage pair.");
            // An ordered static camera can retain an inert stored keyword. A real vertex-light
            // variant still needs its original provider.
            if (!HasOnlyInertVertexLights(vertices, orderedVertices) || !HasOnlyInertVertexLights(pixels, orderedPixels))
                throw new NotSupportedException("Original-2021 feature selection has no current per-object vertex-light provider; the selected VERTEXLIGHT_ON cohort remains unsupported.");
            foreach (var vertex in vertices)
            foreach (var pixel in pixels)
                Require(vertex.OriginalSource.LinkedOriginalProgramIndices.Contains(pixel.OriginalSource.OriginalProgramIndex)
                    && pixel.OriginalSource.LinkedOriginalProgramIndices.Contains(vertex.OriginalSource.OriginalProgramIndex),
                    "Selected Original-2021 vertex/fragment records have no mutual proved source link.");
        }

        private static bool HasOnlyInertVertexLights(Variant[] selected, Variant[] family)
        {
            const string keyword = "VERTEXLIGHT_ON";
            foreach (var variant in selected)
            {
                if (!variant.Keywords.Contains(keyword)) continue;
                if (family == null) return false;
                var baseKeywords = variant.Keywords.Where(key => key != keyword).ToArray();
                var code = (byte[])Member(variant.Program, "Dxbc");
                if (!family.Any(other => other.Bucket == variant.Bucket && other.ParameterIndex == variant.ParameterIndex
                    && ReferenceEquals(other.Common, variant.Common) && other.Keywords.SequenceEqual(baseKeywords)
                    && code.AsSpan().SequenceEqual((byte[])Member(other.Program, "Dxbc")))) return false;
            }
            return true;
        }

        private static string[] ReadLightingBlockers(Variant variant)
        {
            var fields = variant.OriginalSource.Buffers.Where(buffer => buffer.BindingName == "UnityLighting")
                .SelectMany(buffer => buffer.Fields.Where(field => IsLightingBlocker(field.BindingName) && field.UnityNumericType == 0
                    && field.Rows == 1 && field.Columns == 4 && field.StructureName == null)
                    .Select(field => new { field.BindingName, buffer.Register, field.ByteOffset, Bytes = Math.Max(1, field.ArrayElements) * 16 })).ToArray();
            if (fields.Length == 0) return Array.Empty<string>();
            var reads = new HashSet<string>(StringComparer.Ordinal);
            object Core(string method, params object[] arguments)
            {
                try { return typeof(D3D11ProgramValidator).Assembly.GetType("ShaderConversion.Core.DxbcFormat", true).GetMethod(method, Members).Invoke(null, arguments); }
                catch (TargetInvocationException error) { throw new InvalidDataException("Original-2021 executable field-read proof failed.", error.InnerException); }
            }
            object Optional(object value, string name) => value.GetType().GetField(name, Members)?.GetValue(value)
                ?? value.GetType().GetProperty(name, Members)?.GetValue(value);
            IEnumerable<object> Operands(object operand)
            {
                yield return operand;
                foreach (var index in Sequence(Member(operand, "Indices")))
                    if (Optional(index, "Relative") is object relative)
                        foreach (var child in Operands(relative)) yield return child;
            }
            int Integer(object value, string name) => Convert.ToInt32(Member(value, name));
            var sections = Sequence(Core("ParseContainer", Member(variant.Program, "Dxbc"))).ToArray();
            var code = sections.Single(section => (string)Member(section, "Tag") == "SHDR" || (string)Member(section, "Tag") == "SHEX");
            var shader = Core("DecodeShader", Member(code, "Data"));
            foreach (var instruction in Sequence(Member(shader, "Instructions")))
            {
                if ((bool)Core("IsDeclaration", Integer(instruction, "Opcode"))) continue;
                foreach (var operand in Sequence(Member(instruction, "Operands")).SelectMany(Operands).Where(operand => Integer(operand, "Kind") == 8))
                {
                    var indices = Sequence(Member(operand, "Indices")).ToArray();
                    if (indices.Length != 2 || indices.Any(index => Optional(index, "Relative") != null)) continue;
                    long slot = Convert.ToInt64(Member(indices[0], "Immediate")), row = Convert.ToInt64(Member(indices[1], "Immediate"));
                    int components = Integer(operand, "Components"), selection = Integer(operand, "Selection"), mask;
                    if (selection == 0) mask = components;
                    else if (selection == 2) mask = 1 << components;
                    else if (selection == 1) { mask = 0; for (int lane = 0; lane < 4; lane++) mask |= 1 << (components >> lane * 2 & 3); }
                    else continue;
                    foreach (var field in fields.Where(field => field.Register == slot && Enumerable.Range(0, 4).Any(lane => (mask & 1 << lane) != 0
                        && row * 16 + lane * 4 >= field.ByteOffset && row * 16 + lane * 4 < (long)field.ByteOffset + field.Bytes))) reads.Add(field.BindingName);
                }
            }
            return reads.OrderBy(name => name, StringComparer.Ordinal).ToArray();
        }
    }
}
