using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal IReadOnlyDictionary<string, int> RetainedNativePropertyTypes;
        private static readonly string[] StarNestGlobalsFields =
        {
            "_UVOffset:64:1:0:0:0", "_StarNestMainColor:80:4:0:0:0", "_HueShift:96:1:0:0:0", "_PostSat:100:1:0:0:0",
            "_Volsteps:104:1:0:0:1", "_Iterations:108:1:0:0:1", "_Scroll:112:4:0:0:0", "_Center:128:4:0:0:0",
            "_Rotation:160:4:0:0:0", "_Formuparam:176:1:0:0:0", "_StepSize:180:1:0:0:0", "_Zoom:184:1:0:0:0",
            "_Tile:188:1:0:0:0", "_Brightness:192:1:0:0:0", "_Darkmatter:196:1:0:0:0", "_DarkmatterContrastMultiplier:200:1:0:0:0",
            "_Distfading:204:1:0:0:0", "_Saturation:208:1:0:0:0", "_BSGlow:212:1:0:0:0"
        };
        private static readonly IReadOnlyDictionary<string, int> StarNest240PropertyTypes = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["_MainTex"] = 4, ["_UVOffset"] = 3, ["_StarNestMainColor"] = 0, ["_HueShift"] = 3,
            ["_Volsteps"] = 3, ["_Iterations"] = 3, ["_Scroll"] = 1, ["_Center"] = 1, ["_Rotation"] = 1,
            ["_Formuparam"] = 3, ["_StepSize"] = 3, ["_Zoom"] = 3, ["_Tile"] = 3, ["_Brightness"] = 3,
            ["_Darkmatter"] = 3, ["_DarkmatterContrastMultiplier"] = 3, ["_Distfading"] = 3, ["_Saturation"] = 3,
            ["_BSGlow"] = 3, ["_PostSaturation"] = 3, ["_CLAMPOUT"] = 2, ["_3DRotation"] = 2,
            ["_Mode"] = 2, ["_SrcBlend"] = 2, ["_DstBlend"] = 2, ["_ZWrite"] = 2
        };
        private sealed class NativeStarNestProfile
        {
            internal readonly NativeMaterialGroup Group;
            internal readonly int Bytes, OriginalPrograms;
            internal readonly string[] PassModes;
            internal readonly IReadOnlyDictionary<string, int> PropertyTypes;
            internal bool HasTextureTransform => Group == NativeMaterialGroup.StarNest240;
            internal NativeStarNestProfile(NativeMaterialGroup group, int bytes, int originalPrograms, string[] modes)
            {
                Group = group; Bytes = bytes; OriginalPrograms = originalPrograms; PassModes = modes;
                PropertyTypes = StarNest240PropertyTypes.Where(property => HasTextureTransform || property.Key != "_MainTex")
                    .ToDictionary(property => property.Key, property => property.Value, StringComparer.Ordinal);
            }
        }
        private static readonly NativeStarNestProfile[] NativeStarNestProfiles =
        {
            new NativeStarNestProfile(NativeMaterialGroup.StarNest240, 240, 304,
                new[] { "ForwardBase", "ForwardAdd", "PrepassBase", "PrepassFinal", "Deferred", "Meta" }),
            new NativeStarNestProfile(NativeMaterialGroup.StarNest224, 224, 320,
                new[] { "ForwardBase", "ForwardAdd", "PrepassBase", "PrepassFinal", "Deferred" })
        };
        private static string StarNestFieldKey(RuntimeBufferParameter field) => field.Semantic + ":" + field.ByteOffset + ":"
            + field.ComponentCount + ":" + field.MatrixRows + ":" + field.ArrayCount + ":" + (int)field.NumericType;
        private static string StarNestFieldKey(Field field) => field.Name + ":" + field.Offset + ":" + field.Components
            + ":" + field.Rows + ":" + field.ArraySize + ":" + field.Type;

        /// <summary>Checks the complete measured report layout for the explicit native StarNest224/240 material diagnostics.</summary>
        /// <param name="report">Exact converted report, or null.</param>
        /// <returns>True only for the complete typed ForwardBase report. Serialized ownership and native delivery remain unverified.</returns>
        public static bool HasNativeStarNestMaterialProfile(ShaderConversionReport report)
            => FindNativeStarNestProfile(report) != null;

        private static NativeStarNestProfile FindNativeStarNestProfile(ShaderConversionReport report)
        {
            if (report == null || report.OutputProgramCount != report.OriginalProgramCount * 2
                || report.StageConversions.Count != report.OriginalProgramCount) return null;
            var groups = report.RuntimeRequirements.Where(requirement => requirement.Kind == "NativeGlobalBuffer"
                && requirement.SubShaderIndex == 0 && requirement.PassIndex == 0).Select(requirement => requirement.NativeBuffer).ToArray();
            if (groups.Length != 1 || groups[0] == null || groups[0].SourceBufferName != "$Globals") return null;
            var profile = NativeStarNestProfiles.SingleOrDefault(candidate => candidate.Bytes == groups[0].ByteSize
                && candidate.OriginalPrograms == report.OriginalProgramCount);
            if (profile == null) return null;
            var members = groups[0].Members;
            return members.Count == StarNestGlobalsFields.Length
                && new HashSet<string>(members.Select(member => StarNestFieldKey(member.Parameter)), StringComparer.Ordinal).SetEquals(StarNestGlobalsFields)
                && members.All(member => member.IsMaterialProperty == (member.Parameter.Semantic != "_PostSat")) ? profile : null;
        }

        internal static IReadOnlyDictionary<string, int> NativeStarNestPropertyTypes(PreviewMonoShaderContract contract)
        {
            var profile = FindNativeStarNestProfile(contract.Report);
            Require(profile != null && profile.Group == contract.NativeMaterialGlobals, "Native StarNest material-group identity differs from its exact report profile.");
            Require(contract.RetainedNativePropertyTypes != null, "Native StarNest requires its exact serialized property snapshot.");
            return contract.RetainedNativePropertyTypes;
        }

        /// <summary>Reads one measured single ForwardBase StarNest224/240 profile, leaving its complete native material group to Unity.</summary>
        /// <param name="convertedArtifactBytes">Bounded converted artifact containing the exact report member and its stored local Materials.</param>
        /// <param name="report">Its complete converted report with exact member and Shader PathID.</param>
        /// <returns>An explicit single-pass Material family; Resolve retains current native selectors and requires FPFC diagnostic registration.</returns>
        /// <remarks>Default Read is unchanged. Int32 words, _PostSat, padding, native providers and GPU delivery remain unqualified.
        /// This reader supplies no Range-to-integer conversion or replacement native buffer. Other authored passes remain preserved and unscheduled.</remarks>
        /// <exception cref="System.IO.InvalidDataException">Exact metadata, typed layouts, selectors, pass topology or stored-owner proof disagrees.</exception>
        /// <exception cref="NotSupportedException">The artifact/report is outside the measured diagnostic profile.</exception>
        public static PreviewMaterialPassFamily ReadNativeStarNestMaterialFamily(byte[] convertedArtifactBytes, ShaderConversionReport report)
            => ReadNativeStarNestMaterialFamily(convertedArtifactBytes, report, null);

        internal static PreviewMaterialPassFamily ReadNativeStarNestMaterialFamily(byte[] convertedArtifactBytes,
            ShaderConversionReport report, PreviewMaterialArtifactSnapshot snapshot)
        {
            if (convertedArtifactBytes == null || report == null) throw new ArgumentNullException();
            var profile = FindNativeStarNestProfile(report);
            Require(profile != null, "Unqualified native StarNest material report layout.");
            return WithMaterialTree(convertedArtifactBytes, report, (tree, assets, manager) =>
            {
                bool legacy = UsesLegacyKeywordSchema(tree);
                var parsed = Get(tree, "m_ParsedForm"); var subs = Items(parsed, "m_SubShaders");
                Require(subs.Count == 1, "Native StarNest requires its complete primary subshader ownership.");
                var passes = Items(subs[0], "m_Passes");
                var modes = profile.PassModes;
                Require(passes.Count == modes.Length, "Native StarNest authored pass topology differs.");
                for (int index = 0; index < passes.Count; index++)
                {
                    var tags = Items(Get(Get(passes[index], "m_State"), "m_Tags"), "tags").Where(tag => Get(tag,"first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(tag => Get(tag,"second").AsString).ToArray();
                    Require(Number(passes[index], "m_Type") == 0 && tags.Length == 1 && tags[0].Equals(modes[index], StringComparison.OrdinalIgnoreCase), "Native StarNest authored pass ownership differs.");
                }
                var properties = Items(Get(parsed,"m_PropInfo"),"m_Props").ToDictionary(property => Get(property,"m_Name").AsString, property => Number(property,"m_Type"),StringComparer.Ordinal);
                Require(!properties.ContainsKey("_PostSat") && profile.PropertyTypes.All(property => properties.TryGetValue(property.Key,out var type) && type == property.Value), "Native StarNest authored property types differ.");
                var pass = passes[0]; var names = Items(pass,"m_NameIndices").ToDictionary(name => (long)Number(name,"second"),name => Get(name,"first").AsString);
                Require(Number(pass,"m_ProgramMask") == 6 && !Get(pass,"m_HasProceduralInstancingVariant").AsBool
                    && new[] { "progGeometry","progHull","progDomain" }.All(stage => Items(Get(pass,stage),"m_SubPrograms").Count == 0), "Native StarNest has unqualified stages or instancing.");
                var keywordSets = new List<HashSet<string>>();
                foreach (string stage in new[] { "progVertex","progFragment" })
                {
                    var records = Items(Get(pass,stage),"m_SubPrograms"); int sourceCount = stage == "progVertex" ? 64 : 32;
                    Require(records.Count == sourceCount * 2 && records.Count(record => Keywords(record,names,legacy).Contains(SupportContract.Keyword)) == sourceCount, "Native StarNest complete stage cohort differs.");
                    keywordSets.AddRange(records.Where(record => Keywords(record,names,legacy).Contains(SupportContract.Keyword) && Keywords(record,names,legacy).Contains("STEREO_INSTANCING_ON"))
                        .Select(record => new HashSet<string>(Keywords(record,names,legacy),StringComparer.Ordinal)));
                }
                var featureCohorts = ReadMaterialFeatureCohorts(pass, legacy);
                var features = featureCohorts.Features;
                Require(new HashSet<string>(features, StringComparer.Ordinal).SetEquals(new[] { "CLAMPOUT", "Enable3DRotation", "LIGHTPROBE_SH", "SHADOWS_SCREEN", "VERTEXLIGHT_ON" }), "Native StarNest feature selectors differ.");
                var common = new HashSet<string>(keywordSets[0], StringComparer.Ordinal);
                foreach (var keys in keywordSets) common.IntersectWith(keys);
                Require(common.SetEquals(new[] { "DIRECTIONAL", SupportContract.Keyword, "STEREO_INSTANCING_ON" }), "Native StarNest common selectors differ.");
                var unexposed = new HashSet<string>(StringComparer.Ordinal);
                var compiledInputs = new HashSet<string>(StringComparer.Ordinal);
                var cohorts = featureCohorts.States;
                Require(cohorts.Length == 32, "Native StarNest feature cohort is incomplete.");
                foreach (var states in cohorts)
                {
                    var contract = ReadTree(tree,report,legacy,0,states);
                    Require(IsNativeStarNestMaterialGlobals(contract), "Native StarNest compiled buffer layout differs from its report.");
                    foreach (var name in contract.Buffers.SelectMany(buffer => buffer.Fields).Select(field => field.Name).Concat(contract.Textures.Select(texture => texture.Name)))
                    {
                        compiledInputs.Add(name);
                        if (!properties.ContainsKey(name)) unexposed.Add(name);
                    }
                }
                foreach (var property in properties.Where(property => !profile.PropertyTypes.ContainsKey(property.Key)))
                {
                    Require(property.Value >= 0 && property.Value <= 4, "Additional native StarNest property has an unsupported type: " + property.Key);
                    var inputs = property.Value == 4 ? new[] { property.Key, property.Key + "_ST", property.Key + "_TexelSize", property.Key + "_HDR" } : new[] { property.Key };
                    Require(inputs.All(input => !compiledInputs.Contains(input)), "Additional native StarNest property is consumed by the selected viewer: " + property.Key);
                }
                var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => manager.GetBaseField(assets,info))
                    .Where(material => Number(Get(material,"m_Shader"),"m_FileID") == 0 && Get(Get(material,"m_Shader"),"m_PathID").AsLong == report.ShaderPathId).ToArray();
                Require(owners.Length != 0 && Items(tree,"m_NonModifiableTextures").Count == 0, "Native StarNest requires exact stored local owners without nonmodifiable texture overrides.");
                foreach (var owner in owners)
                {
                    var saved = Get(owner,"m_SavedProperties");
                    foreach (var bank in new[] { "m_Floats","m_Colors","m_TexEnvs","m_Ints" }.Where(name => saved.Children.Any(child => child.FieldName == name)))
                        foreach (var entry in Items(saved,bank)) Require(!unexposed.Contains(Get(entry,"first").AsString), "Native StarNest unexposed input has a saved Material value: "+Get(entry,"first").AsString);
                    foreach (var control in new[] { "_Volsteps","_Iterations" })
                        Require(Items(saved,"m_Floats").Count(entry => Get(entry,"first").AsString == control) == 1
                            && !new[] { "m_Colors","m_TexEnvs","m_Ints" }.Where(name => saved.Children.Any(child => child.FieldName == name)).Any(bank => Items(saved,bank).Any(entry => Get(entry,"first").AsString == control)), "Native StarNest original Range control storage differs: "+control);
                }
                return new PreviewMaterialPassFamily(convertedArtifactBytes,report,new[] { 0 },features,unexposed.ToArray(),nativeMaterialGlobals:profile.Group, nativePropertyTypes:properties, snapshot: snapshot);
            });
        }

        internal static bool IsNativeStarNestMaterialGlobals(PreviewMonoShaderContract contract)
        {
            if (contract == null || contract.PassIndex != 0 || !contract.LightMode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                || !contract.HasNonInstancedViewer) return false;
            var profile = FindNativeStarNestProfile(contract.Report);
            if (profile == null || contract.PrimaryPassCount != profile.PassModes.Length) return false;
            var groups = contract.Buffers.Where(buffer => buffer.Name == "$Globals").ToArray();
            var expected = profile.HasTextureTransform ? StarNestGlobalsFields.Concat(new[] { "_MainTex_ST:224:4:0:0:0" }) : StarNestGlobalsFields;
            return groups.Length == 1 && groups[0].Bytes == profile.Bytes && !groups[0].DeferredOriginalInstancing
                && groups[0].Fields.Length == StarNestGlobalsFields.Length + (profile.HasTextureTransform ? 1 : 0)
                && groups[0].Fields.All(field => field.Count == 1)
                && new HashSet<string>(groups[0].Fields.Select(StarNestFieldKey), StringComparer.Ordinal).SetEquals(expected);
        }
    }
}
