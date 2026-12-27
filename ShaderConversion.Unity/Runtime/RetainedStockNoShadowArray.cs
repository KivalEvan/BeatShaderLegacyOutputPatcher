using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class LoadedCurrentUrpForwardBundle
    {
        /// <summary>Checks a loaded, addressed material before grouping stock mesh draws that share a capture.</summary>
        /// <remarks>Call on the owner thread during preparation. This checks only the programs' shadow
        /// requirements. Renderer ownership, complete arrays and active camera checks still apply.</remarks>
        public bool HasShadowlessStockPrograms(Material material)
        {
            CheckOwnerThread();
            RequireNativeObjectsAvailable();
            if (!material || !TryGetRetainedStockCameraShader(material.shader, out var shader)
                || StockNoShadowMaterialOwner(material, shader) == null) return false;
            var proof = StockNoShadowProgram(shader.PreparedShader);
            return proof.CastingAbsent && proof.ReceivingAbsent;
        }

        private readonly Dictionary<PreparedRetainedStockCameraShader, PreparedStockNoShadowProof> stockNoShadowPrograms
            = new Dictionary<PreparedRetainedStockCameraShader, PreparedStockNoShadowProof>();
        private readonly Dictionary<ShaderConversionReport, IReadOnlyDictionary<Material, PreparedMaterialSourceOwner>> stockNoShadowOwners
            = new Dictionary<ShaderConversionReport, IReadOnlyDictionary<Material, PreparedMaterialSourceOwner>>();

        internal PreparedStockNoShadowProof StockNoShadowProgram(PreparedRetainedStockCameraShader shader)
        {
            CheckOwnerThread();
            if (!stockNoShadowPrograms.TryGetValue(shader, out var proof))
            {
                proof = PreviewMonoShaderContract.ReadStockNoShadowProof(Prepared.Source.Archive(shader.Report).NativeInput.Archive, shader);
                stockNoShadowPrograms.Add(shader, proof);
            }
            return proof;
        }
        internal PreparedMaterialSourceOwner StockNoShadowMaterialOwner(Material original, LoadedRetainedStockCameraShader shader)
        {
            CheckOwnerThread(); var report = shader.Report;
            if (!stockNoShadowOwners.TryGetValue(report, out var owners))
            {
                var resolved = new Dictionary<Material, PreparedMaterialSourceOwner>();
                foreach (var owner in Prepared.Source.NativeMaterialOwners(report))
                {
                    var material = Get(owner.Material.MemberId, owner.Material.PathId) as Material;
                    if (!material || material.shader != shader.OriginalShader || !ReferenceEquals(owner.Report, report)
                        || Get(owner.Shader.MemberId, owner.Shader.PathId) != shader.OriginalShader || resolved.ContainsKey(material))
                        throw new NotSupportedException("No-shadow source inventory has an ambiguous native Material/Shader/report getter association.");
                    resolved.Add(material, owner);
                }
                owners = resolved; stockNoShadowOwners.Add(report, owners);
            }
            return original && owners.TryGetValue(original, out var selected) ? selected : null;
        }
        internal IEnumerable<IReadOnlyDictionary<string, object>> StockNoShadowProgramEvidence()
            => stockNoShadowPrograms.Values.Select(proof => proof.Evidence());
    }

    internal sealed class RetainedStockNoShadowUse
    {
        private readonly LoadedCurrentUrpForwardBundle bundle;
        private readonly RetainedStockMaterialUse use;
        private readonly PreviewMaterialColorCopy callerCopy;
        private readonly Material original;
        private readonly PreparedMaterialSourceOwner owner;
        private readonly int originalLod, privateLod, globalLod;
        internal readonly PreparedStockNoShadowProof Program;
        internal readonly string Rejection;
        internal bool CastingAbsent => Rejection == null && Program.CastingAbsent;
        internal bool ReceivingAbsent => Rejection == null && Program.ReceivingAbsent;
        internal RetainedStockNoShadowUse(RetainedStockRootPlan plan, RetainedStockMaterialUse use)
        {
            bundle = plan.SourceBundle; this.use = use;
            try
            {
                if (bundle == null || use.Current != null || use.Shader == null
                    || (use.Shader.PreparedShader.Role != RetainedStockCameraShaderRole.OrdinaryCamera
                        && (use.Shader.PreparedShader.Role != RetainedStockCameraShaderRole.PreparedNamedCapture
                            || use.CaptureOwner == null || use.CaptureOwner.Source != use.Source)))
                    throw new NotSupportedException("This array slot has no ordinary stock or addressed capture shadow proof.");
                if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Direct3D11)
                    throw new NotSupportedException("The no-shadow executable certificate is for the actual D3D11 backend only.");
                use.Validate();
                originalLod = use.Shader.OriginalShader.maximumLOD; privateLod = use.Shader.PrivateShader.maximumLOD;
                globalLod = Shader.globalMaximumLOD;
                if (plan.ShadowCallerCopies.TryGetValue(use.Source, out var capturedCopy)) callerCopy = capturedCopy;
                if (callerCopy != null)
                {
                    if (!ReferenceEquals(callerCopy.Material, use.Source))
                        throw new NotSupportedException("No-shadow caller-copy witness is attached to another actual Material.");
                    callerCopy.Validate();
                }
                original = callerCopy?.Original ?? use.Source;
                owner = bundle.StockNoShadowMaterialOwner(original, use.Shader);
                if (owner == null)
                    throw new NotSupportedException("No exact addressed Material owner or supplied creation-boundary caller-copy witness exists for this actual stock source.");
                Program = bundle.StockNoShadowProgram(use.Shader.PreparedShader);
                ValidateLive();
            }
            catch (Exception error) when (error is NotSupportedException || error is System.IO.InvalidDataException)
            { Rejection = error.Message; }
        }
        internal void ValidateLive()
        {
            // Whole compatible-program coverage is immutable. Recheck live identity/lifetime only,
            // not Material properties, complete arrays, bytecode or feature inventories here.
            if (Rejection != null) return;
            if (!use.Source || !original || !use.Shader.OriginalShader || !use.Shader.PrivateShader
                || use.Source.shader != use.Shader.OriginalShader || original.shader != use.Shader.OriginalShader
                || !use.Shader.OriginalShader.isSupported || !use.Shader.PrivateShader.isSupported
                || use.Shader.OriginalShader.maximumLOD != originalLod || use.Shader.PrivateShader.maximumLOD != privateLod
                || Shader.globalMaximumLOD != globalLod
                || !ReferenceEquals(Program.Shader, use.Shader.PreparedShader)
                || !ReferenceEquals(owner.Report, use.Shader.Report)
                || bundle.Get(owner.Material.MemberId, owner.Material.PathId) != original
                || bundle.Get(owner.Shader.MemberId, owner.Shader.PathId) != use.Shader.OriginalShader
                || callerCopy != null && (!ReferenceEquals(callerCopy.Material, use.Source) || !ReferenceEquals(callerCopy.Original, original)))
                throw new NotSupportedException("The admitted no-shadow stock Material/Shader/member/caller-copy/LOD owner changed or retired.");
        }
        internal IReadOnlyDictionary<string, object> Evidence(int slot) => new Dictionary<string, object> {
            ["Slot"] = slot, ["MaterialId"] = use.Source ? use.Source.GetInstanceID() : 0,
            ["OriginalMaterialId"] = original ? original.GetInstanceID() : 0,
            ["OriginalShaderId"] = use.Shader != null && use.Shader.OriginalShader ? use.Shader.OriginalShader.GetInstanceID() : 0,
            ["PrivateShaderId"] = use.Shader != null && use.Shader.PrivateShader ? use.Shader.PrivateShader.GetInstanceID() : 0,
            ["PrivateShaderPathId"] = use.Shader?.PreparedShader.PrivateShaderPathId,
            ["NativeGetterAndPassCheckedAtAdmission"] = Rejection == null,
            ["OriginalMaximumLod"] = originalLod, ["PrivateMaximumLod"] = privateLod, ["GlobalMaximumLod"] = globalLod,
            ["Role"] = use.Current != null ? "Current" : use.Shader?.PreparedShader.Role.ToString(),
            ["SerializedFile"] = use.Shader?.Report.SerializedFile, ["ShaderPathId"] = use.Shader?.Report.ShaderPathId,
            ["MaterialMemberId"] = owner?.Material.MemberId, ["MaterialPathId"] = owner?.Material.PathId,
            ["ShaderMemberId"] = owner?.Shader.MemberId, ["SourceShaderSha256"] = Program?.Shader.SourceShaderSha256,
            ["NativeLoadSha256"] = bundle?.NativeLoadSha256, ["CreationBoundaryCallerCopy"] = callerCopy != null,
            ["CastingAbsent"] = CastingAbsent, ["ReceivingAbsent"] = ReceivingAbsent,
            ["BindingRejection"] = Rejection, ["CastingRejection"] = Program?.CastingRejection,
            ["ReceivingRejection"] = Program?.ReceivingRejection };
    }

    // One actual captured complete renderer array; repeated slots retain their own evidence rows.
    internal sealed class RetainedStockNoShadowArray
    {
        private readonly Renderer renderer;
        private readonly RetainedStockNoShadowUse[] unique;
        internal readonly bool CastingAbsent, ReceivingAbsent;
        internal readonly string CastingRejection, ReceivingRejection;
        internal readonly IReadOnlyDictionary<string, object> Evidence;
        internal RetainedStockNoShadowArray(Renderer renderer, Material[] complete, RetainedStockRootPlan plan)
        {
            this.renderer = renderer;
            var selected = new Dictionary<Material, RetainedStockNoShadowUse>(); var rows = new List<object>();
            bool casts = complete.Length != 0, receives = casts;
            for (int slot = 0; slot < complete.Length; slot++)
            {
                var material = complete[slot];
                if (!material || !plan.Materials.TryGetValue(material, out var use))
                {
                    string reason = "Complete stock slot " + slot + " has no independent original ordinary-stock use (null or another mapped owner).";
                    if (CastingRejection == null) CastingRejection = reason;
                    if (ReceivingRejection == null) ReceivingRejection = reason;
                    casts = receives = false;
                    rows.Add(new { Slot = slot, MaterialId = material ? material.GetInstanceID() : 0, Rejection = reason });
                    continue;
                }
                if (!selected.TryGetValue(material, out var proof)) selected.Add(material, proof = new RetainedStockNoShadowUse(plan, use));
                rows.Add(proof.Evidence(slot));
                if (!proof.CastingAbsent)
                { casts = false; if (CastingRejection == null) CastingRejection = "Slot " + slot + ": " + (proof.Rejection ?? proof.Program.CastingRejection); }
                if (!proof.ReceivingAbsent)
                { receives = false; if (ReceivingRejection == null) ReceivingRejection = "Slot " + slot + ": " + (proof.Rejection ?? proof.Program.ReceivingRejection); }
            }
            // SMRs restore the unmarked original array outside attached cameras. This
            // compatible-program proof does not yet own that additional execution domain.
            if (renderer is SkinnedMeshRenderer)
            {
                receives = false;
                if (ReceivingRejection == null) ReceivingRejection = "Skinned outside-camera restored original programs are not covered by the compatible-program receiver certificate.";
            }
            CastingAbsent = casts; ReceivingAbsent = receives; unique = selected.Values.ToArray();
            Evidence = new Dictionary<string, object> { ["RendererId"] = renderer.GetInstanceID(), ["RendererType"] = renderer.GetType().FullName, ["AdmissionFrame"] = Time.frameCount,
                ["AuthoredCasting"] = renderer.shadowCastingMode.ToString(), ["AuthoredReceives"] = renderer.receiveShadows,
                ["OutsideCameraOriginalProgramsCovered"] = !(renderer is SkinnedMeshRenderer), ["CompleteSlotCount"] = complete.Length, ["Slots"] = rows.ToArray(), ["CastingAbsent"] = casts, ["ReceivingAbsent"] = receives,
                ["CastingRejection"] = CastingRejection, ["ReceivingRejection"] = ReceivingRejection,
                ["SourceFlagsChanged"] = false, ["GrantsRendererAdmission"] = false };
        }
        internal void ValidateLive(Renderer actual)
        {
            if (!renderer || !ReferenceEquals(actual, renderer)) throw new NotSupportedException("A stock no-shadow array lost its exact live renderer owner.");
            if (CastingAbsent || ReceivingAbsent) foreach (var use in unique) use.ValidateLive();
        }
        internal string RejectionFor(bool casting, bool receives)
            => casting && !CastingAbsent ? CastingRejection : receives && !ReceivingAbsent ? ReceivingRejection : null;
    }
}
