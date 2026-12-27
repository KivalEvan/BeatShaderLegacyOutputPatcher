using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // The associated-camera reader has already regenerated every source/added program
    // and normalized record. This additional proof grants only the exact named pair.
    internal sealed class PreviewNamedGlobalCameraInputs
    {
        private readonly PreviewMonoShaderContract contract;
        private readonly PreviewMonoShaderContract.Buffer[] transformBuffers;
        private readonly int[] transformOffsets, transformBufferBytes;
        internal readonly string[] Textures, Fields, Names;
        internal PreviewNamedGlobalCameraInputs(PreviewMonoShaderContract contract, IEnumerable<string> textures)
        {
            this.contract = contract;
            Textures = textures.Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            Fields = Textures.Select(name => name + "_ST").ToArray();
            Names = Textures.Concat(Fields).ToArray();
            transformBuffers = new PreviewMonoShaderContract.Buffer[Fields.Length];
            transformOffsets = new int[Fields.Length]; transformBufferBytes = new int[Fields.Length];
            for (int index = 0; index < Fields.Length; index++)
            {
                foreach (var buffer in contract.Buffers)
                foreach (var field in buffer.Fields)
                    if (field.Name == Fields[index] && Contains(buffer.Name, field))
                    {
                        if (transformBuffers[index] != null || field.Offset < 0 || field.Offset > buffer.Bytes - 16)
                            throw new NotSupportedException("Named global transform has no unique exact complete typed bank: " + Fields[index] + ".");
                        transformBuffers[index] = buffer; transformOffsets[index] = field.Offset; transformBufferBytes[index] = buffer.Bytes;
                    }
                if (transformBuffers[index] == null)
                    throw new NotSupportedException("Named global transform has no unique exact complete typed bank: " + Fields[index] + ".");
            }
        }
        internal bool Matches(PreviewMonoShaderContract value) => ReferenceEquals(value, contract);
        internal bool Contains(string group, PreviewMonoShaderContract.Field field)
            => group == "$Globals" && Fields.Contains(field.Name) && field.Type == 0 && field.Rows == 0
                && field.Components == 4 && field.Count == 1 && field.ArraySize == 0;

        internal bool TryGetTransform(string name, out string texture, out PreviewMonoShaderContract.Buffer buffer)
        {
            texture = null; buffer = null;
            int index = Array.IndexOf(Fields, name);
            if (index < 0) return false;
            foreach (var candidate in contract.Buffers)
            foreach (var field in candidate.Fields)
                if (field.Name == name && Contains(candidate.Name, field))
                {
                    if (buffer != null || !ReferenceEquals(candidate, transformBuffers[index])
                        || candidate.Bytes != transformBufferBytes[index] || field.Offset != transformOffsets[index])
                        return false;
                    buffer = candidate;
                }
            texture = Textures[index];
            return buffer != null;
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewNamedGlobalCameraInputs NamedGlobalCameraInputs;
        private const string NamedGlobalTextureTransform = "StaticMonoNamedGlobalTextureTransform";
        private static bool HasNamedGlobalCameraInputs(ShaderConversionReport report)
            => report.RuntimeRequirements.Any(requirement => requirement.Kind == NamedGlobalTextureTransform);

        private static PreviewNamedGlobalCameraInputs ReadNamedGlobalCameraInputs(AssetTypeValueField tree,
            ShaderConversionReport report, PreviewMonoShaderContract contract, AssetsFileInstance assets, AssetsManager manager)
        {
            if (!HasNamedGlobalCameraInputs(report)) return null;
            Require(!contract.OriginalSpsView && !contract.Original2021DiagnosticView && contract.Capture == null
                && !contract.CurrentBloomFog && !contract.RequiresCurrentCameraArrayDepth && !contract.LegacyParticleArrayDepth
                && contract.HasNonInstancedViewer && !contract.Buffers.Any(buffer => buffer.DeferredOriginalInstancing)
                && !contract.Textures.Any(input => input.Name == "_CameraDepthTexture" || input.Name == "_BloomPrePassTexture"),
                "Named global inputs require their ordinary complete camera contract.");
            var parsed = Get(tree, "m_ParsedForm");
            var properties = Items(Get(parsed, "m_PropInfo"), "m_Props").ToDictionary(property => Get(property, "m_Name").AsString, StringComparer.Ordinal);
            Require(HasNoNonModifiableTextures(tree), "Named global inputs cannot override immutable textures.");
            var passes = Items(Items(parsed, "m_SubShaders").Single(), "m_Passes");
            Require(passes.All(pass => Number(pass, "m_Type") == 0), "Named global inputs do not provide captures or UsePass execution.");
            var selected = passes[contract.PassIndex];
            var names = Items(selected, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            var expected = new List<Tuple<string, int, int>>();
            foreach (var record in new[] { "progVertex", "progFragment" }.SelectMany(stage => Items(Get(selected, stage), "m_SubPrograms"))
                .Where(record => Number(record, "m_BlobIndex") < report.OriginalProgramCount))
            foreach (var group in Items(record, "m_ConstantBuffers").Where(group => Name(group, names) == "$Globals"))
            foreach (var field in Items(group, "m_VectorParams"))
            {
                string fieldName = Name(field, names);
                if (!fieldName.EndsWith("_ST", StringComparison.Ordinal)) continue;
                string texture = fieldName.Substring(0, fieldName.Length - 3);
                bool qualified = (bool)InvokeProof(typeof(ShaderConversionReport).Assembly.GetType("ShaderConversion.MonoToSpiNativeFieldsRule", true),
                    "IsNamedGlobalTexture", record, texture, new Func<long, string>(index => names[index]), properties, null);
                if (!qualified) continue;
                expected.Add(Tuple.Create(texture, Number(group, "m_Size"), Number(field, "m_Index")));
            }
            Require(expected.Count != 0, "Named global report has no exact original resource/transform pair.");
            var requirements = report.RuntimeRequirements.Where(requirement => requirement.Kind == NamedGlobalTextureTransform).ToList();
            foreach (var pair in expected)
            {
                string field = pair.Item1 + "_ST";
                int index = requirements.FindIndex(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex == contract.PassIndex
                    && requirement.BindingName == field && requirement.NativeTexture?.BindingName == pair.Item1
                    && requirement.NativeTexture.TextureDimension == 2 && requirement.NativeBuffer?.SourceBufferName == "$Globals"
                    && requirement.NativeBuffer.ByteSize == pair.Item2 && requirement.NativeBuffer.Members.Count == 1
                    && requirement.NativeBuffer.Members.All(member => !member.IsMaterialProperty && member.Parameter != null
                        && member.Parameter.Semantic == field && member.Parameter.ByteOffset == pair.Item3
                        && member.Parameter.ComponentCount == 4 && member.Parameter.MatrixRows == 0
                        && member.Parameter.ArrayCount == 0 && member.Parameter.NumericType == UnityShaderNumericType.Float32));
                Require(index >= 0, "Named global pair differs from its exact source layout/report."); requirements.RemoveAt(index);
                Require(contract.Textures.Count(input => input.Name == pair.Item1 && input.Dimension == 2) == 1
                    && contract.Buffers.Count(buffer => buffer.Name == "$Globals" && buffer.Bytes == pair.Item2
                        && buffer.Fields.Count(value => value.Name == field && value.Offset == pair.Item3 && value.Type == 0
                            && value.Rows == 0 && value.Components == 4 && value.Count == 1 && value.ArraySize == 0) == 1) == 1,
                    "Named global pair differs from the selected complete input ABI.");
            }
            Require(requirements.Count == 0, "Named global report contains an unproved pass, field or resource obligation.");
            var proof = new PreviewNamedGlobalCameraInputs(contract, expected.Select(pair => pair.Item1));
            var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => manager.GetBaseField(assets, info))
                .Where(owner => Number(Get(owner, "m_Shader"), "m_FileID") == 0
                    && Get(Get(owner, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
            RequireStoredUnexposedInputAbsence(owners, new HashSet<string>(proof.Names, StringComparer.Ordinal));
            return proof;
        }
    }

    internal sealed partial class PreviewMonoBindings
    {
        private readonly MeshRenderer namedGlobalRenderer;
        private readonly int namedGlobalSlot;
        private readonly List<Material> namedGlobalMaterials = new List<Material>();
        private readonly Dictionary<string, GraphicsBufferHandle> namedGlobalBuffers = new Dictionary<string, GraphicsBufferHandle>(StringComparer.Ordinal);
        private int namedGlobalUploadFrame = -1;
        private string namedGlobalPhase = "not-entered", namedGlobalLastMutation = "none", namedGlobalLastMutationInput;
        private bool namedGlobalLastMutationCompleted;
        private readonly HashSet<string> namedGlobalTextureAssignments;
        private string namedGlobalPendingTexture;
        private bool namedGlobalCopyRefreshing, namedGlobalPrepared;
        private int namedGlobalCopyGeneration;

        private void ValidateNamedGlobalCameraInputs(bool submission = false, string phase = "unspecified")
        {
            var proof = contract.NamedGlobalCameraInputs;
            if (proof == null) return;
            namedGlobalPhase = phase;
            contract.ValidateNamedGlobalTexturePropertyOwner(source, Copy);
            if (!diagnosticInputs || !proof.Matches(contract) || !contract.AssociatedCameraFeatureSelection
                || contract.AssociatedCameraMaterialOwner == null || contract.MaterialPassSelection == null
                || contract.NativeVariantSelection != null || !source || source.shader != shader
                || Copy && Copy.shader != (contract.NamedGlobalTexturePropertyShader ? contract.NamedGlobalTexturePropertyShader : shader)
                || !namedGlobalRenderer || namedGlobalSlot < 0 || namedGlobalRenderer.HasPropertyBlock()
                || nativeParticleDraw || nativeSkinnedDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw
                || nativeRendererCaptureDraw || nativeStaticRendererDraw || nativeMaterialGlobalsProbe
                || nativeSpriteInputs != null || nativeLineInputs != null || nativeTrailInputs != null)
                throw new NotSupportedException("Named global camera inputs lost their exact controlled static owner.");
            contract.AssociatedCameraMaterialOwner.Validate(); contract.AssociatedCameraColorCopy?.Validate();
            namedGlobalMaterials.Clear(); namedGlobalRenderer.GetSharedMaterials(namedGlobalMaterials);
            if (namedGlobalSlot >= namedGlobalMaterials.Count || namedGlobalMaterials[namedGlobalSlot] != source)
                throw new NotSupportedException("Named global camera Material slot changed.");
            if (submission && (!namedGlobalPrepared || namedGlobalCopyRefreshing || namedGlobalPendingTexture != null))
                throw new NotSupportedException("Named global inputs require completed owned Material preparation before submission.");
            var original = contract.AssociatedCameraMaterialOwner.Original;
            foreach (string name in proof.Names)
                if (source.HasProperty(name) || original.HasProperty(name) || NativeProperties.Contains(name)
                    || Copy && proof.Fields.Contains(name) && Copy.HasProperty(name) && !OwnsNamedGlobalCopyTransform(name, proof))
                    throw new NotSupportedException("Named global input acquired a native Material property override: " + name + "."
                        + DescribeNamedGlobalPresenceFailure(name, proof, original, submission));
            foreach (var buffer in contract.Buffers)
            {
                if (!source.GetConstantBuffer(buffer.Name).Equals(default(GraphicsBufferHandle))
                    || !original.GetConstantBuffer(buffer.Name).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Named global inputs cannot replace an original constant-buffer override: " + buffer.Name + ".");
                bool owned = namedGlobalBuffers.TryGetValue(buffer.Name, out var expected);
                if (submission && (!owned || expected.Equals(default(GraphicsBufferHandle))))
                    throw new NotSupportedException("Named global inputs require a live owned constant-buffer witness: " + buffer.Name + ".");
                if (Copy && !Copy.GetConstantBuffer(buffer.Name).Equals(expected))
                    throw new NotSupportedException("Named global owned constant-buffer binding changed: " + buffer.Name + ".");
            }
            foreach (string name in proof.Textures)
            {
                if (submission && !namedGlobalTextureAssignments.Contains(name))
                    throw new NotSupportedException("Named global inputs require this refresh's completed exact texture setter: " + name + ".");
                if (borrowedGlobalTextures.TryGetValue(name, out var texture))
                {
                    if (!Copy || Copy.GetTexture(name) != texture || !ReferenceEquals(texture, null) && !texture)
                        throw new NotSupportedException("Named global owned texture binding changed: " + name + ".");
                }
                else if (Copy && Copy.HasProperty(name) && (contract.NamedGlobalTextureProperty == null || namedGlobalPrepared))
                    throw new NotSupportedException("Named global texture has an unowned copy override: " + name + ".");
            }
            if (submission && namedGlobalUploadFrame != Time.frameCount)
                throw new NotSupportedException("Named global inputs require this frame's completed upload.");
        }

        private bool OwnsNamedGlobalCopyTransform(string name, PreviewNamedGlobalCameraInputs proof)
        {
            if (contract.NamedGlobalTextureProperty == null || !Copy || Copy.shader != contract.NamedGlobalTexturePropertyShader
                || !proof.TryGetTransform(name, out _, out var buffer))
                return false;
            // A proved private texture declaration can create its native transform entry
            // during Material construction. Its value is never used as an input provider.
            if (!namedGlobalPrepared) return true;
            if (namedGlobalBuffers.TryGetValue(buffer.Name, out var handle)
                && !handle.Equals(default(GraphicsBufferHandle)) && Copy.GetConstantBuffer(buffer.Name).Equals(handle))
                return true;
            return false;
        }

        private void BeginNamedGlobalCopyRefresh()
        {
            var proof = contract.NamedGlobalCameraInputs;
            if (proof == null) return;
            if (!Copy || namedGlobalCopyRefreshing || namedGlobalPendingTexture != null)
                throw new NotSupportedException("Named global Material refresh did not complete its previous owned mutation.");
            if (namedGlobalPrepared)
                foreach (string name in proof.Textures)
                    if (!namedGlobalTextureAssignments.Contains(name))
                        throw new NotSupportedException("Named global Material refresh lost its previous completed texture setter: " + name + ".");
            namedGlobalTextureAssignments.Clear();
            namedGlobalUploadFrame = -1;
            namedGlobalCopyRefreshing = true;
            unchecked { namedGlobalCopyGeneration++; }
        }

        private void BeginNamedGlobalTextureAssignment(string texture)
        {
            var proof = contract.NamedGlobalCameraInputs;
            if (proof == null || !proof.Textures.Contains(texture)) return;
            int index = Array.IndexOf(proof.Textures, texture);
            string field = proof.Fields[index];
            if (!namedGlobalCopyRefreshing || namedGlobalPendingTexture != null
                || !proof.TryGetTransform(field, out var expected, out _) || expected != texture)
                throw new NotSupportedException("Named global texture assignment lost its exact current refresh and typed transform owner: " + texture + ".");
            // An exact private texture declaration owns its implicit native transform.
            // Other copies retain the original absence requirement.
            if (contract.NamedGlobalTextureProperty == null && Copy.HasProperty(field))
                throw new NotSupportedException("Named global input acquired a native Material property override: " + field + "."
                    + DescribeNamedGlobalPresenceFailure(field, proof, contract.AssociatedCameraMaterialOwner.Original, false));
            if (contract.NamedGlobalTextureProperty != null && !Copy.HasProperty(texture))
                throw new NotSupportedException("Named global private Shader has no writable native texture property: " + texture + ".");
            namedGlobalPendingTexture = texture;
        }

        private void CompleteNamedGlobalTextureAssignment(string texture)
        {
            var proof = contract.NamedGlobalCameraInputs;
            if (proof == null || !proof.Textures.Contains(texture)) return;
            // The caller has completed SetTexture and checked its exact native readback.
            if (!namedGlobalCopyRefreshing || namedGlobalPendingTexture != texture || !borrowedGlobalTextures.ContainsKey(texture))
                throw new NotSupportedException("Named global texture assignment has no completed current owned setter: " + texture + ".");
            namedGlobalTextureAssignments.Add(texture);
            namedGlobalPendingTexture = null;
        }

        private void CompleteNamedGlobalCopyRefresh()
        {
            var proof = contract.NamedGlobalCameraInputs;
            if (proof == null) return;
            if (!namedGlobalCopyRefreshing || namedGlobalPendingTexture != null)
                throw new NotSupportedException("Named global Material refresh has incomplete owned texture assignments.");
            foreach (string name in proof.Textures)
                if (!namedGlobalTextureAssignments.Contains(name))
                    throw new NotSupportedException("Named global Material refresh has incomplete owned texture assignments.");
            namedGlobalCopyRefreshing = false;
        }

        private void CompleteNamedGlobalPreparation()
        {
            if (contract.NamedGlobalCameraInputs == null) return;
            if (namedGlobalCopyRefreshing || namedGlobalPendingTexture != null)
                throw new NotSupportedException("Named global Material preparation has an incomplete owned mutation.");
            foreach (string name in contract.NamedGlobalCameraInputs.Textures)
                if (!namedGlobalTextureAssignments.Contains(name))
                    throw new NotSupportedException("Named global Material preparation requires every completed exact texture setter: " + name + ".");
            foreach (var buffer in contract.Buffers)
                if (!namedGlobalBuffers.TryGetValue(buffer.Name, out var expected) || expected.Equals(default(GraphicsBufferHandle))
                    || !Copy.GetConstantBuffer(buffer.Name).Equals(expected))
                    throw new NotSupportedException("Named global Material preparation requires every exact owned constant-buffer binding: " + buffer.Name + ".");
            namedGlobalPrepared = true;
            ValidateNamedGlobalCameraInputs(phase: "constructor-ready");
        }

        private void RecordNamedGlobalMutation(string operation, string input, bool completed)
        {
            if (contract.NamedGlobalCameraInputs == null) return;
            namedGlobalLastMutation = operation;
            namedGlobalLastMutationInput = input;
            namedGlobalLastMutationCompleted = completed;
        }

        private string DescribeNamedGlobalPresenceFailure(string name, PreviewNamedGlobalCameraInputs proof, Material original, bool submission)
        {
            // These reads happen only after rejection. They are a later snapshot, not
            // the original guard's short-circuit observations or an admission witness.
            try
            {
                bool sourcePresence = source.HasProperty(name), originalPresence = original.HasProperty(name);
                bool declarationPresence = NativeProperties.Contains(name), copyPresence = Copy && Copy.HasProperty(name);
                var text = new StringBuilder(" Post-failure named-global snapshot (operands re-read after rejection): phase=");
                text.Append(namedGlobalPhase).Append("; lastOwnedMutation=").Append(namedGlobalLastMutation)
                    .Append("; mutationInput=").Append(namedGlobalLastMutationInput ?? "none")
                    .Append("; mutationCompleted=").Append(namedGlobalLastMutationCompleted)
                    .Append("; submission=").Append(submission).Append("; frame=").Append(Time.frameCount)
                    .Append("; uploadFrame=").Append(namedGlobalUploadFrame)
                    .Append("; uploadPending=").Append(namedGlobalUploadFrame < 0)
                    .Append("; copyGeneration=").Append(namedGlobalCopyGeneration)
                    .Append("; copyRefreshing=").Append(namedGlobalCopyRefreshing)
                    .Append("; prepared=").Append(namedGlobalPrepared)
                    .Append("; pendingTexture=").Append(namedGlobalPendingTexture ?? "none")
                    .Append("; storedOwner=").Append(contract.AssociatedCameraMaterialOwner.Fields.Owner)
                    .Append("; rendererId=").Append(namedGlobalRenderer ? namedGlobalRenderer.GetInstanceID() : 0)
                    .Append("; slot=").Append(namedGlobalSlot)
                    .Append("; materialIds(source/original/copy)=").Append(source ? source.GetInstanceID() : 0)
                    .Append('/').Append(original ? original.GetInstanceID() : 0).Append('/').Append(Copy ? Copy.GetInstanceID() : 0)
                    .Append("; shaderIds(source/original/copy)=").Append(source && source.shader ? source.shader.GetInstanceID() : 0)
                    .Append('/').Append(original && original.shader ? original.shader.GetInstanceID() : 0)
                    .Append('/').Append(Copy && Copy.shader ? Copy.shader.GetInstanceID() : 0)
                    .Append("; presence(source/original/declaration/copy)=").Append(sourcePresence).Append('/')
                    .Append(originalPresence).Append('/').Append(declarationPresence).Append('/').Append(copyPresence)
                    .Append("; copyFieldPredicate=").Append(copyPresence && proof.Fields.Contains(name));
                foreach (string textureName in proof.Textures)
                {
                    bool witnessed = borrowedGlobalTextures.TryGetValue(textureName, out var expected);
                    var actual = Copy ? Copy.GetTexture(textureName) : null;
                    text.Append("; texture[").Append(textureName).Append("]: witnessed=").Append(witnessed)
                        .Append(", expectedId=").Append(witnessed ? (expected ? expected.GetInstanceID().ToString() : "0") : "unobserved")
                        .Append(", expectedManagedNull=").Append(witnessed ? ReferenceEquals(expected, null).ToString() : "unobserved")
                        .Append(", setterCompletedThisRefresh=").Append(namedGlobalTextureAssignments.Contains(textureName))
                        .Append(", expectedLive=").Append(witnessed ? ((bool)expected).ToString() : "unobserved")
                        .Append(", copyId=").Append(Copy ? (actual ? actual.GetInstanceID().ToString() : "0") : "copy-absent")
                        .Append(", matchesWitness=").Append(witnessed && Copy && actual == expected);
                }
                foreach (var buffer in contract.Buffers)
                {
                    bool witnessed = namedGlobalBuffers.TryGetValue(buffer.Name, out var expected);
                    var actual = Copy ? Copy.GetConstantBuffer(buffer.Name) : default(GraphicsBufferHandle);
                    text.Append("; buffer[").Append(buffer.Name).Append("]: witnessed=").Append(witnessed)
                        .Append(", expectedDefault=").Append(witnessed ? expected.Equals(default(GraphicsBufferHandle)).ToString() : "unobserved")
                        .Append(", copyDefault=").Append(Copy ? actual.Equals(default(GraphicsBufferHandle)).ToString() : "copy-absent")
                        .Append(", matchesWitness=").Append(witnessed && Copy && actual.Equals(expected))
                        .Append(", sourceDefault=").Append(source.GetConstantBuffer(buffer.Name).Equals(default(GraphicsBufferHandle)))
                        .Append(", originalDefault=").Append(original.GetConstantBuffer(buffer.Name).Equals(default(GraphicsBufferHandle)));
                }
                return text.ToString();
            }
            catch (Exception error)
            {
                // Diagnostics cannot replace or suppress the guard's original rejection.
                return " Post-failure named-global snapshot unavailable: " + error.GetType().Name + ".";
            }
        }

        private void ObserveNamedGlobalCameraBuffer(string name)
        {
            if (contract.NamedGlobalCameraInputs == null) return;
            var actual = Copy.GetConstantBuffer(name);
            if (actual.Equals(default(GraphicsBufferHandle))
                || namedGlobalBuffers.TryGetValue(name, out var expected) && !actual.Equals(expected))
                throw new NotSupportedException("Named global owned constant-buffer binding changed: " + name + ".");
            namedGlobalBuffers[name] = actual;
        }
    }
}
