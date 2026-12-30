using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Whole-source ownership is independent of native aliases used by normal structural routes.
    internal sealed class OriginalInstanceSourceProfile
    {
        internal OriginalInstanceStagePlan Plan;
        internal bool SignatureOnlyInput;
        internal List<OriginalInstanceSourceArray> Arrays = new List<OriginalInstanceSourceArray>();

        internal static OriginalInstanceSourceProfile ReadMetadataOrMeasured(AssetTypeValueField record, int stage, bool stereo,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, byte[] program)
        {
            bool instanced = Items(record, record["m_KeywordIndices"].IsDummy ? "m_GlobalKeywordIndices" : "m_KeywordIndices")
                .Select(keyword => name(Number(keyword))).Contains("INSTANCING_ON");
            if (instanced && Items(record, "m_ConstantBuffers").Any(group => name(Number(group, "m_NameIndex")) == "UnityDrawCallInfo"))
            {
                try { return ReadMetadata(record, stage, stereo, name, properties, program); }
                catch (UnsupportedShaderException) { } // Existing fixed/loop and measured families retain their established qualification.
            }
            else if (instanced && Items(record, "m_ConstantBuffers").Any(group => name(Number(group, "m_NameIndex")).StartsWith("UnityInstancing_", StringComparison.Ordinal)))
            {
                try { return ReadMetadataCore(record, stage, stereo, name, properties, program, true); }
                catch (UnsupportedShaderException) { } // Existing measured profiles retain their separate qualification.
            }
            return Read(record, stage, stereo, name, properties, program);
        }

        private static OriginalInstanceSourceProfile ReadMetadata(AssetTypeValueField record, int stage, bool stereo,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, byte[] program)
            => ReadMetadataCore(record, stage, stereo, name, properties, program, false);

        internal static OriginalInstanceSourceProfile ReadCapturedMesh(AssetTypeValueField record, int stage,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, byte[] program)
        {
            if (stage == 0 && !Items(record, "m_ConstantBuffers").Any(g => name(Number(g, "m_NameIndex")) == "UnityDrawCallInfo"))
            {
                var fragment = Read(record, stage, false, name, properties, program);
                Require(fragment.Plan == null && fragment.Arrays.Count == 0, "Unqualified capture instance carrier");
                return null;
            }
            return ReadMetadataLayout(record, stage, false, name, properties, program, false, capture: true);
        }

        private static OriginalInstanceSourceProfile ReadMetadataCore(AssetTypeValueField record, int stage, bool stereo,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, byte[] program, bool staticIndices)
            => ReadMetadataLayout(record, stage, stereo, name, properties, program, staticIndices, capture: false);

        private static OriginalInstanceSourceProfile ReadMetadataLayout(AssetTypeValueField record, int stage, bool stereo,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, byte[] program, bool staticIndices, bool capture)
        {
            var groups = Items(record, "m_ConstantBuffers");
            RequireValid(groups.Select(group => name(Number(group, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == groups.Count,
                "Duplicate original instance group");
            var info = groups.SingleOrDefault(group => name(Number(group, "m_NameIndex")) == "UnityDrawCallInfo");
            Require(staticIndices ? (stage == 0 || stage == 1) && info == null : info != null,
                "Original array metadata base ownership differs from its access form");
            if (!staticIndices)
            {
                var baseFields = Items(info, "m_VectorParams");
                Require(Number(info, "m_Size") == 16 && baseFields.Count == 1 && Items(info, "m_MatrixParams").Count == 0
                    && Items(info, "m_StructParams").Count == 0, "Original metadata instance base requires its complete 16-byte group");
                var baseField = baseFields[0];
                Require(name(Number(baseField, "m_NameIndex")) == "unity_BaseInstanceID" && Number(baseField, "m_Index") == 0
                    && Number(baseField, "m_Type") == 1 && Number(baseField, "m_ArraySize") == 0 && Number(baseField, "m_Dim") == 1
                    && !properties.ContainsKey("unity_BaseInstanceID"), "Original metadata instance base must remain native scalar Int32");
            }
            int Slot(AssetTypeValueField group)
            {
                var slots = Items(record, "m_ConstantBufferBindings").Where(binding => Number(binding, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(slots.Length == 1 && Number(slots[0], "m_Index") >= 0 && Number(slots[0], "m_Index") < 15,
                    "Invalid original metadata instance register");
                return checked((int)Number(slots[0], "m_Index"));
            }
            var metadata = new List<OriginalInstanceArrayMetadata>();
            var owners = new List<Tuple<string, string, IReadOnlyList<RuntimeBufferParameter>>>();
            foreach (var group in groups.Where(group => name(Number(group, "m_NameIndex")).StartsWith("UnityInstancing_", StringComparison.Ordinal)))
            {
                UnityConstantBufferStructures.Validate(group, name);
                var structures = Items(group, "m_StructParams");
                Require(structures.Count == 1 && Items(group, "m_VectorParams").Count == 0 && Items(group, "m_MatrixParams").Count == 0,
                    "Original metadata array requires one whole original structure");
                var structure = structures[0]; string semantic = name(Number(group, "m_NameIndex"));
                string structureName = semantic == "UnityInstancing_PerDraw0" ? "unity_Builtins0Array"
                    : semantic == "UnityInstancing_PerDraw2" ? "unity_Builtins2Array" : semantic.Substring("UnityInstancing_".Length) + "Array";
                long stride = Number(structure, "m_StructSize");
                Require(name(Number(structure, "m_NameIndex")) == structureName && Number(structure, "m_Index") == 0
                    && Number(structure, "m_ArraySize") == 2 && Number(group, "m_Size") == stride * 2,
                    "Original metadata array structure ownership, count or extent differs");
                var vectors = Items(structure, "m_VectorMembers"); var matrices = Items(structure, "m_MatrixMembers");
                var members = new List<RuntimeBufferParameter>(); var fields = new List<OriginalInstanceArrayField>();
                foreach (var field in vectors.Concat(matrices))
                {
                    bool matrix = field.Children.Any(child => child.FieldName == "m_RowCount");
                    string member = name(Number(field, "m_NameIndex")); int offset = checked((int)Number(field, "m_Index"));
                    int width = checked((int)Number(field, matrix ? "m_RowCount" : "m_Dim"));
                    Require(Number(field, "m_Type") == 0 && Number(field, "m_ArraySize") == 0,
                        "Original metadata arrays require flat Float32 members");
                    if (semantic == "UnityInstancing_PerDraw0")
                    {
                        if (matrix) Require((member == "unity_ObjectToWorldArray" && offset == 0 || member == "unity_WorldToObjectArray" && offset == 64)
                            && width == 4 && !properties.ContainsKey(member), "Unqualified original native object-matrix member");
                        else Require(offset == 128 && (member == "unity_LODFadeArray" && width == 2
                            || member == "unity_RenderingLayerArray" && width == 1) && !properties.ContainsKey(member),
                            "Unqualified original native object-array vector member");
                    }
                    else if (semantic == "UnityInstancing_PerDraw2")
                    {
                        string[] sh = { "unity_SHArArray", "unity_SHAgArray", "unity_SHAbArray", "unity_SHBrArray", "unity_SHBgArray", "unity_SHBbArray", "unity_SHCArray" };
                        int index = System.Array.IndexOf(sh, member);
                        Require(!matrix && index >= 0 && offset == index * 16 && width == 4 && !properties.ContainsKey(member),
                            "Unqualified original native SH member");
                    }
                    else
                    {
                        bool authored = properties.TryGetValue(member, out var property)
                            && ((Number(property, "m_Type") == 2 || Number(property, "m_Type") == 3) && width == 1
                                || (Number(property, "m_Type") == 0 || Number(property, "m_Type") == 1) && width >= 1 && width <= 4);
                        bool transform = member.EndsWith("_ST", StringComparison.Ordinal) && !properties.ContainsKey(member) && width == 4
                            && properties.TryGetValue(member.Substring(0, member.Length - 3), out var texture) && Number(texture, "m_Type") == 4;
                        // An unlisted member retains its original native producer; no material value or default is supplied.
                        bool native = !properties.ContainsKey(member);
                        Require(!matrix && (authored || transform || native), "Original metadata member lacks typed authored property ownership: " + member);
                    }
                    fields.Add(new OriginalInstanceArrayField(offset, matrix ? 4 : width, matrix ? width : 0));
                    members.Add(new RuntimeBufferParameter(member, offset, matrix ? 4 : width, matrixRows: matrix ? width : 0));
                }
                if (semantic == "UnityInstancing_PerDraw0")
                    Require(matrices.Count == 2 && vectors.Count <= 1, "Original object metadata must retain both native matrices");
                if (semantic == "UnityInstancing_PerDraw2")
                    Require(matrices.Count == 0 && vectors.Count == 7, "Original SH metadata must retain every native coefficient vector");
                try { metadata.Add(new OriginalInstanceArrayMetadata(Slot(group), checked((int)stride), fields)); }
                catch (ArgumentException error) { throw new UnsupportedShaderException("Original instance metadata: " + error.Message); }
                owners.Add(Tuple.Create(semantic, structureName, (IReadOnlyList<RuntimeBufferParameter>)members.AsReadOnly()));
            }
            Require(metadata.Count > 0, "Original metadata instance source has no declared array ownership");
            var textures = Items(record, "m_TextureParams").Select(texture =>
            {
                int dimension = checked((int)Number(texture, "m_Dim"));
                Require(!Field(texture, "m_MultiSampled").AsBool && new[] { 2, 3, 4, 5 }.Contains(dimension), "Original metadata texture shape is unsupported");
                int slot = checked((int)Number(texture, "m_Index"));
                return dimension == 5 ? TextureSlot.ForOriginalTexture2DArray(slot)
                    : new TextureSlot(slot, dimension == 2 ? 3 : dimension == 3 ? 5 : 6);
            }).ToArray();
            OriginalInstanceStagePlan plan = null;
            IReadOnlyList<OriginalInstanceArrayBinding> layouts;
            try
            {
                if (staticIndices)
                {
                    if (stage == 1)
                    {
                        plan = D3D11OriginalStaticInstanceContract.DescribeVertex(program,
                            stereo ? OriginalObjectInstanceMode.PairedStereo : OriginalObjectInstanceMode.OriginalMono, metadata, textures);
                        layouts = plan.Arrays;
                    }
                    else layouts = D3D11OriginalInstanceMetadataContract.DescribeStaticFragmentArrays(program, metadata, textures);
                }
                else if (capture)
                {
                    plan = D3D11OriginalInstanceMetadataContract.DescribeMeshEyes(program, stage,
                        OriginalObjectInstanceMode.OriginalMono, Slot(info), metadata, textures);
                    layouts = plan.Arrays;
                }
                else
                {
                    plan = D3D11OriginalInstanceMetadataContract.Describe(program, stage,
                        stereo ? OriginalObjectInstanceMode.PairedStereo : OriginalObjectInstanceMode.OriginalMono, Slot(info), metadata, textures);
                    layouts = plan.Arrays;
                }
            }
            catch (UnsupportedProgramException error) { throw new UnsupportedShaderException("Capture instance metadata: " + error.Message); }
            catch (ArgumentException error) { throw new UnsupportedShaderException("Original instance metadata program: " + error.Message); }
            var result = new OriginalInstanceSourceProfile { Plan = plan };
            for (int index = 0; index < owners.Count; index++)
                result.Arrays.Add(new OriginalInstanceSourceArray(owners[index].Item1, owners[index].Item2,
                    layouts.Single(array => array.Register == metadata[index].Register), owners[index].Item3));
            return result;
        }

        internal static OriginalInstanceSourceProfile Read(AssetTypeValueField record, int stage, bool stereo,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, byte[] program)
            => ReadCore(record, stage, stereo, name, properties, program, false);

        internal static OriginalInstanceSourceProfile ReadWithSignatureOnlyInput(AssetTypeValueField record, int stage,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, byte[] program)
            => ReadCore(record, stage, false, name, properties, program, true);

        private static OriginalInstanceSourceProfile ReadCore(AssetTypeValueField record, int stage, bool stereo,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, byte[] program, bool signatureOnlyInput)
        {
            var result = new OriginalInstanceSourceProfile();
            var groups = Items(record, "m_ConstantBuffers");
            RequireValid(groups.Select(g => name(Number(g, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == groups.Count,
                "Duplicate original source instance group");
            var instances = groups.Where(g => name(Number(g, "m_NameIndex")).StartsWith("UnityInstancing_", StringComparison.Ordinal)).ToArray();
            var info = groups.SingleOrDefault(g => name(Number(g, "m_NameIndex")) == "UnityDrawCallInfo");
            bool instanced = Items(record, record["m_KeywordIndices"].IsDummy ? "m_GlobalKeywordIndices" : "m_KeywordIndices").Select(k => name(Number(k))).Contains("INSTANCING_ON");
            Require(instanced || instances.Length == 0 && info == null, "Original static selector has native instance arrays or base");
            if (!instanced) return result;
            Require(Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17) || Number(record, "m_GpuProgramType") == (stage == 1 ? 16 : 18), "Original source instances require measured SM4/SM5 stages");
            int Slot(AssetTypeValueField group)
            {
                var bindings = Items(record, "m_ConstantBufferBindings").Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(bindings.Length == 1 && Number(bindings[0], "m_Index") >= 0 && Number(bindings[0], "m_Index") < 15, "Invalid original source instance slot");
                return checked((int)Number(bindings[0], "m_Index"));
            }
            int? baseSlot = null;
            if (info != null)
            {
                var fields = Items(info, "m_VectorParams");
                Require(Number(info, "m_Size") == 16 && fields.Count == 1 && Items(info, "m_MatrixParams").Count == 0 && Items(info, "m_StructParams").Count == 0,
                    "Original source instance base needs the exact original16-byte group");
                var field = fields[0];
                Require(name(Number(field, "m_NameIndex")) == "unity_BaseInstanceID" && Number(field, "m_Index") == 0 && Number(field, "m_Type") == 1
                    && Number(field, "m_ArraySize") == 0 && Number(field, "m_Dim") == 1 && !properties.ContainsKey("unity_BaseInstanceID"),
                    "Original source instance base must remain native scalar Int32");
                baseSlot = Slot(info);
            }
            bool transfer = false;
            var matrix = instances.SingleOrDefault(g => name(Number(g, "m_NameIndex")) == "UnityInstancing_PerDraw0");
            if (stage == 1 && instances.Length == 0 && info == null)
            {
                try { result.Plan = D3D11SimpleObjectInstancingContract.DescribeIdentityOnly(program,
                    stereo ? OriginalObjectInstanceMode.PairedStereo : OriginalObjectInstanceMode.OriginalMono); }
                catch (ArgumentException error) { throw new UnsupportedShaderException("Original identity-only vertex: " + error.Message); }
                return result;
            }
            if (stage == 1)
            {
                Require(matrix != null, "Original source instance vertex lacks original matrix ownership");
                OriginalInstanceStagePlan matrixPlan;
                try { matrixPlan = D3D11SimpleObjectInstancingContract.Describe(program, stage,
                    stereo ? OriginalObjectInstanceMode.PairedStereo : OriginalObjectInstanceMode.OriginalMono, baseSlot, Slot(matrix)); }
                catch (ArgumentException e)
                {
                    if (!signatureOnlyInput || stereo || baseSlot.HasValue)
                        throw new UnsupportedShaderException("Original source instance matrix: " + e.Message);
                    try { matrixPlan = D3D11OriginalSignatureOnlyInstanceSource.Describe(program, Slot(matrix)); }
                    catch (ArgumentException error) { throw new UnsupportedShaderException("Original signature-only source matrix: " + error.Message); }
                    result.SignatureOnlyInput = true;
                }
                transfer = matrixPlan.TransfersInstanceId;
                AddMatrix(matrix, matrixPlan.Arrays.Single().Profile);
            }
            else
            {
                try { transfer = D3D11SimpleObjectInstancingContract.Describe(program, stage,
                    stereo ? OriginalObjectInstanceMode.PairedStereo : OriginalObjectInstanceMode.OriginalMono, null, null).TransfersInstanceId; }
                catch (ArgumentException e) { throw new UnsupportedShaderException("Original source instance fragment: " + e.Message); }
                if (matrix != null)
                {
                    OriginalInstanceArrayProfile profile;
                    try { profile = Number(matrix, "m_Size") == 288
                        ? D3D11OriginalLodContract.Describe(program, stage, Slot(matrix))
                        : D3D11OriginalFragmentMatrixContract.Describe(program, Slot(matrix)); }
                    catch (ArgumentException e) { throw new UnsupportedShaderException("Original source fragment matrix: " + e.Message); }
                    AddMatrix(matrix, profile);
                }
            }
            foreach (var group in instances.Where(g => g != matrix))
            {
                if (name(Number(group, "m_NameIndex")) != "UnityInstancing_PerDraw2")
                {
                    bool vertexScalar = stage == 1 && info != null && matrix != null && instances.Length == 2;
                    Require(vertexScalar || stage == 0 && info != null && transfer, "Authored source array requires proved original instance ownership");
                    var structures = Items(group, "m_StructParams");
                    Require(structures.Count == 1, "Authored source array needs one original structure");
                    var fields = Items(structures[0], "m_VectorMembers").OrderBy(f => Number(f, "m_Index")).ToArray();
                    string[] semantics = fields.Select(f => name(Number(f, "m_NameIndex"))).ToArray();
                    OriginalInstanceArrayProfile authoredProfile; int[] offsets, widths;
                    if (fields.Length == 1)
                    {
                        Require((instances.Length == 1 || vertexScalar) && IsProperty(semantics[0], 2, 3), "Authored source scalar lacks original material property ownership");
                        authoredProfile = OriginalInstanceArrayProfile.AuthoredScalar; offsets = new[] { 0 }; widths = new[] { 1 };
                    }
                    else if (fields.Length == 2)
                    {
                        Require(!vertexScalar, "Original vertex authored array must contain one scalar");
                        Require(instances.Length == 1 && IsProperty(semantics[0], 0)
                            && (IsProperty(semantics[1], 0) || IsTextureTransform(semantics[1])),
                            "Authored source Color pair/texture transform lacks original property ownership");
                        authoredProfile = IsProperty(semantics[1], 0) ? OriginalInstanceArrayProfile.AuthoredColorPair
                            : OriginalInstanceArrayProfile.AuthoredColorTextureTransform;
                        offsets = new[] { 0, 16 }; widths = new[] { 4, 4 };
                    }
                    else
                    {
                        Require(fields.Length == 9 && IsTextureTransform(semantics[0]) && IsTextureTransform(semantics[1])
                            && IsProperty(semantics[2], 0) && semantics.Skip(3).All(n => IsProperty(n, 2, 3)),
                            "Authored source texture/Color/control fields lack original property ownership");
                        authoredProfile = OriginalInstanceArrayProfile.AuthoredTextureColorControls;
                        offsets = new[] { 0, 16, 32, 48, 52, 56, 60, 64, 68 }; widths = new[] { 4, 4, 4, 1, 1, 1, 1, 1, 1 };
                    }
                    Add(group, name(Number(group, "m_NameIndex")).Substring("UnityInstancing_".Length) + "Array", authoredProfile,
                        semantics, offsets, widths, false, true);
                    continue;
                }
                OriginalInstanceArrayProfile sh;
                try { sh = D3D11OriginalShContract.Describe(program, stage, Slot(group)); }
                catch (ArgumentException e) { throw new UnsupportedShaderException("Original source instance SH: " + e.Message); }
                Add(group, "unity_Builtins2Array", sh,
                    new[] { "unity_SHArArray", "unity_SHAgArray", "unity_SHAbArray", "unity_SHBrArray", "unity_SHBgArray", "unity_SHBbArray", "unity_SHCArray" },
                    new[] { 0, 16, 32, 48, 64, 80, 96 }, Enumerable.Repeat(4, 7).ToArray(), false);
            }
            Require(info != null == (instances.Length != 0 && !result.Arrays.Any(a => a.Layout.Profile == OriginalInstanceArrayProfile.FixedFirstObjectToWorld)),
                "Original source instance base differs from compiled array ownership");
            // An unread fragment has no original instance entry or data to adapt.
            // Its original selector remains owned by the source pass and linked vertex draw.
            if (stage == 0 && !transfer && info == null && result.Arrays.Count == 0) return result;
            result.Plan = new OriginalInstanceStagePlan(stage, stereo ? OriginalObjectInstanceMode.PairedStereo : OriginalObjectInstanceMode.OriginalMono,
                baseSlot, result.Arrays.Select(a => a.Layout), transfer,
                stage == 0 && result.Arrays.Any(a => a.Layout.Profile == OriginalInstanceArrayProfile.ObjectToWorldTwoRowsRgb));
            return result;

            bool IsProperty(string semantic, params int[] types) => properties.TryGetValue(semantic, out var property) && types.Contains(checked((int)Number(property, "m_Type")));
            bool IsTextureTransform(string semantic) => semantic.EndsWith("_ST", StringComparison.Ordinal)
                && !properties.ContainsKey(semantic) && IsProperty(semantic.Substring(0, semantic.Length - 3), 4);

            void AddMatrix(AssetTypeValueField group, OriginalInstanceArrayProfile profile)
            {
                bool coupled = profile == OriginalInstanceArrayProfile.ObjectMatricesLodFade || profile == OriginalInstanceArrayProfile.ObjectToWorldLodFade || profile == OriginalInstanceArrayProfile.LodFade;
                Add(group, "unity_Builtins0Array", profile,
                    new[] { "unity_ObjectToWorldArray", "unity_WorldToObjectArray" }, new[] { 0, 64 }, new[] { 4, 4 }, true,
                    coupledVector: coupled ? "unity_LODFadeArray" : null);
            }

            void Add(AssetTypeValueField group, string structureName, OriginalInstanceArrayProfile profile, string[] semantics, int[] offsets, int[] widths, bool matrices, bool authored = false, string coupledVector = null)
            {
                UnityConstantBufferStructures.Validate(group, name);
                var layout = new OriginalInstanceArrayBinding(Slot(group), profile); var structures = Items(group, "m_StructParams");
                Require(Number(group, "m_Size") == layout.ByteSize && Items(group, "m_VectorParams").Count == 0 && Items(group, "m_MatrixParams").Count == 0 && structures.Count == 1,
                    "Original source instance array group extent or fields differ");
                var structure = structures[0]; var fields = Items(structure, matrices ? "m_MatrixMembers" : "m_VectorMembers");
                Require(name(Number(structure, "m_NameIndex")) == structureName && Number(structure, "m_Index") == 0 && Number(structure, "m_ArraySize") == 2
                    && Number(structure, "m_StructSize") == layout.ElementStrideBytes && fields.Count == semantics.Length
                    && Items(structure, matrices ? "m_VectorMembers" : "m_MatrixMembers").Count == (coupledVector == null ? 0 : 1), "Original source instance structure count, stride or fields differ");
                var members = new List<RuntimeBufferParameter>();
                for (int i = 0; i < semantics.Length; i++)
                {
                    var field = fields.SingleOrDefault(f => name(Number(f, "m_NameIndex")) == semantics[i]);
                    Require(field != null && Number(field, "m_Index") == offsets[i] && Number(field, "m_Type") == 0 && Number(field, "m_ArraySize") == 0
                        && Number(field, matrices ? "m_RowCount" : "m_Dim") == widths[i] && (authored || !properties.ContainsKey(semantics[i])), "Original source instance member ownership or layout differs");
                    members.Add(new RuntimeBufferParameter(semantics[i], offsets[i], matrices ? 4 : widths[i], matrixRows: matrices ? widths[i] : 0));
                }
                if (coupledVector != null)
                {
                    var field = Items(structure, "m_VectorMembers").Single();
                    Require(matrices && name(Number(field, "m_NameIndex")) == coupledVector && Number(field, "m_Index") == 128
                        && Number(field, "m_Type") == 0 && Number(field, "m_ArraySize") == 0 && Number(field, "m_Dim") == 2
                        && !properties.ContainsKey(coupledVector), "Original coupled LODFade member ownership or layout differs");
                    members.Add(new RuntimeBufferParameter(coupledVector, 128, 2));
                }
                result.Arrays.Add(new OriginalInstanceSourceArray(name(Number(group, "m_NameIndex")), structureName, layout, members.AsReadOnly()));
            }
        }
    }
}
