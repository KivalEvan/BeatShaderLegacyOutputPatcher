using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // A private camera artifact proves role/source selection. This separate certificate
    // proves retaining its complete native Material group, not the group's numeric delivery.
    internal sealed class PreviewTypedCameraMaterialGroups
    {
        internal readonly NativeCameraArtifact Artifact;
        internal readonly IReadOnlyDictionary<string, int> PropertyTypes;
        internal readonly IReadOnlyDictionary<string, PreviewNativeShaderPropertyMetadata> Properties;
        internal readonly PreviewMonoShaderContract.Buffer Group;
        private readonly PreviewMonoShaderContract.Field[] fields;
        private readonly string[] names;
        private readonly int[] offsets, components, numericTypes;
        private readonly int byteSize, commonBytes, executionPass;
        private readonly bool mergedDeclaredExtents;

        internal PreviewTypedCameraMaterialGroups(NativeCameraArtifact artifact, IReadOnlyDictionary<string, int> propertyTypes,
            IReadOnlyDictionary<string, PreviewNativeShaderPropertyMetadata> properties, PreviewMonoShaderContract.Buffer group, int executionPass)
        {
            Artifact = artifact; PropertyTypes = propertyTypes.ToDictionary(property => property.Key, property => property.Value, StringComparer.Ordinal);
            Properties = properties; Group = group; this.executionPass = executionPass;
            byteSize = group.Bytes; commonBytes = group.CommonBytes; mergedDeclaredExtents = group.MergedDeclaredExtents;
            fields = (PreviewMonoShaderContract.Field[])group.Fields.Clone();
            names = fields.Select(field => field.Name).ToArray(); offsets = fields.Select(field => field.Offset).ToArray();
            components = fields.Select(field => field.Components).ToArray(); numericTypes = fields.Select(field => field.Type).ToArray();
        }

        internal bool Matches(PreviewMonoShaderContract contract)
        {
            if (contract == null || !ReferenceEquals(contract.Report, Artifact.Report) || !Artifact.UsesTypedGlobals
                || contract.PassIndex != executionPass || !Artifact.OwnsExecutionContract(contract)
                || contract.NativeMaterialGlobals != PreviewMonoShaderContract.NativeMaterialGroup.TypedGlobals
                || contract.RetainedNativePropertyTypes == null || contract.RetainedNativePropertyTypes.Count != PropertyTypes.Count || !contract.NativeRendererPropertyBlocks
                || !contract.HasNonInstancedViewer || Group.Name != "$Globals" || Group.Bytes != byteSize || Group.CommonBytes != commonBytes
                || Group.MergedDeclaredExtents != mergedDeclaredExtents || Group.DeferredOriginalInstancing || Group.Fields.Length != fields.Length) return false;
            int groups = 0;
            foreach (var group in contract.Buffers)
                if (group.Name == "$Globals") { if (!ReferenceEquals(group, Group)) return false; groups++; }
            if (groups != 1) return false;
            foreach (var property in PropertyTypes)
                if (!contract.RetainedNativePropertyTypes.TryGetValue(property.Key, out int type) || type != property.Value) return false;
            for (int index = 0; index < fields.Length; index++)
            {
                var field = Group.Fields[index];
                if (!ReferenceEquals(field, fields[index]) || field.Name != names[index] || field.Offset != offsets[index]
                    || field.Components != components[index] || field.Type != numericTypes[index] || field.Rows != 0
                    || field.Count != 1 || field.ArraySize != 0 || field.RequiresUnreadProof) return false;
            }
            return true;
        }

        internal void ValidateProperties(Shader shader)
        {
            if (!shader) throw new InvalidOperationException("Typed camera material certificate lost its exact native Shader.");
            var lookup = new PreviewNativeShaderPropertyLookup(shader);
            if (lookup.DistinctPropertyCount != Properties.Count) throw new NotSupportedException("Typed camera native property declarations changed.");
            foreach (var property in Properties)
                if (!property.Value.EquivalentTo(PreviewNativeShaderPropertyMetadata.Read(shader, lookup.GetIndex(property.Key))))
                    throw new NotSupportedException("Typed camera native property metadata differs from its original source: " + property.Key);
        }
    }

    internal sealed class PreviewTypedCameraMaterialOwner
    {
        private readonly PreviewTypedCameraMaterialGroups proof;
        private readonly PreviewMonoShaderContract contract;
        private readonly PreviewStoredNativeMaterialOwner stored;
        private readonly Material source, original;
        private readonly Shader sourceShader, privateShader;
        private readonly bool sourceInstancing;
        private readonly Func<long, UnityEngine.Object> getter, shaderGetter;
        private readonly long ownerId;

        internal PreviewTypedCameraMaterialOwner(PreviewTypedCameraMaterialGroups proof, PreviewMonoShaderContract contract,
            Material source, Material original, Func<long, UnityEngine.Object> getter, long ownerId, Func<long, UnityEngine.Object> shaderGetter)
        {
            this.proof = proof; this.contract = contract; this.source = source; this.original = original;
            this.getter = getter; this.shaderGetter = shaderGetter ?? getter; this.ownerId = ownerId; sourceShader = original.shader;
            sourceInstancing = proof.Artifact.RetainsSourceInstancingCapability && original.enableInstancing;
            privateShader = this.shaderGetter(proof.Artifact.PrivateShaderPathId) as Shader; stored = contract.StoredNativeMaterialOwner;
            if (!privateShader || privateShader.name != proof.Artifact.PrivateShaderName || privateShader == sourceShader)
                throw new NotSupportedException("Typed camera group lost its distinct exact private Shader getter.");
            // Native Shader declarations are immutable for these retained exact objects.
            proof.ValidateProperties(sourceShader); proof.ValidateProperties(privateShader); Validate();
        }

        internal PreviewTypedCameraMaterialOwner ForPreparedMonoContract(PreviewMonoShaderContract head, PreviewMonoShaderContract clone)
            => ForContractCopy(head, clone);

        internal PreviewTypedCameraMaterialOwner ForContractCopy(PreviewMonoShaderContract head, PreviewMonoShaderContract clone)
        {
            if (!ReferenceEquals(head, contract) || ReferenceEquals(clone, head)
                || !ReferenceEquals(clone.TypedCameraMaterialGroups, proof) || !ReferenceEquals(clone.StoredNativeMaterialOwner, stored))
                throw new NotSupportedException("A typed owner requires its exact admitted source and a distinct unchanged contract clone.");
            Validate();
            return new PreviewTypedCameraMaterialOwner(proof, clone, source, original, getter, ownerId, shaderGetter);
        }

        internal bool Owns(PreviewMonoShaderContract actual, Material material)
        {
            if (!ReferenceEquals(actual, contract) || material != source) return false;
            Validate(); return true;
        }

        internal void Validate()
        {
            if (!proof.Matches(contract) || !ReferenceEquals(contract.TypedCameraMaterialGroups, proof)
                || !ReferenceEquals(contract.StoredNativeMaterialOwner, stored) || stored == null
                || !source || !original || source.shader != sourceShader || original.shader != sourceShader
                || getter(ownerId) != original || shaderGetter(proof.Artifact.Report.ShaderPathId) != sourceShader
                || shaderGetter(proof.Artifact.PrivateShaderPathId) != privateShader
                || source.enableInstancing != sourceInstancing || original.enableInstancing != sourceInstancing
                || contract.NativeMaterialOwner(source) != ownerId
                || !source.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle))
                || !original.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle)))
                throw new NotSupportedException("Typed private camera material group lost its exact source/copy/whole-group ownership.");
            stored.Validate(); contract.NativeMaterialColorCopy?.Validate();
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewTypedCameraMaterialGroups TypedCameraMaterialGroups;
        internal PreviewTypedCameraMaterialOwner TypedCameraMaterialOwner;

        internal static void ConfigureTypedCameraContract(PreviewMonoShaderContract contract, AssetTypeValueField sourceTree,
            AssetTypeValueField privateTree, NativeCameraArtifact artifact, IReadOnlyDictionary<string, int> properties)
        {
            Require(contract != null && artifact != null && artifact.UsesTypedGlobals && ReferenceEquals(contract.Report, artifact.Report),
                "Typed camera group requires its separate sealed source/role artifact.");
            artifact.ValidateSource(sourceTree, contract.Report);
            Require(PreviewCameraCaptureArtifact.Hash(privateTree.WriteToByteArray(false)) == artifact.PrivateShaderSha256
                && Get(Get(sourceTree, "m_ParsedForm"), "m_PropInfo").WriteToByteArray(false)
                    .SequenceEqual(Get(Get(privateTree, "m_ParsedForm"), "m_PropInfo").WriteToByteArray(false)),
                "Typed camera group changed its private execution identity or complete original property/default table.");
            var sourceProperties = ReadNativeMaterialPropertyTypes(Get(sourceTree, "m_ParsedForm"));
            Require(properties.Count == sourceProperties.Count && properties.All(property => sourceProperties.TryGetValue(property.Key, out int type)
                && type == property.Value && type >= 0 && type <= 4), "Typed camera group property types disagree with the complete original declarations.");
            var propertyTypes = new Dictionary<string, int>(sourceProperties, StringComparer.Ordinal);
            contract.NativeMaterialGlobals = NativeMaterialGroup.TypedGlobals; contract.RetainedNativePropertyTypes = propertyTypes;
            contract.NativeRendererPropertyBlocks = true;
            Require(IsNativeTypedGlobals(contract), "Typed camera material group is not a complete nonoverlapping native scalar/vector ABI.");
            var group = contract.Buffers.Single(buffer => buffer.Name == "$Globals");
            Require(group.Fields.All(field => field.Type >= 0 && field.Type <= 1 && !field.RequiresUnreadProof
                && !field.Name.StartsWith("unity_", StringComparison.Ordinal) && !PreviewMonoBindings.IsCurrentInput(field.Name, true)),
                "Typed camera material group contains another engine semantic or unsupported numeric input.");
            var descriptors = contract.Report.RuntimeRequirements.Where(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex == artifact.SourcePassIndex(contract.PassIndex)
                && requirement.NativeBuffer?.SourceBufferName == "$Globals" && requirement.NativeBuffer.ByteSize == group.Bytes).Select(requirement => requirement.NativeBuffer).ToArray();
            var authored = artifact.AuthoredMaterialGlobalsForPass(contract.PassIndex);
            // The source proof retains the complete canonical union. A selected feature
            // cohort may declare fewer fields while keeping that exact native extent.
            bool authoredCohort = authored != null && authored.SourceBufferName == "$Globals" && authored.ByteSize == group.Bytes
                && authored.Members.All(member => member.IsMaterialProperty && member.RequiredValue == null
                    && IsAuthoredNativeMaterialField(new Field { Name = member.Parameter.Semantic,
                        Offset = member.Parameter.ByteOffset, Components = member.Parameter.ComponentCount,
                        Rows = member.Parameter.MatrixRows, ArraySize = member.Parameter.ArrayCount,
                        Count = member.Parameter.ArrayCount == 0 ? 1 : member.Parameter.ArrayCount,
                        Type = (int)member.Parameter.NumericType }, propertyTypes))
                && group.Fields.All(field => IsAuthoredNativeMaterialField(field, propertyTypes)
                    && authored.Members.Count(member => SameNativeField(member.Parameter, field)) == 1);
            Require(authoredCohort || descriptors.Any(buffer => CoversSelectedGlobals(buffer, group, propertyTypes)),
                "Typed camera material group lacks its exact full original native descriptor and property/external ownership.");
            var sourcePass = Items(Items(Get(sourceTree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[artifact.SourcePassIndex(contract.PassIndex)];
            var privatePass = Items(Items(Get(privateTree, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes")[contract.PassIndex];
            foreach (string stage in new[] { "progVertex", "progFragment" })
            {
                var sourceNames = Items(sourcePass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Get(pair, "first").AsString);
                var privateNames = Items(privatePass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Get(pair, "first").AsString);
                foreach (var record in Items(Get(privatePass, stage), "m_SubPrograms"))
                foreach (var declared in Items(record, "m_ConstantBuffers").Where(buffer => privateNames[Number(buffer, "m_NameIndex")] == "$Globals"))
                {
                    var binding = Items(record, "m_ConstantBufferBindings").Single(value => Number(value, "m_NameIndex") == Number(declared, "m_NameIndex"));
                    Require(Items(Get(sourcePass, stage), "m_SubPrograms").Any(original => Items(original, "m_ConstantBuffers").Any(buffer =>
                        sourceNames[Number(buffer, "m_NameIndex")] == "$Globals" && buffer.WriteToByteArray(false).SequenceEqual(declared.WriteToByteArray(false))
                        && Items(original, "m_ConstantBufferBindings").Single(value => Number(value, "m_NameIndex") == Number(buffer, "m_NameIndex"))
                            .WriteToByteArray(false).SequenceEqual(binding.WriteToByteArray(false)))),
                        "Private typed camera records changed the complete original native group metadata or binding.");
                }
            }
            var metadata = Items(Get(Get(sourceTree, "m_ParsedForm"), "m_PropInfo"), "m_Props")
                .GroupBy(property => Get(property, "m_Name").AsString, StringComparer.Ordinal)
                .ToDictionary(values => values.Key, values => PreviewNativeShaderPropertyMetadata.ReadSerialized(values.First()), StringComparer.Ordinal);
            contract.TypedCameraMaterialGroups = new PreviewTypedCameraMaterialGroups(artifact, propertyTypes, metadata, group, contract.PassIndex);
        }

        // A native descriptor belongs to one compiled stage. Its paired stage can add
        // authored fields (for example, a texture transform) to the same native bank.
        // Never combine partial external attestations from unrelated selectors.
        private static bool CoversSelectedGlobals(RuntimeNativeBufferPlan descriptor, Buffer group, IReadOnlyDictionary<string, int> properties)
        {
            if (descriptor.Members.Count > group.Fields.Length) return false;
            int matched = 0;
            foreach (var field in group.Fields)
            {
                bool authored = IsAuthoredNativeMaterialField(field, properties);
                bool found = false;
                for (int i = 0; i < descriptor.Members.Count; i++)
                {
                    var member = descriptor.Members[i];
                    if (!SameNativeField(member.Parameter, field)) continue;
                    if (found || member.IsMaterialProperty != authored || !authored && string.IsNullOrEmpty(member.RequiredValue)) return false;
                    found = true;
                    matched++;
                }
                if (!found && !authored) return false;
            }
            return matched == descriptor.Members.Count;
        }

        internal static PreviewMonoShaderContract BindTypedCameraOwner(PreviewMonoShaderContract contract, Material source,
            Material original, Func<long, UnityEngine.Object> getter, long ownerId, NativeCameraArtifact artifact,
            PreviewMaterialColorCopy colorCopy = null, Func<long, UnityEngine.Object> shaderGetter = null)
        {
            shaderGetter = shaderGetter ?? getter;
            var proof = contract?.TypedCameraMaterialGroups;
            Require(proof != null && ReferenceEquals(proof.Artifact, artifact) && proof.Matches(contract)
                && source && original && getter != null && getter(ownerId) == original && original.shader == source.shader
                && shaderGetter(artifact.Report.ShaderPathId) == original.shader
                && contract.StoredMaterialOwners != null && contract.StoredMaterialOwners.Contains(ownerId)
                && (source == original ? colorCopy == null : colorCopy != null && colorCopy.Material == source && colorCopy.Original == original),
                "Typed camera material group has no exact stored/native source or explicit caller-copy association.");
            colorCopy?.Validate();
            var result = contract.WithStoredNativeMaterialFieldOwner(source.shader, original, getter,
                new PreviewStoredNativeMaterialFields(ownerId, proof.Group.Fields.Select(field => field.Name)));
            if (colorCopy != null) result = result.WithNativeMaterialColorCopy(colorCopy);
            result.TypedCameraMaterialOwner = new PreviewTypedCameraMaterialOwner(proof, result, source, original, getter, ownerId, shaderGetter);
            return result;
        }
    }
}
