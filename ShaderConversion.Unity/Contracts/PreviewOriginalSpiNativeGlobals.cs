using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal bool UsesOriginalSpiNativeGlobals => NativeMaterialGlobals == NativeMaterialGroup.OriginalSpiGlobals;
        private PreviewStoredNativeMaterialOwner originalSpiNativeMaterialOwner;

        /// <summary>Tries retaining the unchanged native $Globals group of one genuine original-SPI camera pass.</summary>
        /// <param name="bytes">Converted artifact with the exact Shader report and local Material owners; copied by the returned family.</param>
        /// <param name="report">Complete original-SPI report, kept unchanged through family release.</param>
        /// <param name="family">Qualified selector family, or null when its source, arrays, resources or ownership are outside this profile.</param>
        /// <returns>True only when every selected cohort retains the exact complete source group. No native values or resources are supplied.</returns>
        /// <remarks>Optional discovery declines unsupported or inconsistent certificates, leaving existing readers available.
        /// Only unchanged non-object-instanced vertex/fragment sources and Float32 scalar/vector groups with unexposed numeric arrays qualify.
        /// ResolveOriginalSpiNativeGlobals must associate the exact stored/native owner and optional checked tint witness. Rendering keeps the
        /// existing controlled static input and property-block policy. Native Material/global/default precedence and empty storage remain engine-owned.</remarks>
        /// <exception cref="ArgumentNullException">The artifact or report is null.</exception>
        public static bool TryReadOriginalSpiNativeGlobalsFamily(byte[] bytes, ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => TryReadOriginalSpiNativeGlobalsFamily(bytes, report, out family, null);

        internal static bool TryReadOriginalSpiNativeGlobalsFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, PreviewMaterialArtifactSnapshot snapshot)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            family = null;
            if (!report.RuntimeRequirements.Any(requirement => requirement.OriginalSpiSource?.Buffers.Any(buffer =>
                buffer.Layout.SourceBufferName == "$Globals" && buffer.Layout.Members.Any(member =>
                    member.Parameter.ArrayCount > 0 && !member.IsMaterialProperty)) == true)) return false;
            try
            {
                family = WithMaterialTree(bytes, report, (tree, assets, manager) =>
                {
                    var pass = OriginalSpiNativePass(tree); bool legacy = UsesLegacyKeywordSchema(tree);
                    var cohorts = ReadMaterialFeatureCohorts(pass, legacy);
                    Require(!cohorts.RetainsInstancing && !cohorts.Features.Any(IsObjectInstancingSelector),
                        "Original-SPI native groups cannot select object-instancing cohorts.");
                    var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
                    Require(properties.All(property => property.Value >= 0 && property.Value <= 4), "Unsupported native Material property type.");
                    ValidateOriginalSpiNativeSources(tree, pass, report, legacy);
                    var contracts = cohorts.States.Select(states => ReadTree(tree, report, legacy, 0, states)).ToArray();
                    Require(contracts.Length != 0 && contracts.All(OriginalSpiNativeGlobalsLayout), "Unsupported original-SPI native group layout.");
                    Require(contracts.All(contract => contract.Buffers.Single(buffer => buffer.Name == "$Globals").Fields.Any(field =>
                        field.ArraySize > 0 && !field.UnreadByProgram && !field.UnconsumedVarying && !properties.ContainsKey(field.Name))),
                        "Original-SPI native groups require a consumed unexposed array.");
                    var unexposed = new HashSet<string>(contracts.SelectMany(contract => contract.Buffers.SelectMany(buffer => buffer.Fields)
                        .Select(field => field.Name).Concat(contract.Textures.Select(texture => texture.Name)))
                        .Where(name => !properties.ContainsKey(name)), StringComparer.Ordinal);
                    ReadOriginalSpiNativeOwners(tree, assets, manager, report, unexposed);
                    return new PreviewMaterialPassFamily(bytes, report, new[] { 0 }, cohorts.Features, unexposed.ToArray(),
                        nativeMaterialGlobals: NativeMaterialGroup.OriginalSpiGlobals, nativePropertyTypes: properties,
                        retainOriginalInstancingCapability: true, snapshot: snapshot);
                });
            }
            catch (InvalidDataException) { return false; }
            catch (NotSupportedException) { return false; }
            return family != null;
        }

        internal static PreviewMonoShaderContract[] ReadOriginalSpiNativeGlobalsPasses(byte[] bytes, ShaderConversionReport report,
            IReadOnlyDictionary<string, bool> states)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var pass = OriginalSpiNativePass(tree); bool legacy = UsesLegacyKeywordSchema(tree);
                ValidateOriginalSpiNativeSources(tree, pass, report, legacy);
                Require(states != null && !states.Keys.Any(IsObjectInstancingSelector), "Original-SPI native groups require their exact non-object-instanced selector cohort.");
                var contract = ReadTree(tree, report, legacy, 0, states);
                Require(OriginalSpiNativeGlobalsLayout(contract), "Selected original-SPI native group changed its exact layout.");
                contract.NativeMaterialGlobals = NativeMaterialGroup.OriginalSpiGlobals;
                var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
                var unexposed = new HashSet<string>(contract.Buffers.SelectMany(buffer => buffer.Fields).Select(field => field.Name)
                    .Concat(contract.Textures.Select(texture => texture.Name)).Where(name => !properties.ContainsKey(name)), StringComparer.Ordinal);
                contract.StoredMaterialOwners = ReadOriginalSpiNativeOwners(tree, assets, manager, report, unexposed);
                contract.MaterialTextureDefaults = ReadMaterialTextureDefaults(tree, new[] { contract });
                ReadOptionalNativeGlobalTextures(contract, tree, assets, manager);
                return new[] { contract };
            });

        private static AssetTypeValueField OriginalSpiNativePass(AssetTypeValueField tree, bool allowProceduralVariants = false)
        {
            var schema = ReadSerializationSchema(tree); var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            Require(!schema.IsPlayer && subs.Count == 1 && HasNoNonModifiableTextures(tree), "Original-SPI native groups require one flat subshader without immutable texture overrides.");
            var passes = Items(subs[0], "m_Passes");
            Require(passes.Count == 1 && Number(passes[0], "m_Type") == 0 && Number(passes[0], "m_ProgramMask") == 6
                && (allowProceduralVariants || !schema.HasProceduralFlag || !Get(passes[0], "m_HasProceduralInstancingVariant").AsBool)
                && new[] { "progGeometry", "progHull", "progDomain" }.All(stage => Items(Get(passes[0], stage), "m_SubPrograms").Count == 0),
                "Original-SPI native groups require one ordinary vertex/fragment pass.");
            var modes = Items(Get(Get(passes[0], "m_State"), "m_Tags"), "tags")
                .Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                .Select(tag => Get(tag, "second").AsString).ToArray();
            Require(modes.Length == 0 || modes.Length == 1 && (modes[0].Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                || modes[0].Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase)), "Original-SPI native groups require an ordinary camera pass.");
            return passes[0];
        }

        private static void ValidateOriginalSpiNativeSources(AssetTypeValueField tree, AssetTypeValueField pass,
            ShaderConversionReport report, bool legacy)
            => ValidateOriginalSpiNativeSources(tree, pass, report, legacy, null);

        private static void ValidateOriginalSpiNativeSources(AssetTypeValueField tree, AssetTypeValueField pass,
            ShaderConversionReport report, bool legacy, OriginalSpiCarrierProofs carrierProofs)
        {
            var sources = report.RuntimeRequirements.Where(requirement => requirement.OriginalSpiSource != null).ToArray();
            Require(report.OriginalProgramCount > 0 && report.OutputProgramCount <= 2048
                && sources.Length == report.StageConversions.Count && sources.Length == report.OutputProgramCount - report.OriginalProgramCount
                && sources.Length != 0 && !report.RuntimeRequirements.Any(requirement => SelectedOriginalSource(requirement) != null
                    || requirement.Original2021Source != null || requirement.OriginalTessellationSource != null),
                "Original-SPI native groups require complete unmixed source reports.");
            var programs = ReadFlatSpiCapturePrograms(tree, ReadSerializationSchema(tree).EntrySize);
            Require(programs.Length == report.OutputProgramCount, "Original-SPI native group program table differs from its report.");
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            var added = new HashSet<int>(); var validated = new Dictionary<int, byte[]>();
            foreach (string stage in new[] { "progVertex", "progFragment" })
            {
                var records = Items(Get(pass, stage), "m_SubPrograms");
                Require(!records.Any(record => Keywords(record, names, legacy).Any(IsObjectInstancingSelector)), "Original-SPI native groups retain no object-instancing program.");
                foreach (var record in records.Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)))
                {
                    int index = Number(record, "m_BlobIndex");
                    Require(index >= report.OriginalProgramCount && index < programs.Length && added.Add(index), "Original-SPI native group compatibility index is absent or repeated.");
                    var requirement = sources[index - report.OriginalProgramCount]; var source = requirement.OriginalSpiSource;
                    Require(requirement.SubShaderIndex == 0 && requirement.PassIndex == 0 && source.Plan.Stage == (stage == "progVertex" ? 1 : 0)
                        && source.Plan.Stereo && source.StaticFirstEye == null && !source.Plan.BaseBuffer.HasValue && !source.Plan.StructuredBufferRegister.HasValue
                        && source.Plan.Buffers.All(buffer => buffer.ElementStrideRows == 0) && source.OriginalProgramIndex >= 0 && source.OriginalProgramIndex < report.OriginalProgramCount,
                        "Original-SPI native group has an adapted or instance-dependent source.");
                    var originals = records.Where(original => Number(original, "m_BlobIndex") == source.OriginalProgramIndex
                        && !Keywords(original, names, legacy).Contains(SupportContract.Keyword)
                        && MatchesFlatSpiCaptureRecord(original, record, names, legacy, source)).ToArray();
                    Require(originals.Length != 0 && originals.All(original => original.WriteToByteArray(false).SequenceEqual(originals[0].WriteToByteArray(false))),
                        "Original-SPI native group has no complete preserved source record.");
                    byte[] code = ValidateFlatSpiCaptureProgram(programs, originals[0], index, source, names, legacy);
                    var converted = report.StageConversions[index - report.OriginalProgramCount];
                    var preserved = carrierProofs == null ? D3D11Original2021Source.Preserve(code, source.Plan)
                        : carrierProofs.Preserve(source, code);
                    Require(preserved.Success, "Original-SPI native group source bounds or eye proof failed.");
                    var expected = preserved.Report;
                    Require((!converted.OriginalProgramIndex.HasValue || converted.OriginalProgramIndex == source.OriginalProgramIndex)
                        && (converted.OriginalProgramSha256 == null || converted.OriginalProgramSha256 == PreviewCameraCaptureArtifact.Hash(code))
                        && (converted.OutputProgramSha256 == null || converted.OutputProgramSha256 == PreviewCameraCaptureArtifact.Hash(code))
                        && converted.VersionToken == expected.VersionToken && converted.Stage == expected.Stage
                        && converted.StereoInstancing == expected.StereoInstancing && converted.OriginalInstructionCount == expected.OriginalInstructionCount
                        && converted.UnchangedOriginalInstructionCount == expected.UnchangedOriginalInstructionCount
                        && converted.InsertedInstructionCount == 0 && converted.ChangedOriginalInstructionOffsets != null && converted.ChangedOriginalInstructionOffsets.Count == 0
                        && converted.OriginalInputs != null && converted.OriginalInputs.Select(InputKey).SequenceEqual(expected.OriginalInputs.Select(InputKey)),
                        "Original-SPI native group differs from its complete unchanged stage proof.");
                    ValidateOriginalSpiNativeBufferMetadata(record, source, names);
                    Require(!validated.TryGetValue(source.OriginalProgramIndex, out var previous) || previous.SequenceEqual(code), "Original-SPI source has conflicting compatibility programs.");
                    validated[source.OriginalProgramIndex] = code;
                }
            }
            Require(added.SetEquals(Enumerable.Range(report.OriginalProgramCount, sources.Length)), "Original-SPI native group source coverage is incomplete.");
            foreach (var requirement in sources)
            {
                var source = requirement.OriginalSpiSource;
                Require(source.LinkedOriginalProgramIndices != null && source.LinkedOriginalProgramIndices.Count != 0
                    && source.LinkedOriginalProgramIndices.All(index => sources.Any(peer => peer.OriginalSpiSource.OriginalProgramIndex == index
                        && peer.OriginalSpiSource.Plan.Stage != source.Plan.Stage)), "Original-SPI native group stage links are incomplete.");
                if (source.Plan.Stage != 0) continue;
                foreach (var vertex in sources.Select(value => value.OriginalSpiSource).Where(value => value.Plan.Stage == 1
                    && source.LinkedOriginalProgramIndices.Contains(value.OriginalProgramIndex)))
                    Require(carrierProofs?.OwnsLink(vertex, source, validated[vertex.OriginalProgramIndex], validated[source.OriginalProgramIndex]) == true
                        || D3D11Original2021Source.ValidateLink(validated[vertex.OriginalProgramIndex], vertex.Plan,
                            validated[source.OriginalProgramIndex], source.Plan).Success, "Original-SPI native group source interface proof failed.");
            }
        }

        private static string InputKey(StageInput input) => input.Semantic + ":" + input.SemanticIndex + ":" + input.SystemValue
            + ":" + input.ComponentType + ":" + input.Register + ":" + input.SignatureMask + ":" + input.UsedMask + ":" + input.DeclaredMask + ":" + input.ConsumedMask;

        private static void ValidateOriginalSpiNativeBufferMetadata(AssetTypeValueField record, OriginalSpiSourceData source,
            Dictionary<long, string> names)
        {
            var groups = Items(record, "m_ConstantBuffers");
            Require(groups.Count == source.Buffers.Count, "Original-SPI native buffer descriptor coverage differs.");
            foreach (var group in groups)
            {
                string name = Name(group, names); int size = Number(group, "m_Size");
                var descriptors = source.Buffers.Where(buffer => buffer.Layout.SourceBufferName == name).ToArray();
                var bindings = Items(record, "m_ConstantBufferBindings").Where(binding => Name(binding, names) == name).ToArray();
                Require(descriptors.Length == 1 && bindings.Length == 1 && descriptors[0].Register == Number(bindings[0], "m_Index")
                    && !descriptors[0].ContainsAdaptedInt32Eye && descriptors[0].Layout.ByteSize == size
                    && Items(group, "m_StructParams").Count == 0, "Original-SPI native buffer register, extent or source shape differs.");
                var fields = Items(group, "m_VectorParams").Select(field => ReadField(field, names, false, name, size))
                    .Concat(Items(group, "m_MatrixParams").Select(field => ReadField(field, names, true, name, size))).ToArray();
                Require(fields.Length == descriptors[0].Layout.Members.Count && fields.All(field =>
                    descriptors[0].Layout.Members.Count(member => SameNativeField(member.Parameter, field)) == 1), "Original-SPI native buffer fields differ from the source descriptor.");
                var banks = source.Plan.Buffers.Where(buffer => buffer.Register == descriptors[0].Register).ToArray();
                Require(banks.Length == 1 && banks[0].Rows <= size / 16, "Original-SPI native buffer has no exact read-bound bank.");
                var masks = new int[banks[0].Rows];
                foreach (var field in fields)
                for (int element = 0; element < field.Count; element++)
                for (int row = 0; row < (field.Rows == 4 ? 4 : 1); row++)
                for (int lane = 0; lane < field.Components; lane++)
                {
                    int offset = field.Offset + element * (field.Rows == 4 ? 64 : field.ArraySize > 0 ? 16 : field.Components * 4) + row * 16 + lane * 4;
                    if (offset / 16 < masks.Length) masks[offset / 16] |= 1 << (offset % 16 / 4);
                }
                Require(masks.SequenceEqual(banks[0].ReadableMasks), "Original-SPI native buffer read masks differ from complete typed source fields.");
            }
        }

        internal static bool OriginalSpiNativeGlobalsLayout(PreviewMonoShaderContract contract)
        {
            var group = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "$Globals");
            if (!contract.HasNonInstancedViewer || contract.Capture != null || contract.OriginalSpsView || contract.Original2021DiagnosticView
                || contract.CurrentCameraViewport0Diagnostic || contract.NativeScheduling != null || contract.TriangleGeometryStage || contract.Tessellation != null
                || contract.Buffers.Any(buffer => buffer.DeferredOriginalInstancing || buffer.Name.StartsWith("UnityInstancing_", StringComparison.Ordinal) || buffer.Name == "UnityDrawCallInfo")
                || group == null || group.Bytes <= 0 || group.Bytes > 65536 || group.Bytes % 16 != 0 || group.MergedDeclaredExtents || group.Fields.Length == 0
                || group.Fields.Any(field => field.Type != 0 || field.Rows != 0 || field.Components < 1 || field.Components > 4 || field.Offset < 0 || field.Offset % 4 != 0
                    || field.ArraySize == 0 && (field.Count != 1 || field.Offset % 16 + field.Components * 4 > 16)
                    || field.ArraySize > 0 && (field.Count != field.ArraySize || field.Components != 1 && field.Components != 4 || field.Offset % 16 != 0)
                    || (long)field.Offset + NativeMaterialFieldBytes(field) > group.Bytes || field.Name.StartsWith("unity_", StringComparison.Ordinal)
                    || field.Name.StartsWith("_ShaderConversion_", StringComparison.Ordinal) || PreviewMonoBindings.IsCurrentInput(field.Name, true))) return false;
            var ordered = group.Fields.OrderBy(field => field.Offset).ToArray();
            return ordered.Select(field => field.Name).Distinct(StringComparer.Ordinal).Count() == ordered.Length
                && ordered.Zip(ordered.Skip(1), (left, right) => left.Offset + NativeMaterialFieldBytes(left) <= right.Offset).All(value => value);
        }

        private static long[] ReadOriginalSpiNativeOwners(AssetTypeValueField tree, AssetsFileInstance assets, AssetsManager manager,
            ShaderConversionReport report, HashSet<string> unexposed)
        {
            var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => new { info.PathId, Tree = manager.GetBaseField(assets, info) })
                .Where(owner => Number(Get(owner.Tree, "m_Shader"), "m_FileID") == 0
                    && Get(Get(owner.Tree, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
            RequireStoredUnexposedInputAbsence(owners.Select(owner => owner.Tree).ToArray(), unexposed);
            return owners.Select(owner => owner.PathId).ToArray();
        }

        internal PreviewMonoShaderContract WithOriginalSpiNativeGlobalsOwner(Shader shader, long pathId, Func<long, UnityEngine.Object> getMaterial)
        {
            if (!shader || getMaterial == null) throw new ArgumentNullException();
            if (!UsesOriginalSpiNativeGlobals || StoredMaterialOwners == null || !StoredMaterialOwners.Contains(pathId))
                throw new InvalidDataException("Original-SPI native group has no exact stored Material owner.");
            var material = getMaterial(pathId) as Material;
            if (!material || material.shader != shader) throw new InvalidDataException("Original-SPI native group owner resolves to another Material or Shader.");
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            copy.nativeMaterialOwners = new Dictionary<Material, long> { [material] = pathId };
            copy.originalSpiNativeMaterialOwner = new PreviewStoredNativeMaterialOwner(material, shader, getMaterial,
                new PreviewStoredNativeMaterialFields(pathId, Buffers.Single(buffer => buffer.Name == "$Globals").Fields.Select(field => field.Name)));
            return copy;
        }
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        /// <summary>True when this separate genuine-SPI native group needs its exact stored/native Material owner.</summary>
        public bool RequiresOriginalSpiNativeMaterialOwner => nativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.OriginalSpiGlobals;

        /// <summary>Resolves native original-SPI group retention through the exact source-prefab Material association.</summary>
        /// <param name="source">Borrowed Material whose Shader is independently associated with this report.</param>
        /// <param name="storedOwnerPathId">Local Material PathID in the report member, established by prefab traversal.</param>
        /// <param name="getStoredMaterial">Owning getter retained, with its content and Material, through registration release.</param>
        /// <param name="colorCopy">Optional existing checked tint witness; its Material must be source.</param>
        /// <returns>A selector-guarded pass set retaining the entire native group without encoding fields.</returns>
        /// <exception cref="ArgumentNullException">The getter is absent.</exception>
        /// <exception cref="InvalidDataException">An owner or tint witness does not match the exact source.</exception>
        /// <exception cref="NotSupportedException">This family lacks the separate original-SPI native group certificate.</exception>
        /// <remarks>Call on Unity's creating main thread. Keep the owner, source and optional witness alive and unchanged until release.
        /// The method supplies no global producer, values or resources. Existing controlled static rendering and property-block guards remain required.</remarks>
        public PreviewMaterialPassSet ResolveOriginalSpiNativeGlobals(Material source, long storedOwnerPathId,
            Func<long, UnityEngine.Object> getStoredMaterial, PreviewMaterialColorCopy colorCopy = null)
        {
            if (!RequiresOriginalSpiNativeMaterialOwner) throw new NotSupportedException("This family does not retain an original-SPI native group.");
            if (getStoredMaterial == null) throw new ArgumentNullException(nameof(getStoredMaterial));
            if (colorCopy != null && colorCopy.Material != source) throw new InvalidDataException("Original-SPI tint witness belongs to another source Material.");
            colorCopy?.Validate();
            return Resolve(source, getStoredMaterial, colorCopy, storedOwnerPathId);
        }
    }

    internal sealed partial class PreviewMonoBindings
    {
        private readonly List<float> originalSpiArrayFloats = new List<float>(), originalSpiCopyFloats = new List<float>();
        private readonly List<Vector4> originalSpiArrayVectors = new List<Vector4>(), originalSpiCopyVectors = new List<Vector4>();

        private void ValidateOriginalSpiNativeGlobals()
        {
            if (!contract.UsesOriginalSpiNativeGlobals || !diagnosticInputs || !PreviewMonoShaderContract.OriginalSpiNativeGlobalsLayout(contract)
                || nativeParticleDraw || nativeSkinnedDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw || nativeRendererCaptureDraw
                || nativeStaticRendererDraw || nativeSpriteInputs != null || nativeLineInputs != null || nativeTrailInputs != null
                || !source || source.shader != shader || contract.MaterialPassSelection == null || contract.MaterialPassSelection.Source != source
                || !contract.MaterialPassSelection.RetainsSourceInstancingCapability || !contract.NativeMaterialOwner(source).HasValue
                || contract.RetainedNativePropertyTypes == null || NativeProperties.DistinctPropertyCount != contract.RetainedNativePropertyTypes.Count)
                throw new NotSupportedException("Original-SPI native groups require their exact owner-resolved controlled static Material and unchanged source group.");
            contract.MaterialPassSelection.Validate(source); contract.NativeMaterialColorCopy?.Validate();
            foreach (var property in contract.RetainedNativePropertyTypes)
                if ((int)shader.GetPropertyType(PropertyIndex(property.Key)) != property.Value)
                    throw new NotSupportedException("Original-SPI native Material property declaration changed: " + property.Key + ".");
            var original = contract.NativeMaterialColorCopy?.Original;
            if (!source.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle))
                || Copy && !Copy.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle))
                || original && !original.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle)))
                throw new NotSupportedException("An explicit constant-buffer override cannot replace the retained original-SPI native group.");
            if (original && original != source) ValidateOriginalSpiArrayCopy(original, source);
            if (!Copy) return;
            if (Copy.shader != shader) throw new NotSupportedException("The original-SPI native group copy changed Shader identity.");
            ValidateOriginalSpiArrayCopy(source, Copy);
            foreach (var property in contract.RetainedNativePropertyTypes)
            {
                bool same;
                switch ((ShaderPropertyType)property.Value)
                {
                    case ShaderPropertyType.Texture:
                        same = source.GetTexture(property.Key) == Copy.GetTexture(property.Key)
                            && SameWords(source.GetTextureScale(property.Key), Copy.GetTextureScale(property.Key))
                            && SameWords(source.GetTextureOffset(property.Key), Copy.GetTextureOffset(property.Key)); break;
                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range:
                        same = new Int32Word { Word = source.GetFloat(property.Key) }.Integer == new Int32Word { Word = Copy.GetFloat(property.Key) }.Integer; break;
                    case ShaderPropertyType.Color: same = SameWords(source.GetColor(property.Key), Copy.GetColor(property.Key)); break;
                    case ShaderPropertyType.Vector: same = SameWords(source.GetVector(property.Key), Copy.GetVector(property.Key)); break;
                    default: throw new NotSupportedException("Unsupported original-SPI native Material property type.");
                }
                if (!same) throw new NotSupportedException("The original-SPI native copy changed an authored property: " + property.Key + ".");
            }
        }

        private void ValidateOriginalSpiArrayCopy(Material original, Material copy)
        {
            foreach (var field in contract.Buffers.Single(buffer => buffer.Name == "$Globals").Fields.Where(field => field.ArraySize > 0))
            {
                int id = Shader.PropertyToID(field.Name); bool same;
                if (field.Components == 1)
                {
                    originalSpiArrayFloats.Clear(); originalSpiCopyFloats.Clear();
                    original.GetFloatArray(id, originalSpiArrayFloats); copy.GetFloatArray(id, originalSpiCopyFloats);
                    same = originalSpiArrayFloats.Count == originalSpiCopyFloats.Count;
                    for (int index = 0; same && index < originalSpiArrayFloats.Count; index++)
                        same = new Int32Word { Word = originalSpiArrayFloats[index] }.Integer == new Int32Word { Word = originalSpiCopyFloats[index] }.Integer;
                }
                else
                {
                    originalSpiArrayVectors.Clear(); originalSpiCopyVectors.Clear();
                    original.GetVectorArray(id, originalSpiArrayVectors); copy.GetVectorArray(id, originalSpiCopyVectors);
                    same = originalSpiArrayVectors.Count == originalSpiCopyVectors.Count
                        && originalSpiArrayVectors.Zip(originalSpiCopyVectors, SameWords).All(value => value);
                }
                if (!same) throw new NotSupportedException("The original-SPI native copy changed Material array storage: " + field.Name + ".");
            }
        }
    }
}
