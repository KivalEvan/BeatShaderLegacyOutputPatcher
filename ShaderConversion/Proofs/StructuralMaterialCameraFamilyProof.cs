using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Classification of an original pass left outside a private camera projection.</summary>
    public enum CameraAuxiliaryPassKind
    {
        /// <summary>ForwardAdd pass for additional lighting draws.</summary>
        AdditionalLights,
        /// <summary>Alternative pass for a deferred render path.</summary>
        DeferredAlternative,
        /// <summary>ShadowCaster pass or retained reference to a shadow caster.</summary>
        ShadowCasting,
        /// <summary>Color pass whose authored operation was proved inert for the selected projection.</summary>
        InertColor,
        /// <summary>Decorative outline pass omitted by the selected projection.</summary>
        DecorativeOutline
    }

    /// <summary>An original auxiliary role omitted only by the explicit forward camera projection.</summary>
    public sealed class CameraAuxiliaryPassOmission
    {
        internal CameraAuxiliaryPassOmission(ShaderConversionReport report, string sourceHash, int pass, string lightMode, string roleHash, CameraAuxiliaryPassKind kind,
            string lightModeTagName = "LightMode")
        { Report = report; SourceShaderSha256 = sourceHash; SourcePassIndex = pass; LightMode = lightMode; SourceRoleSha256 = roleHash; Kind = kind; LightModeTagName = lightModeTagName; }
        internal ShaderConversionReport Report { get; }
        internal string LightModeTagName { get; }
        /// <summary>Name of the serialized bundle member that owns the original Shader.</summary>
        public string SerializedFile => Report.SerializedFile;
        /// <summary>Original Shader object path ID within the recorded serialized member.</summary>
        public long ShaderPathId => Report.ShaderPathId;
        /// <summary>SHA-256 identifying the complete converted Shader from which the pass is omitted.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>Zero-based pass index in the source subshader, before projection.</summary>
        public int SourcePassIndex { get; }
        /// <summary>Original LightMode value of the omitted pass.</summary>
        public string LightMode { get; }
        /// <summary>SHA-256 of the complete serialized source pass record.</summary>
        public string SourceRoleSha256 { get; }
        /// <summary>Qualification for omitting the pass from the private camera Shader.</summary>
        public CameraAuxiliaryPassKind Kind { get; }
    }

    /// <summary>Complete ordered ForwardBase projection; original roles and requirements remain unfulfilled.</summary>
    public sealed class StructuralMaterialCameraFamilyProof
    {
        internal const int MaximumPrimaryPassCount = 8;
        private readonly AssetTypeValueField projected;
        private StructuralMaterialCameraFamilyProof(StructuralMaterialCameraRoleProof[] roles,
            AssetTypeValueField projected, CameraAuxiliaryPassOmission[] omitted)
        {
            Roles = System.Array.AsReadOnly(roles); this.projected = projected;
            SourcePassIndices = System.Array.AsReadOnly(roles.Select(role => role.SourcePassIndex).ToArray());
            OmittedPasses = System.Array.AsReadOnly(omitted);
            PrivateShaderSha256 = Hash(projected.WriteToByteArray(false));
            var plans = roles.SelectMany(role => role.SelectedBufferPlans).GroupBy(plan => plan.BindingName, StringComparer.Ordinal).ToArray();
            foreach (var group in plans)
                Require(group.All(plan => SamePlan(group.First(), plan)), "Ordered camera passes disagree on a shared input alias");
            SelectedBufferPlans = System.Array.AsReadOnly(plans.Select(group => group.First()).OrderBy(plan => plan.BindingName, StringComparer.Ordinal).ToArray());
        }
        /// <summary>Authenticated camera pass proofs in original source pass order.</summary>
        public IReadOnlyList<StructuralMaterialCameraRoleProof> Roles { get; }
        /// <summary>Zero-based source pass indices in the same order as the retained roles.</summary>
        public IReadOnlyList<int> SourcePassIndices { get; }
        /// <summary>Recorded auxiliary omissions from the private camera family, in source pass order.</summary>
        public IReadOnlyList<CameraAuxiliaryPassOmission> OmittedPasses { get; }
        /// <summary>Compatible union of selected buffer plans. Bindings are unique and sorted ordinally by name.</summary>
        public IReadOnlyList<RuntimeBufferPlan> SelectedBufferPlans { get; }
        /// <summary>Original conversion report shared by all retained passes.</summary>
        public ShaderConversionReport Report => Roles[0].Report;
        /// <summary>SHA-256 of the complete converted Shader used to authenticate the family.</summary>
        public string SourceShaderSha256 => Roles[0].SourceShaderSha256;
        /// <summary>SHA-256 of the complete private Shader containing the ordered camera family.</summary>
        public string PrivateShaderSha256 { get; }
        /// <summary>Always false. The consuming adapter still owns runtime input and draw qualification.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Returns an independent mutable copy of the private Shader with its ordered camera passes.</summary>
        public AssetTypeValueField CopyPrivateTree() => projected.Clone();

        /// <summary>Replays a converted Shader and projects its complete ordered ForwardBase family of one through eight passes.</summary>
        /// <param name="converted">Complete converted Shader tree, including passes outside the projection.</param>
        /// <param name="report">Structural conversion report for the supplied tree.</param>
        /// <param name="version">Unity version stored with the source Shader.</param>
        /// <exception cref="ArgumentNullException">A required source, report or version is null.</exception>
        public static StructuralMaterialCameraFamilyProof Create(AssetTypeValueField converted, ShaderConversionReport report, string version)
        {
            if (converted == null || report == null || version == null) throw new ArgumentNullException();
            var subs = Items(Field(converted, "m_ParsedForm"), "m_SubShaders");
            Require(subs.Count == 1, "Ordered camera projection requires one complete source SubShader");
            var passes = Items(subs[0], "m_Passes");
            string Mode(AssetTypeValueField pass)
            {
                var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                    .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                    .Select(tag => Text(tag, "second")).ToArray();
                Require(modes.Length == 1, "Ordered camera source has an absent or ambiguous LightMode");
                return modes[0];
            }
            var modes = passes.Select(Mode).ToArray();
            int[] primary = Enumerable.Range(0, passes.Count).Where(index => modes[index].Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)).ToArray();
            Require(primary.Length >= 1 && primary.Length <= MaximumPrimaryPassCount, "Ordered camera source has no complete bounded primary family");
            var roles = primary.Length == 1
                ? new[] { StructuralMaterialCameraRoleProof.Create(converted, report, version, primary[0]) }
                : StructuralMaterialCameraRoleProof.CreateCompleteFamily(converted, report, version, primary);
            // The factory replayed the source. Check the exact copies used to assemble the family.
            var privateTrees = roles.Select(role =>
            {
                var copy = role.CopyPrivateTree();
                role.ValidatePrivateTreeIdentity(copy);
                return copy;
            }).ToArray();
            var tree = privateTrees[0];
            var form = Field(tree, "m_ParsedForm"); var target = Items(form, "m_SubShaders").Single();
            ReplaceArray(Array(Field(target, "m_Passes")), privateTrees.Select(privateTree =>
                Items(Items(Field(privateTree, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes").Single()).ToList());
            if (roles.Length > 1)
            {
                string name = "Hidden/ShaderConversion/MaterialCameraFamily/" + roles[0].SourceShaderSha256;
                Field(tree, "m_Name").AsString = Field(form, "m_Name").AsString = name;
            }
            var omitted = new List<CameraAuxiliaryPassOmission>();
            if (roles.Length > 1 || roles[0].AuthoredPrimarySelection != null)
                foreach (int pass in Enumerable.Range(0, passes.Count).Except(primary))
                {
                    CameraAuxiliaryPassKind kind;
                    switch (modes[pass].ToUpperInvariant())
                    {
                        case "FORWARDADD": kind = CameraAuxiliaryPassKind.AdditionalLights; break;
                        case "DEFERRED": kind = CameraAuxiliaryPassKind.DeferredAlternative; break;
                        case "SHADOWCASTER": kind = CameraAuxiliaryPassKind.ShadowCasting; break;
                        // The baking pass never contributes a camera draw. Keep the scalar
                        // proof's existing exclusions for other non-camera roles.
                        default:
                            if (roles.Length == 1) continue;
                            throw new NotSupportedException("Ordered camera projection has no optional-omission policy for " + modes[pass] + ".");
                    }
                    omitted.Add(new CameraAuxiliaryPassOmission(report, roles[0].SourceShaderSha256, pass, modes[pass], roles[0].SourceRoleSha256[pass], kind, roles[0].SourceLightModeTagNames[pass]));
                }
            foreach (var role in roles)
                Require(role.SourceShaderSha256 == roles[0].SourceShaderSha256 && ReferenceEquals(role.Report, report)
                    && role.SourceRoleSha256.SequenceEqual(roles[0].SourceRoleSha256), "Ordered camera passes lost their common whole-source identity");
            return new StructuralMaterialCameraFamilyProof(roles, tree, omitted.ToArray());
        }

        private static bool SamePlan(RuntimeBufferPlan first, RuntimeBufferPlan second)
            => first.SourceBufferName == second.SourceBufferName && first.BindingName == second.BindingName
                && first.ByteSize == second.ByteSize && first.Lifetime == second.Lifetime && first.EyeStrideBytes == second.EyeStrideBytes
                && first.Parameters.Count == second.Parameters.Count && first.Parameters.Zip(second.Parameters, (a, b) =>
                    a.Semantic == b.Semantic && a.ByteOffset == b.ByteOffset && a.ComponentCount == b.ComponentCount
                    && a.MatrixRows == b.MatrixRows && a.ArrayCount == b.ArrayCount && a.NumericType == b.NumericType).All(same => same);
        private static void Require(bool condition, string message)
        { if (!condition) throw new NotSupportedException(message); }
        private static string Hash(byte[] bytes)
        { using (var hash = SHA256.Create()) return string.Concat(hash.ComputeHash(bytes).Select(value => value.ToString("x2", System.Globalization.CultureInfo.InvariantCulture))); }
    }
}
