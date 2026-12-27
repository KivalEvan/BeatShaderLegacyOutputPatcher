using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    public sealed partial class LoadedCurrentUrpForwardBundle
    {
        private readonly Dictionary<Material, CurrentUrpForwardMaterialAssociation> currentCopies
            = new Dictionary<Material, CurrentUrpForwardMaterialAssociation>();
        internal bool TryGetRetainedCurrentMaterial(Material source, out RetainedCurrentMaterialUse use)
        {
            CheckOwnerThread(); use = null;
            var original = source;
            currentCopies.TryGetValue(source, out var association);
            if (association != null) { association.Validate(); original = association.Owner.Source; }
            if (!materialOwners.TryGetValue(original, out var owner)) return false;
            if (!Prepared.RetainedCurrentShaders.TryGetValue(owner.Report, out var projection))
                throw new NotSupportedException("The exact current Material has no separately proved retained color projection.");
            use = new RetainedCurrentMaterialUse(new LoadedRetainedCurrentMaterial(this, owner), source, association, projection);
            return true;
        }
    }

    internal sealed class LoadedRetainedCurrentMaterial
    {
        internal readonly LoadedCurrentUrpForwardBundle Bundle;
        internal readonly PreparedCurrentUrpForwardMaterial Prepared;
        internal readonly Material Source;
        internal readonly Shader OriginalShader;
        internal LoadedRetainedCurrentMaterial(LoadedCurrentUrpForwardBundle bundle, PreparedCurrentUrpForwardMaterial prepared)
        {
            Bundle = bundle; Prepared = prepared;
            Source = bundle.Get(prepared.MaterialMemberId, prepared.MaterialPathId) as Material;
            OriginalShader = bundle.Get(prepared.ShaderMemberId, prepared.Report.ShaderPathId) as Shader; Validate();
        }
        internal void Validate()
        {
            if (!Source || !OriginalShader || Source.shader != OriginalShader
                || Bundle.Get(Prepared.MaterialMemberId, Prepared.MaterialPathId) != Source
                || Bundle.Get(Prepared.ShaderMemberId, Prepared.Report.ShaderPathId) != OriginalShader
                || !Bundle.ShaderReports.TryGetValue(OriginalShader, out var report) || !ReferenceEquals(report, Prepared.Report))
                throw new NotSupportedException("Current Material lost its exact original/getter/report ownership.");
        }
    }

    internal sealed class RetainedCurrentMaterialUse
    {
        internal readonly LoadedRetainedCurrentMaterial Owner;
        internal readonly Material Source;
        internal readonly CurrentUrpForwardMaterialAssociation Association;
        internal readonly PreparedRetainedCurrentUrpForwardShader Projection;
        internal readonly PreviewMaterialPassSet OriginalSelection;
        internal readonly Shader HeadShader, MonoShader;
        internal Shader OriginalShader => Owner.OriginalShader;
        internal RetainedCurrentMaterialUse(LoadedRetainedCurrentMaterial owner, Material source,
            CurrentUrpForwardMaterialAssociation association, PreparedRetainedCurrentUrpForwardShader projection)
        {
            Owner = owner; Source = source; Association = association; Projection = projection;
            if (!ReferenceEquals(owner.Prepared.Artifact, projection.Head))
                throw new NotSupportedException("Retained current projection belongs to another exact Material artifact.");
            Func<long, Object> getter = id => owner.Bundle.Get(owner.Prepared.ShaderMemberId, id);
            // The strict original reader keeps the real getter. Caller copies gain
            // source identity only through the actual factory association below.
            var family = owner.Prepared.Artifact.ReadMaterialFamily();
            OriginalSelection = owner.Bundle.Prepared.Source.Graph != null
                ? family.ResolvePreparedGraph(owner.Source, owner.Bundle.Prepared.Source, owner.Prepared.SourceOwner, owner.Bundle.Get, false)
                : family.Resolve(owner.Source, owner.Prepared.MaterialPathId, id => owner.Bundle.Get(owner.Prepared.MaterialMemberId, id));
            OriginalSelection.Contracts[0].CurrentUrpForward.ApplyLightingPolicy(owner.Bundle.Prepared.InputPolicy);
            HeadShader = getter(projection.HeadPathId) as Shader; MonoShader = getter(projection.MonoPathId) as Shader;
            Validate();
        }
        internal void Validate()
        {
            Owner.Validate(); Association?.Validate();
            if (Association == null ? Source != Owner.Source : Association.Owner.Source != Owner.Source || Association.Copy != Source)
                throw new NotSupportedException("Retained current Material lacks exact addressed original/caller-copy provenance.");
            RequireShader(HeadShader, Projection.HeadPathId, Projection.HeadName);
            RequireShader(MonoShader, Projection.MonoPathId, Projection.MonoName);
            var contract = OriginalSelection.Contracts.Single();
            contract.CurrentUrpForward.Validate(contract, null);
            foreach (var name in contract.Buffers.Select(bank => bank.Name).Concat(Projection.Mono.Proof.Banks.Select(plan => plan.BindingName)))
                if (!Source.GetConstantBuffer(name).Equals(default(GraphicsBufferHandle))
                    || !Owner.Source.GetConstantBuffer(name).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Retained current cannot replace an authored native/alias buffer override.");
        }
        private HashSet<int> provedUnconsumedVertexChannels;
        // Exact compiled-stage evidence shared by the head and mono retained color
        // projections. A missing mesh channel is unobservable only when both
        // projections prove its components reach no output or consumed input.
        internal bool IsProvedUnconsumedVertexChannel(int channel)
        {
            if (provedUnconsumedVertexChannels == null)
            {
                provedUnconsumedVertexChannels = new HashSet<int>();
                var states = OriginalSelection.Contracts[0].CurrentUrpForward?.States;
                if (states != null)
                {
                    var head = PreviewMonoShaderContract.ReadCurrentForwardUnconsumedChannels(
                        Projection.Head.PrivateTree, states, Projection.Head.Proof.SourceVersion);
                    var mono = PreviewMonoShaderContract.ReadCurrentForwardUnconsumedChannels(
                        Projection.Mono.Proof.CopyPrivateTree(), states, Projection.Head.Proof.SourceVersion);
                    if (head != null && mono != null)
                        foreach (int key in head.Keys)
                            if (mono.ContainsKey(key)) provedUnconsumedVertexChannels.Add(key);
                }
            }
            return provedUnconsumedVertexChannels.Contains(channel);
        }
        private void RequireShader(Shader shader, long id, string name)
        {
            if (!shader || !shader.isSupported || shader.name != name || shader.passCount != 1 || shader.subshaderCount != 1
                || shader.GetPassCountInSubshader(0) != 1 || Owner.Bundle.Get(Owner.Prepared.ShaderMemberId, id) != shader
                || shader.FindPassTagValue(0, 0, new ShaderTagId("LightMode")) != new ShaderTagId(PreparedRetainedStockCameraShader.ColorPassTag))
                throw new NotSupportedException("Retained current execution lost its exact addressed sole private color pass.");
        }
        internal PreviewMonoShaderContract ForCamera(Camera camera, bool mono)
        {
            Validate(); var contract = OriginalSelection.Contracts.Single();
            if (mono)
            {
                if (!Owner.Bundle.TryGetMonoCameraCompanion(Owner.Source, out var companion, out var reason)) throw new NotSupportedException(reason);
                contract = contract.ForPreparedMonoCamera(companion.AcceptHeadRole(OriginalSelection).ForCamera(camera));
            }
            var color = Association == null ? null : Source.HasProperty("_Color")
                ? PreviewMaterialColorCopy.Borrow(Owner.Source, Source) : PreviewMaterialColorCopy.BorrowUnchanged(Owner.Source, Source);
            return contract.ForRetainedCurrent(this, camera, mono, color);
        }
        internal bool CanUseOwnedColor()
        {
            var ids = Enumerable.Range(0, OriginalShader.GetPropertyCount()).Where(index => OriginalShader.GetPropertyName(index) == "_Color").ToArray();
            if (ids.Length == 0 && !OriginalSelection.Contracts[0].Buffers.Any(bank => bank.Fields.Any(field => field.Name == "_Color"))
                && !OriginalSelection.Contracts[0].Textures.Any(texture => texture.Name == "_Color")
                && !OriginalSelection.Contracts[0].StateProperties.Contains("_Color")) return false;
            if (ids.Length != 1 || OriginalShader.GetPropertyType(ids[0]) != ShaderPropertyType.Color
                && OriginalShader.GetPropertyType(ids[0]) != ShaderPropertyType.Vector)
                throw new NotSupportedException("Retained current tint requires the exact unique native Color/Vector _Color property.");
            return true;
        }
        internal void ValidateLiveSelection()
        {
            if (!Source || Source.shader != OriginalShader || Source.enableInstancing || !Owner.Source || Owner.Source.shader != OriginalShader)
                throw new NotSupportedException("Retained current source lost its original non-instanced Material identity.");
            var selection = OriginalSelection.Contracts[0].MaterialPassSelection;
            selection.Validate(Owner.Source);
            foreach (var state in selection.States)
            {
                var keyword = OriginalShader.keywordSpace.FindKeyword(state.Key);
                bool active = keyword.isOverridable && Shader.IsKeywordEnabled(state.Key) || Source.IsKeywordEnabled(keyword);
                if (active != state.Value) throw new NotSupportedException("Retained current caller changed an admitted authored feature.");
            }
        }
    }
}
