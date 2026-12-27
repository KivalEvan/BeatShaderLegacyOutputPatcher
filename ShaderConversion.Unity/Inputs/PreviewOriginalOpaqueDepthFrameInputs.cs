using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    // Current native input preparation only. No GraphicsBuffer, Material copy,
    // global write or draw is created, and no historical padding is reconstructed.
    internal sealed class PreviewOriginalOpaqueDepthFrameInputs
    {
        private enum ProducerKind { Object, InverseObject, MaterialScalar, TextureTransform, Sh, ZeroOnlyDepth }
        private sealed class Producer
        {
            internal RuntimeBufferParameter Field;
            internal ProducerKind Kind;
            internal string MaterialName;
            internal PreviewMonoShaderContract.Field ShField;
            internal PreviewOriginalOpaqueDepthUnobservableInput Unobservable;
        }
        private sealed class Bank
        {
            internal OriginalSpsSourceBuffer Source;
            internal PreviewOriginalOpaqueDepthCameraPacking Camera;
            internal readonly List<Producer> Producers = new List<Producer>();
            internal string BindingName;
            internal bool HasSh;
        }
        private readonly PreviewOriginalOpaqueDepthOwner owner;
        private readonly PreviewNativeShaderPropertyLookup properties;
        private readonly List<Bank> banks = new List<Bank>();
        private readonly PreviewCurrentSceneShInputs sh;
        private readonly bool requiresSh;
        private readonly bool allShUnobservable;
        private int preparedFrame = -1;
        private bool shDelivered;

        internal PreviewOriginalOpaqueDepthFrameInputs(PreviewOriginalOpaqueDepthOwner owner)
        {
            this.owner = owner ?? throw new ArgumentNullException(nameof(owner)); owner.Validate();
            properties = owner.Properties;
            sh = new PreviewCurrentSceneShInputs(owner.Material);
            if (owner.Programs.VertexPlan.Textures.Count != 0 || owner.Programs.VertexPlan.Samplers.Count != 0
                || owner.Programs.VertexPlan.StructuredBufferRegister.HasValue || owner.Programs.VertexPlan.BaseBuffer.HasValue)
                throw new NotSupportedException("Depth frame inputs have no native vertex texture, structured or object-instance provider.");
            foreach (var source in owner.Programs.VertexBuffers)
            {
                if (owner.Programs.NativeStereo?.Register == source.Register) continue;
                var declared = owner.Programs.VertexPlan.Buffers.Single(item => item.Register == source.Register);
                var bank = new Bank { Source = source, BindingName = source.Layout.SourceBufferName };
                var aliases = owner.Programs.BufferAliases.Where(alias => alias.SourceLayout.LayoutId == source.Layout.LayoutId).ToArray();
                if (aliases.Length > 1) throw new NotSupportedException("Depth bank has ambiguous private alias ownership.");
                if (aliases.Length == 1) bank.BindingName = aliases[0].BindingName;
                string name = source.Layout.SourceBufferName;
                if (name == "UnityStereoGlobals" || name == "UnityPerCamera")
                    bank.Camera = PreviewOriginalOpaqueDepthCameraPacking.Create(source, declared);
                else
                {
                    if (source.ContainsAdaptedInt32Eye || declared.ElementStrideRows != 0 || declared.PreserveOriginalView
                        || source.Layout.ByteSize != declared.Rows * 16)
                        throw new NotSupportedException("Depth inputs lack a complete ordinary original typed bank: " + name);
                    var masks = new int[declared.Rows];
                    foreach (var member in source.Layout.Members)
                    {
                        var field = member.Parameter;
                        if (field.NumericType != UnityShaderNumericType.Float32 || field.ByteOffset < 0 || field.ByteOffset % 4 != 0
                            || field.ArrayCount < 0 || field.ComponentCount < 1 || field.ComponentCount > 4)
                            throw new NotSupportedException("No current depth provider for original typed field: " + name + "/" + field.Semantic);
                        var unobservable = owner.Programs.UnobservableInputs?.SingleOrDefault(receipt => receipt.Matches(owner.Programs, source, field));
                        bool matrix = field.ArrayCount == 0 && name == "UnityPerDraw" && (field.Semantic == "unity_ObjectToWorld" || field.Semantic == "unity_WorldToObject")
                            && field.MatrixRows == 4 && field.ComponentCount == 4 && field.ByteOffset % 16 == 0;
                        bool material = field.ArrayCount == 0 && name == "$Globals" && field.MatrixRows == 0 && HasMaterialField(field);
                        bool coefficient = field.ArrayCount == 0 && name == "UnityLighting" && PreviewCurrentSceneShInputs.IsCoefficient(field.Semantic)
                            && field.MatrixRows == 0 && field.ComponentCount == 4 && field.ByteOffset % 16 == 0;
                        if (!matrix && !material && !coefficient && unobservable == null)
                            throw new NotSupportedException("Missing authentic depth input provider and exact unobservable-depth receipt at original field " + name + "/" + field.Semantic);
                        if (field.ArrayCount != 0 && unobservable == null)
                            throw new NotSupportedException("Original depth vector arrays require an exact complete unobservable-depth receipt.");
                        if (owner.Material.HasProperty(field.Semantic) && !material)
                            throw new NotSupportedException("Current native depth input became an authored property: " + field.Semantic);
                        if (coefficient)
                        {
                            var translated = new PreviewMonoShaderContract.Field { Name = field.Semantic, Offset = field.ByteOffset,
                                Components = field.ComponentCount, Rows = 0, Count = 1, ArraySize = 0, Type = 0 };
                            sh.AddField(name, source.Layout.ByteSize, translated);
                            bank.Producers.Add(new Producer { Field = field, Kind = ProducerKind.Sh, ShField = translated, Unobservable = unobservable }); bank.HasSh = true;
                        }
                        else if (matrix) bank.Producers.Add(new Producer { Field = field,
                            Kind = field.Semantic == "unity_ObjectToWorld" ? ProducerKind.Object : ProducerKind.InverseObject });
                        else if (material) bank.Producers.Add(new Producer { Field = field, Kind = IsTextureTransform(field) ? ProducerKind.TextureTransform : ProducerKind.MaterialScalar,
                            MaterialName = IsTextureTransform(field) ? field.Semantic.Substring(0, field.Semantic.Length - 3) : field.Semantic });
                        else bank.Producers.Add(new Producer { Field = field, Kind = ProducerKind.ZeroOnlyDepth, Unobservable = unobservable });
                        long extentWords = (long)field.ComponentCount * Math.Max(1, field.MatrixRows) * Math.Max(1, field.ArrayCount);
                        if (extentWords > source.Layout.ByteSize / 4)
                            throw new NotSupportedException("Depth typed field exceeds its complete original bank extent.");
                        int words = (int)extentWords;
                        for (int word = 0; word < words; word++)
                        {
                            int absolute = field.ByteOffset / 4 + word, row = absolute / 4, bit = 1 << (absolute % 4);
                            if (row < 0 || row >= masks.Length || (masks[row] & bit) != 0)
                                throw new NotSupportedException("Depth typed bank fields overlap or leave their original extent.");
                            masks[row] |= bit;
                        }
                    }
                    if (!masks.SequenceEqual(declared.ReadableMasks))
                        throw new NotSupportedException("Depth input producers do not cover every original declared read mask.");
                }
                banks.Add(bank);
            }
            requiresSh = banks.Any(bank => bank.HasSh);
            allShUnobservable = banks.SelectMany(bank => bank.Producers).Where(producer => producer.Kind == ProducerKind.Sh)
                .All(producer => producer.Unobservable != null);
            if (!banks.Select(bank => bank.Source.Register).OrderBy(value => value).SequenceEqual(owner.Programs.VertexPlan.Buffers
                .Where(bank => owner.Programs.NativeStereo?.Register != bank.Register).Select(bank => bank.Register).OrderBy(value => value)))
                throw new NotSupportedException("Depth input bank coverage differs from the complete original VS plan.");
        }

        private bool IsTextureTransform(RuntimeBufferParameter field)
        {
            if (!field.Semantic.EndsWith("_ST", StringComparison.Ordinal) || field.ComponentCount != 4
                || properties.Contains(field.Semantic)) return false;
            string texture = field.Semantic.Substring(0, field.Semantic.Length - 3);
            return properties.Contains(texture) && owner.SourceShader.GetPropertyType(properties.GetIndex(texture)) == ShaderPropertyType.Texture;
        }
        private bool HasMaterialField(RuntimeBufferParameter field)
        {
            if (field.ByteOffset % 16 + field.ComponentCount * 4 > 16) return false;
            if (IsTextureTransform(field)) return true;
            if (!properties.Contains(field.Semantic)) return false;
            int index = properties.GetIndex(field.Semantic);
            var type = owner.SourceShader.GetPropertyType(index);
            // The current source cohort needs scalar Float/Range and generated
            // texture transforms. Gamma/Color GPU conversion is a distinct native
            // Material-bank retention contract, not a GetColor bit-copy proof.
            return field.ComponentCount == 1 && (type == ShaderPropertyType.Float || type == ShaderPropertyType.Range)
                && (owner.SourceShader.GetPropertyFlags(index) & ShaderPropertyFlags.Gamma) == 0;
        }

        internal Snapshot Pack(UniversalCameraData camera, bool actualDepthTargetFlipped)
            => Pack(camera, actualDepthTargetFlipped, null);

        internal Snapshot Pack(UniversalCameraData camera, bool actualDepthTargetFlipped,
            PreviewOriginalOpaqueDepthSemanticSelection.Frame selection)
        {
            if (selection == null) owner.ValidateCurrentSelectors();
            else selection.Validate(owner, selection.PrivateMaterial, camera);
            if (camera == null || !camera.camera || !camera.camera.isActiveAndEnabled || !owner.DrawRenderer.enabled
                || !owner.DrawRenderer.gameObject.activeInHierarchy || (camera.camera.cullingMask & (1 << owner.DrawRenderer.gameObject.layer)) == 0)
                throw new NotSupportedException("Depth preparation lacks the live original renderer and current authorized camera visibility domain.");
            var transform = owner.DrawRenderer.localToWorldMatrix; var inverse = owner.DrawRenderer.worldToLocalMatrix;
            if (!PreviewMonoBindings.Valid(transform) || !PreviewMonoBindings.Valid(inverse))
                throw new NotSupportedException("Depth original renderer matrices are not finite and invertible.");
            bool deliverSh = requiresSh && SupportsCurrentShMode(owner.DrawRenderer);
            if (requiresSh && !deliverSh && !allShUnobservable)
                throw new NotSupportedException("The current SH runtime mode has no authentic provider and at least one depth field remains observable.");
            if (deliverSh) sh.Upload(owner.DrawRenderer, owner.Slot, camera.camera);
            shDelivered = deliverSh; preparedFrame = Time.frameCount;
            var output = new List<PackedBank>(); var cameraSnapshots = new List<PreviewOriginalOpaqueDepthCameraPacking.Snapshot>();
            foreach (var bank in banks)
            {
                Vector4[] words;
                if (bank.Camera != null)
                {
                    var snapshot = bank.Camera.Pack(camera, actualDepthTargetFlipped); cameraSnapshots.Add(snapshot);
                    words = snapshot.CopyWords(camera, actualDepthTargetFlipped);
                }
                else
                {
                    words = new Vector4[bank.Source.Layout.ByteSize / 16];
                    foreach (var producer in bank.Producers)
                    {
                        var field = producer.Field;
                        if (producer.Kind == ProducerKind.ZeroOnlyDepth || producer.Kind == ProducerKind.Sh && !deliverSh)
                        {
                            // This is deliberately not a lighting value. The exact role-bound receipt proves all bits unobservable.
                            if (producer.Unobservable == null) throw new NotSupportedException("Depth zero-only storage lost its liveness receipt.");
                            int firstZeroWord = field.ByteOffset / 4;
                            for (int word = 0; word < producer.Unobservable.WordCount; word++)
                            {
                                int absolute = firstZeroWord + word, zeroRow = absolute / 4; var zero = words[zeroRow];
                                zero[absolute % 4] = 0f; words[zeroRow] = zero;
                            }
                            continue;
                        }
                        if (producer.Kind == ProducerKind.Object || producer.Kind == ProducerKind.InverseObject)
                        {
                            var matrix = producer.Kind == ProducerKind.Object ? transform : inverse;
                            for (int column = 0; column < 4; column++) words[field.ByteOffset / 16 + column] = matrix.GetColumn(column);
                            continue;
                        }
                        Vector4 value;
                        if (producer.Kind == ProducerKind.Sh)
                        { if (!sh.TryGetValue(producer.ShField, out value)) throw new NotSupportedException("Original SH field lost its current renderer-owned provider."); }
                        else if (producer.Kind == ProducerKind.TextureTransform)
                        {
                            var scale = owner.Material.GetTextureScale(producer.MaterialName); var offset = owner.Material.GetTextureOffset(producer.MaterialName);
                            value = new Vector4(scale.x, scale.y, offset.x, offset.y);
                        }
                        else value = new Vector4(owner.Material.GetFloat(producer.MaterialName), 0, 0, 0);
                        if (!Finite(value)) throw new NotSupportedException("Current original-depth typed input is not finite: " + field.Semantic);
                        int row = field.ByteOffset / 16, first = field.ByteOffset % 16 / 4; var packed = words[row];
                        for (int component = 0; component < field.ComponentCount; component++) packed[first + component] = value[component];
                        words[row] = packed;
                    }
                }
                output.Add(new PackedBank(bank.Source.Register, bank.BindingName, bank.Source.Layout, words));
            }
            return new Snapshot(this, camera, actualDepthTargetFlipped, transform, inverse, output, cameraSnapshots, selection, deliverSh);
        }
        private static bool SupportsCurrentShMode(Renderer renderer)
        {
            if (renderer.lightProbeUsage == LightProbeUsage.Off) return true;
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            return renderer.lightProbeUsage == LightProbeUsage.BlendProbes && pipeline
                && pipeline.lightProbeSystem == LightProbeSystem.LegacyLightProbes;
        }

        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object> {
            ["PreparedFrame"] = preparedFrame, ["CurrentSceneShDelivered"] = shDelivered,
            ["ZeroOnlyDepthInputs"] = banks.SelectMany(bank => bank.Producers)
                .Where(producer => producer.Kind == ProducerKind.ZeroOnlyDepth || preparedFrame >= 0 && !shDelivered && producer.Kind == ProducerKind.Sh)
                .Select(producer => producer.Unobservable.Diagnostics()).ToArray(),
            ["Policy"] = "Missing native inputs use positive-zero owned storage only after exact original/emitted depth-role liveness proof. Full original banks, arrays and readable masks remain preserved; no authentic forward lighting is supplied.",
            ["GeneralLightingProvided"] = false
        };

        private static bool Finite(Vector4 value)
        { for (int index = 0; index < 4; index++) if (float.IsNaN(value[index]) || float.IsInfinity(value[index])) return false; return true; }

        internal sealed class PackedBank
        {
            internal readonly int Register;
            internal readonly string BindingName;
            internal readonly RuntimeNativeBufferPlan Layout;
            private readonly Vector4[] words;
            internal PackedBank(int register, string bindingName, RuntimeNativeBufferPlan layout, Vector4[] words)
            { Register = register; BindingName = bindingName; Layout = layout; this.words = words; }
            internal Vector4[] CopyWords() => (Vector4[])words.Clone();
            internal void CopyTo(Vector4[] destination)
            {
                if (destination == null || destination.Length != words.Length) throw new ArgumentException("Exact original bank extent required.", nameof(destination));
                Array.Copy(words, destination, words.Length);
            }
        }
        internal sealed class Snapshot
        {
            private readonly PreviewOriginalOpaqueDepthFrameInputs inputs;
            private readonly UniversalCameraData camera;
            private readonly bool flipped;
            private readonly bool shDelivered;
            private readonly LightProbeUsage shUsage;
            private readonly UniversalRenderPipelineAsset shPipeline;
            private readonly int shSystem;
            private readonly int frame;
            private readonly Matrix4x4 transform, inverse;
            private readonly IReadOnlyList<PreviewOriginalOpaqueDepthCameraPacking.Snapshot> cameras;
            private readonly IReadOnlyList<PackedBank> banks;
            private bool consumed;
            private readonly PreviewOriginalOpaqueDepthSemanticSelection.Frame selection;
            internal Snapshot(PreviewOriginalOpaqueDepthFrameInputs inputs, UniversalCameraData camera, bool flipped, Matrix4x4 transform,
                Matrix4x4 inverse, List<PackedBank> banks, List<PreviewOriginalOpaqueDepthCameraPacking.Snapshot> cameras, PreviewOriginalOpaqueDepthSemanticSelection.Frame selection, bool shDelivered)
            { this.inputs = inputs; this.camera = camera; this.flipped = flipped; this.transform = transform; this.inverse = inverse;
                frame = Time.frameCount; this.banks = banks.AsReadOnly(); this.cameras = cameras.AsReadOnly(); this.selection = selection;
                this.shDelivered = shDelivered;
                if (inputs.requiresSh)
                {
                    shUsage = inputs.owner.DrawRenderer.lightProbeUsage;
                    shPipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                    shSystem = shPipeline ? (int)shPipeline.lightProbeSystem : -1;
                }
            }
            // Pack and consume synchronously within one graph-execution callback,
            // with no caller callbacks/yields between them. This is not a queued
            // mutable-input lease; native uploads/draw lifetime remain separate.
            internal IReadOnlyList<PackedBank> ConsumeForImmediateUpload(UniversalCameraData current, bool actualDepthTargetFlipped)
            {
                if (consumed) throw new NotSupportedException("The original depth snapshot was already consumed.");
                ValidateCurrent(current, actualDepthTargetFlipped);
                consumed = true; return banks;
            }
            internal void ValidateQueuedUpload(UniversalCameraData current, bool actualDepthTargetFlipped)
            {
                if (!consumed) throw new NotSupportedException("No original depth snapshot was consumed for this queued upload.");
                ValidateCurrent(current, actualDepthTargetFlipped);
            }
            private void ValidateCurrent(UniversalCameraData current, bool actualDepthTargetFlipped)
            {
                if (selection == null) inputs.owner.ValidateCurrentSelectors();
                else selection.Validate(inputs.owner, selection.PrivateMaterial, current);
                if (!ReferenceEquals(current, camera) || frame != Time.frameCount || actualDepthTargetFlipped != flipped
                    || !inputs.owner.DrawRenderer.localToWorldMatrix.Equals(transform) || !inputs.owner.DrawRenderer.worldToLocalMatrix.Equals(inverse))
                    throw new NotSupportedException("Depth current renderer/camera/frame/matrix snapshot changed before upload.");
                foreach (var snapshot in cameras) snapshot.Validate(current, flipped);
                if (inputs.requiresSh)
                {
                    var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                    if (inputs.owner.DrawRenderer.lightProbeUsage != shUsage || pipeline != shPipeline
                        || (pipeline ? (int)pipeline.lightProbeSystem : -1) != shSystem
                        || SupportsCurrentShMode(inputs.owner.DrawRenderer) != shDelivered)
                        throw new NotSupportedException("The selected SH delivery or zero-only depth fallback mode changed before upload.");
                    if (shDelivered) inputs.sh.ValidateDelivery(inputs.owner.DrawRenderer, inputs.owner.Slot, current.camera);
                }
            }
            internal bool HistoricalNativeBufferBitsRecovered => false;
            internal bool NativeGpuDeliveryQualified => false;
            internal bool RuntimeAdmissionAllowed => false;
        }
    }
}
