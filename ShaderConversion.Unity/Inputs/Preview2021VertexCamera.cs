using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using UnityEngine;
using UnityEngine.Rendering;
using static ShaderConversion.Unity.PreviewMonoShaderContract;
using Buffer = ShaderConversion.Unity.PreviewMonoShaderContract.Buffer;

namespace ShaderConversion.Unity
{
    // This proof grants current-camera inputs only. It grants neither native object-buffer
    // handoff nor a new renderer role; the existing fully controlled static slot owns the draw.
    internal sealed class Preview2021VertexCameraProof
    {
        private readonly ShaderConversionReport report;
        private readonly int pass;
        private readonly bool needsFogValues;
        private readonly string[] groups, textures;
        internal readonly string[] UnexposedInputs, ProgramIdentities;

        internal Preview2021VertexCameraProof(ShaderConversionReport report, int pass, Buffer[] groups,
            TextureInput[] textures, string[] unexposed, string[] identities)
        {
            this.report = report; this.pass = pass;
            needsFogValues = groups.SelectMany(group => group.Fields).Any(field => BloomFogValueNames.Contains(field.Name));
            this.groups = groups.Select(GroupKey).ToArray();
            this.textures = textures.Select(TextureKey).ToArray();
            UnexposedInputs = unexposed.ToArray(); ProgramIdentities = identities.ToArray();
        }
        private static string GroupKey(Buffer group) => group.Name + ":" + group.Bytes + ":" + group.CommonBytes + ":"
            + group.DeferredOriginalInstancing + ":" + string.Join(";", group.Fields.Select(field => field.Key + ":" + field.ArraySize + ":" + field.UnreadByProgram
                + ":" + field.UnconsumedVarying + ":" + field.RequiresUnreadProof)) + ":"
            + string.Join(";", group.RequiredKeywords.OrderBy(keyword => keyword, StringComparer.Ordinal));
        private static string TextureKey(TextureInput input) => input.Name + ":" + input.Dimension + ":"
            + input.SerializedPropertyType + ":" + input.SerializedDefaultDimension + ":" + input.SerializedDefaultName;
        internal bool Matches(PreviewMonoShaderContract contract)
            => ReferenceEquals(report, contract.Report) && pass == contract.PassIndex && contract.Original2021DiagnosticView
                && contract.LightMode.Equals("Vertex", StringComparison.OrdinalIgnoreCase) && contract.HasNonInstancedViewer
                && contract.PrimaryPassCount == 1 && contract.Capture == null && contract.NativeVariantSelection == null
                && contract.NativeScheduling == null && contract.NativeDepthProperty == null && contract.ParticleRole == null
                && !contract.NativeRendererPropertyBlocks && !contract.SinglePassNativeInputs && !contract.NativeMaterialGlobalsDiagnostic && !contract.OriginalSpsView
                && contract.CurrentBloomFog && contract.CurrentBloomNeedsFogValues == needsFogValues && contract.Buffers.Select(GroupKey).SequenceEqual(groups)
                && contract.Textures.Select(TextureKey).SequenceEqual(textures);
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["SelectedProgramIdentities"] = ProgramIdentities,
            ["InputPolicy"] = "Source/added executable bloom coordinates and sample; observed same-camera publication. Only WorldTransformParams.w is consumed; current exact owning draw determinant sign. Native delivery remains conditional."
        };
    }

    internal sealed class Preview2021VertexCameraOwner
    {
        private readonly Material material;
        private readonly Shader shader;
        private readonly long path;
        private readonly Func<long, UnityEngine.Object> getter;
        internal Preview2021VertexCameraOwner(Material material, Shader shader, long path, Func<long, UnityEngine.Object> getter)
        { this.material = material; this.shader = shader; this.path = path; this.getter = getter; }
        internal void Validate(Material source, PreviewMaterialColorCopy colorCopy)
        {
            colorCopy?.Validate();
            if (!material || !shader || material.shader != shader || !ReferenceEquals(getter(path), material)
                || (colorCopy == null ? source != material : colorCopy.Original != material || colorCopy.Material != source))
                throw new NotSupportedException("Original-2021 Vertex inputs lost their exact live stored Material/Shader getter.");
        }
    }

    internal static partial class Preview2021PlayerProgramReader
    {
        private static void ValidateVertexCameraPrograms(Variant[] vertices, Variant[] pixels,
            Dictionary<long, string> names, IEnumerable<string> properties)
        {
            Require(vertices.Length != 0 && pixels.Length != 0 && vertices.Concat(pixels).All(variant => variant.OriginalSource != null
                && variant.Bucket == 3 && !variant.Keywords.Any(Instanced) && variant.OriginalSource.StaticFirstEye == null
                && !variant.OriginalSource.Plan.BaseBuffer.HasValue && !variant.OriginalSource.Plan.StructuredBufferRegister.HasValue),
                "Vertex camera inputs require complete original non-object-instanced SPI player cohorts.");
            foreach (var variant in vertices.Concat(pixels))
            {
                var parsed = Invoke("Unity2021OriginalSourceLayout", "Read", variant.Parameters, variant.Common, names,
                    variant.OriginalSource.Plan.Stage, variant.OriginalSource.Plan.Stereo);
                var expected = (Original2021StagePlan)Member(parsed, "Plan");
                var actual = variant.OriginalSource.Plan;
                Require(actual.Stage == expected.Stage && actual.Stereo == expected.Stereo && actual.StereoBuffer == expected.StereoBuffer
                    && actual.BaseBuffer == expected.BaseBuffer && actual.StructuredBufferRegister == expected.StructuredBufferRegister
                    && actual.StructuredBufferByteStride == expected.StructuredBufferByteStride
                    && actual.Samplers.SequenceEqual(expected.Samplers)
                    && actual.Buffers.Count == expected.Buffers.Count && actual.Buffers.Zip(expected.Buffers, (a, b) =>
                        a.Register == b.Register && a.Rows == b.Rows && a.ElementStrideRows == b.ElementStrideRows
                        && a.ReadableMasks.SequenceEqual(b.ReadableMasks)).All(same => same)
                    && actual.Textures.Count == expected.Textures.Count && actual.Textures.Zip(expected.Textures, (a, b) =>
                        a.Register == b.Register && a.Dimension == b.Dimension && a.StereoArray == b.StereoArray).All(same => same)
                    && actual.StereoBanks.Count == expected.StereoBanks.Count && actual.StereoBanks.Zip(expected.StereoBanks, (a, b) =>
                        a.SourceRow == b.SourceRow && a.TargetRow == b.TargetRow && a.RowCount == b.RowCount
                        && a.IdentityScaleOffset == b.IdentityScaleOffset).All(same => same),
                    "Vertex camera plan differs from its complete source parameter/common metadata.");
            }
            var propertySet = new HashSet<string>(properties, StringComparer.Ordinal);
            Require(!propertySet.Overlaps(new[] { BloomTextureName, BloomRatioName, BloomEyeName })
                && !propertySet.Overlaps(BloomFogValueNames), "Vertex current-camera inputs cannot replace authored Shader properties.");
            var varyings = new HashSet<Tuple<string, int>>();
            foreach (var vertex in vertices)
            {
                ReadOriginalBuffers(vertex, names).ToArray();
                Require(!ReadTextureDeclarations(vertex, names).Any(texture => texture.Name == BloomTextureName),
                    "Vertex-stage bloom sampling has no proved fragment coordinate/sample contract.");
                BufferScalarLocation Location(string groupName, string fieldName, int components, int lane = 0)
                {
                    var groups = vertex.OriginalSource.Buffers.Where(group => group.BindingName == groupName).ToArray();
                    Require(groups.Length == 1, "Vertex bloom requires one exact source group: " + groupName);
                    var fields = groups[0].Fields.Where(field => field.BindingName == fieldName).ToArray();
                    Require(fields.Length == 1 && fields[0].UnityNumericType == 0 && fields[0].Rows == 1
                        && fields[0].Columns == components && fields[0].ArrayElements == 0 && fields[0].StructureName == null,
                        "Vertex bloom field has no exact Float32 source ABI: " + fieldName);
                    int offset = checked(fields[0].ByteOffset + lane * 4);
                    return new BufferScalarLocation(groups[0].Register, offset / 16, offset % 16 / 4);
                }
                foreach (var program in new[] { vertex.OriginalProgram, vertex.Program })
                {
                    var result = D3D11ProgramRetargeter.ValidateInstancedBloomFogCoordinates((byte[])Member(program, "Dxbc"),
                        vertex.OriginalSource.Plan, Location("$Globals", BloomRatioName, 2), Location("$Globals", BloomRatioName, 2, 1),
                        Location("$Globals", BloomEyeName, 1), Location("UnityPerCamera", "_ProjectionParams", 4), out var semantic, out int index);
                    Require(result.Success, "Original-2021 Vertex bloom coordinate proof failed: " + string.Join("; ", result.Diagnostics));
                    varyings.Add(Tuple.Create(semantic, index));
                }
            }
            Require(varyings.Count == 1, "Vertex source/added cohorts disagree on their exact bloom varying.");
            var varying = varyings.Single();
            foreach (var pixel in pixels)
            {
                ReadOriginalBuffers(pixel, names).ToArray();
                var declarations = ReadTextureDeclarations(pixel, names).Where(texture => texture.Name == BloomTextureName).ToArray();
                Require(declarations.Length == 1 && declarations[0].Dimension == 2,
                    "Vertex camera bloom requires exactly one original Texture2D declaration.");
                foreach (var program in new[] { pixel.OriginalProgram, pixel.Program })
                {
                    var result = D3D11ProgramRetargeter.ValidateLegacyBloomFogSample((byte[])Member(program, "Dxbc"),
                        varying.Item1, varying.Item2, declarations[0].Register, declarations[0].Sampler);
                    Require(result.Success, "Original-2021 Vertex bloom sample proof failed: " + string.Join("; ", result.Diagnostics));
                }
            }
        }

        private static Preview2021VertexCameraProof CreateVertexCameraProof(ShaderConversionReport report, int pass,
            Buffer[] buffers, TextureInput[] textures, Variant[] selected, Dictionary<long, string> names)
        {
            foreach (var group in buffers)
            foreach (var field in group.Fields.Where(field => field.Name == BloomRatioName || field.Name == BloomEyeName
                || BloomFogValueNames.Contains(field.Name)))
                Require(group.Name == "$Globals" && field.Type == 0 && field.Rows == 0 && field.Count == 1 && field.ArraySize == 0
                    && field.Components == (field.Name == BloomRatioName ? 2 : 1),
                    "Vertex bloom/fog provider requires the exact Float32 scalar/vector source ABI.");
            var draw = buffers.SingleOrDefault(buffer => buffer.Name == "UnityPerDraw");
            Require(draw != null && PreviewNativePerDrawPrefix.Matches(draw, 176,
                    PreviewNativePerDrawPrefix.Fields.ObjectToWorld | PreviewNativePerDrawPrefix.Fields.WorldToObject | PreviewNativePerDrawPrefix.Fields.WorldTransformParams,
                    PreviewNativePerDrawPrefix.Fields.None), "Vertex camera requires its canonical typed176 source draw prefix.");
            // Only w gets a value from the current draw. Prove xyz and padding unread in
            // every original/added stage, while still checking every compiled CB binding.
            var allowed = new int[11]; var observed = new int[11];
            for (int row = 0; row < 8; row++) allowed[row] = 15;
            allowed[9] = 8;
            var identities = new List<string>();
            foreach (var variant in selected)
            {
                var metadata = variant.OriginalSource.Buffers;
                var groups = ReadOriginalBuffers(variant, names).ToArray();
                var sourceDraw = groups.SingleOrDefault(group => group.Name == "UnityPerDraw");
                var native = metadata.SingleOrDefault(group => group.BindingName == "UnityPerDraw");
                Require(sourceDraw == null || sourceDraw.Bytes == 176 && sourceDraw.CommonBytes == 176 && native.Fields.All(field => field.Common)
                    && sourceDraw.Fields.All(field => draw.Fields.Any(other => other.Key == field.Key)),
                    "Vertex source cohort changes the typed draw-prefix ABI.");
                Require(variant.StageName != "progVertex" || sourceDraw != null, "Vertex cohort lacks its source draw prefix.");
                var known = metadata.ToDictionary(group => group.Register, group => group.VariantByteSize / 16);
                foreach (var program in new[] { variant.OriginalProgram, variant.Program })
                    Require(PreviewUnconsumedVaryingProof.NativeSkinnedProgramReads((byte[])Member(program, "Dxbc"),
                        sourceDraw == null ? -1 : native.Register, allowed, observed, known),
                        "Vertex determinant-sign provider requires source/added xyz and padding executable-unread proof.");
                identities.Add(variant.StageName + ":source=" + variant.OriginalSource.OriginalProgramIndex + ":"
                    + PreviewCameraCaptureArtifact.Hash((byte[])Member(variant.OriginalProgram, "Dxbc")) + ":added=" + variant.ProgramIndex + ":"
                    + PreviewCameraCaptureArtifact.Hash((byte[])Member(variant.Program, "Dxbc")) + ":record="
                    + PreviewCameraCaptureArtifact.Hash(variant.Record.WriteToByteArray(false)));
            }
            Require((observed[9] & 7) == 0, "Vertex determinant-sign proof observed reserved xyz words.");
            var unexposed = buffers.SelectMany(buffer => buffer.Fields.Select(field => field.Name))
                .Where(name => name.StartsWith("unity_", StringComparison.Ordinal) || name == "_ProjectionParams"
                    || name == BloomRatioName || name == BloomEyeName || BloomFogValueNames.Contains(name))
                .Concat(new[] { BloomTextureName }).Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            return new Preview2021VertexCameraProof(report, pass, buffers, textures, unexposed, identities.ToArray());
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        private static void ReadVertexCameraStoredInputs(PreviewMonoShaderContract contract, AssetTypeValueField tree,
            AssetsFileInstance assets, AssetsManager manager)
        {
            Require(contract.VertexCamera != null && contract.VertexCamera.Matches(contract) && HasNoNonModifiableTextures(tree),
                "Vertex camera source ownership requires its exact proof and no immutable texture overrides.");
            var properties = Items(Get(Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props")
                .Select(property => Get(property, "m_Name").AsString);
            Require(!properties.Intersect(contract.VertexCamera.UnexposedInputs, StringComparer.Ordinal).Any(),
                "Vertex current-camera inputs cannot replace serialized Shader properties.");
            var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => manager.GetBaseField(assets, info))
                .Where(owner => Number(Get(owner, "m_Shader"), "m_FileID") == 0
                    && Get(Get(owner, "m_Shader"), "m_PathID").AsLong == contract.Report.ShaderPathId).ToArray();
            Require(owners.Length != 0, "Vertex camera inputs require stored local Material owners.");
            foreach (var owner in owners)
            {
                var saved = Get(owner, "m_SavedProperties");
                foreach (var bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(name => saved.Children.Any(child => child.FieldName == name)))
                    Require(!Items(saved, bank).Any(entry => contract.VertexCamera.UnexposedInputs.Contains(Get(entry, "first").AsString)),
                        "Vertex current-camera inputs cannot replace stored Material values.");
            }
        }
    }
}

namespace ShaderConversion.Unity
{
    internal sealed partial class PreviewMonoBindings
    {
        private readonly MeshRenderer vertexCameraRenderer;
        private readonly int vertexCameraSlot;
        private readonly List<Material> vertexCameraMaterials = new List<Material>();
        private readonly Dictionary<string, GraphicsBufferHandle> vertexCameraBuffers = new Dictionary<string, GraphicsBufferHandle>(StringComparer.Ordinal);
        private Matrix4x4 vertexCameraMatrix, vertexCameraInverse;
        private int vertexCameraFrame = -1;
        private Material vertexCameraBloomCopy;
        private Shader vertexCameraBloomShader;
        private CurrentBloomFogFrame vertexCameraBloomPublication;

        private Shader VertexCameraShader => contract.VertexBloomProperty == null ? shader : contract.VertexBloomPropertyShader;

        private void ValidateVertexCameraInputs(bool submission = false)
        {
            if (contract.VertexCamera == null) return;
            contract.ValidateVertexBloomPropertyOwner(source, Copy);
            if (!diagnosticInputs || !contract.VertexCamera.Matches(contract) || contract.VertexCameraOwner == null
                || contract.MaterialPassSelection?.Original2021Features != true || !contract.NativeMaterialOwner(source).HasValue
                || !source || source.shader != shader || source.enableInstancing || Copy && (Copy.shader != VertexCameraShader || Copy.enableInstancing)
                || !vertexCameraRenderer || vertexCameraSlot < 0
                || nativeParticleDraw || nativeSkinnedDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw
                || nativeRendererCaptureDraw || nativeStaticRendererDraw || nativeMaterialGlobalsProbe
                || nativeSpriteInputs != null || nativeLineInputs != null || nativeTrailInputs != null)
                throw new NotSupportedException("Original-2021 Vertex camera inputs require their exact stored owner and fully controlled static slot.");
            if (contract.VertexBloomProperty != null && Copy && vertexCameraBloomPublication == null
                && !ReferenceEquals(Copy.GetTexture(PreviewMonoShaderContract.BloomTextureName), null))
                throw new NotSupportedException("The private bloom declaration cannot accept a default or unowned texture before its first exact publication.");
            ValidateVertexCameraBloomBinding(submission);
            contract.VertexCameraOwner.Validate(source, contract.NativeMaterialColorCopy);
            contract.MaterialPassSelection.Validate(source);
            vertexCameraMaterials.Clear(); vertexCameraRenderer.GetSharedMaterials(vertexCameraMaterials);
            if (vertexCameraSlot >= vertexCameraMaterials.Count || vertexCameraMaterials[vertexCameraSlot] != source)
                throw new NotSupportedException("Original-2021 Vertex camera input renderer/Material slot changed.");
            var original = contract.NativeMaterialColorCopy?.Original;
            foreach (string name in contract.VertexCamera.UnexposedInputs)
            {
                bool sourceProperty = source.HasProperty(name), originalProperty = original && original.HasProperty(name),
                    copyProperty = Copy && Copy.HasProperty(name);
                bool ownedBloomCopy = name == PreviewMonoShaderContract.BloomTextureName && (vertexCameraBloomPublication != null || contract.VertexBloomProperty != null);
                if (sourceProperty || originalProperty || copyProperty && !ownedBloomCopy)
                    throw new NotSupportedException("Original-2021 Vertex current input became an authored native property: " + name + ". "
                        + VertexCameraPropertyFailure(name, sourceProperty, originalProperty, copyProperty, submission));
            }
            foreach (var buffer in contract.Buffers)
            {
                if (!source.GetConstantBuffer(buffer.Name).Equals(default(GraphicsBufferHandle))
                    || original && !original.GetConstantBuffer(buffer.Name).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Original-2021 Vertex input cannot replace a source constant-buffer override: " + buffer.Name + ".");
                if (!Copy) continue;
                var actual = Copy.GetConstantBuffer(buffer.Name);
                bool owned = vertexCameraBuffers.TryGetValue(buffer.Name, out var expected) && actual.Equals(expected);
                if (!owned && (submission || !actual.Equals(default(GraphicsBufferHandle))))
                    throw new NotSupportedException("Original-2021 Vertex input lost its exact owned constant buffer: " + buffer.Name + ".");
            }
            if (submission && (vertexCameraFrame != Time.frameCount || !vertexCameraRenderer.localToWorldMatrix.Equals(vertexCameraMatrix)
                || !vertexCameraRenderer.worldToLocalMatrix.Equals(vertexCameraInverse)))
                throw new NotSupportedException("Original-2021 Vertex determinant-sign input lost its same-frame owning draw matrix.");
        }

        private void ValidateVertexCameraBloomBinding(bool requireCurrentPublication)
        {
            var publication = vertexCameraBloomPublication;
            if (publication == null) return;
            if (!Copy || !ReferenceEquals(Copy, vertexCameraBloomCopy) || !vertexCameraBloomShader
                || Copy.shader != vertexCameraBloomShader || VertexCameraShader != vertexCameraBloomShader || !publication.Texture
                || Copy.GetTexture(PreviewMonoShaderContract.BloomTextureName) != publication.Texture)
                throw new NotSupportedException("Original-2021 Vertex bloom lost its exact previously owned copy/Shader/texture binding.");
            if (requireCurrentPublication && (bloomFrame == null || publication.Frame != Time.frameCount
                || publication.Frame != bloomFrame.Frame || publication.Publication != bloomFrame.Publication
                || !ReferenceEquals(publication.Camera, bloomFrame.Camera) || publication.Texture != bloomFrame.Texture))
                throw new NotSupportedException("Original-2021 Vertex bloom binding lost its exact current camera/frame publication.");
        }

        // Called only immediately after this refresh's authorized source-property copy.
        // The old owned binding was checked before that reset. The one existing setter
        // now precedes post-copy validation so its native presence has an exact witness.
        private void BindVertexCameraBloom(CurrentBloomFogFrame publication)
        {
            if (contract.VertexCamera == null || publication == null || !ReferenceEquals(publication, bloomFrame)
                || publication.Frame != Time.frameCount || publication.Publication <= 0 || publication.Camera == null || !publication.Texture
                || !Copy || Copy.shader != VertexCameraShader || vertexCameraBloomPublication == null && contract.VertexBloomProperty == null && Copy.HasProperty(PreviewMonoShaderContract.BloomTextureName))
                throw new NotSupportedException("Original-2021 Vertex bloom requires initial copy absence and its exact observed current publication before binding.");
            contract.ValidateVertexBloomPropertyOwner(source, Copy);
            if (contract.VertexBloomProperty != null && vertexCameraBloomPublication == null
                && !ReferenceEquals(Copy.GetTexture(PreviewMonoShaderContract.BloomTextureName), null))
                throw new NotSupportedException("The first private bloom binding requires its unchanged unassigned declaration.");
            Copy.SetTexture(PreviewMonoShaderContract.BloomTextureName, publication.Texture);
            var observed = Copy.GetTexture(PreviewMonoShaderContract.BloomTextureName);
            if (observed != publication.Texture)
                throw new NotSupportedException("Original-2021 Vertex bloom setter did not retain its exact observed texture. "
                    + VertexCameraBloomBindingFailure(publication, observed));
            vertexCameraBloomCopy = Copy; vertexCameraBloomShader = VertexCameraShader; vertexCameraBloomPublication = publication;
        }

        private string VertexCameraBloomBindingFailure(CurrentBloomFogFrame publication, Texture observed)
        {
            string Identity(UnityEngine.Object value) => ReferenceEquals(value, null) ? "<managed-null>"
                : value.GetInstanceID() + "/type=" + value.GetType().FullName + "/alive=" + (bool)value;
            string MaterialState(string role, Material material) => role + "=" + Identity(material)
                + (material ? "/shader=" + Identity(material.shader) + "/HasProperty="
                    + material.HasProperty(PreviewMonoShaderContract.BloomTextureName) : "");
            var previous = vertexCameraBloomPublication;
            return "role=" + PreviewMonoShaderContract.BloomTextureName + "; expected=" + Identity(publication.Texture)
                + "; observed=" + Identity(observed) + "; " + MaterialState("copy", Copy)
                + "; " + MaterialState("source", source)
                + "; " + MaterialState("tintOriginal", contract.NativeMaterialColorCopy?.Original)
                + "; frame=" + Time.frameCount + "; publicationFrame=" + publication.Frame
                + "; publication=" + publication.Publication + "; camera=" + Identity(publication.Camera?.camera)
                + "; priorWitness=" + (previous != null) + "; priorFrame=" + (previous?.Frame.ToString() ?? "<none>")
                + "; priorPublication=" + (previous?.Publication.ToString() ?? "<none>");
        }

        // Failure-only observations distinguish an authored source override from the owned
        // copy's prior current-frame binding. These getters grant no admission or defaults.
        private string VertexCameraPropertyFailure(string name, bool sourceProperty, bool originalProperty,
            bool copyProperty, bool submission)
        {
            string TextureIdentity(Texture texture) => texture ? texture.GetInstanceID() + "/dimension=" + (int)texture.dimension : "<null>";
            string MaterialState(string role, Material material, bool hasProperty)
            {
                if (!material) return role + "=<null>";
                bool hasTexture = material.HasTexture(name);
                return role + "Id=" + material.GetInstanceID() + ",shaderId=" + (material.shader ? material.shader.GetInstanceID() : 0)
                    + ",HasProperty=" + hasProperty + ",HasTexture=" + hasTexture
                    + ",texture=" + (hasTexture ? TextureIdentity(material.GetTexture(name)) : "<not-texture>");
            }
            var declarations = Enumerable.Range(0, shader.GetPropertyCount()).Where(index => shader.GetPropertyName(index) == name)
                .Select(index => index + "/type=" + (int)shader.GetPropertyType(index) + "/flags=" + (int)shader.GetPropertyFlags(index)
                    + (shader.GetPropertyType(index) == ShaderPropertyType.Texture
                        ? "/dimension=" + (int)shader.GetPropertyTextureDimension(index) + "/default=" + shader.GetPropertyTextureDefaultName(index) : ""));
            return "submission=" + submission + ",frame=" + Time.frameCount + ",uploads=" + UploadCount
                + ",vertexFrame=" + vertexCameraFrame + "; " + MaterialState("source", source, sourceProperty)
                + "; " + MaterialState("tintOriginal", contract.NativeMaterialColorCopy?.Original, originalProperty)
                + "; " + MaterialState("ownedCopy", Copy, copyProperty)
                + "; ShaderDeclarations=[" + string.Join(",", declarations) + "]; bloomFrame=" + (bloomFrame == null ? "<null>"
                    : bloomFrame.Frame + "/publication=" + bloomFrame.Publication + "/texture=" + TextureIdentity(bloomFrame.Texture));
        }

        private void ObserveVertexCameraBuffer(string name)
        {
            if (contract.VertexCamera == null) return;
            var actual = Copy.GetConstantBuffer(name);
            if (actual.Equals(default(GraphicsBufferHandle))
                || vertexCameraBuffers.TryGetValue(name, out var expected) && !actual.Equals(expected))
                throw new NotSupportedException("Original-2021 Vertex owned constant-buffer binding changed: " + name + ".");
            vertexCameraBuffers[name] = actual;
        }

        private void ObserveVertexCameraDraw(Renderer renderer, int slot, Matrix4x4 transform, Matrix4x4? inverse, float determinant)
        {
            if (contract.VertexCamera == null) return;
            if (renderer != vertexCameraRenderer || slot != vertexCameraSlot || !inverse.HasValue
                || !transform.Equals(vertexCameraRenderer.localToWorldMatrix) || !inverse.Value.Equals(vertexCameraRenderer.worldToLocalMatrix)
                || !Finite(transform) || !Finite(inverse.Value) || float.IsNaN(determinant) || float.IsInfinity(determinant) || determinant == 0)
                throw new NotSupportedException("Original-2021 Vertex determinant sign requires the exact finite nonsingular owning draw matrices.");
            vertexCameraMatrix = transform; vertexCameraInverse = inverse.Value; vertexCameraFrame = Time.frameCount;
        }
    }
}
