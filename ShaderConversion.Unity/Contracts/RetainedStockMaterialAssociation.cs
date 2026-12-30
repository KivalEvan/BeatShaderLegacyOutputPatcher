using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class LoadedCurrentUrpForwardBundle
    {
        private readonly Dictionary<Material, RetainedStockMaterialAssociation> retainedStockCopies
            = new Dictionary<Material, RetainedStockMaterialAssociation>();

        private IDisposable RetainStockMaterialCopy(Material original, Material copy)
        {
            if (retainedStockCopies.ContainsKey(original))
                throw new ArgumentException("A retained stock copy must name its exact addressed original, not another clone.");
            var shader = original.shader;
            if (!shader || !ShaderReports.TryGetValue(shader, out var report)
                || !Prepared.RetainedStockCameraShaders.TryGetValue(report, out var prepared) || prepared.AddressedMaterialIds == null
                || !TryGetRetainedStockCameraShader(shader, out var owner)) return null;

            var ids = prepared.AddressedMaterialIds;
            int matches = 0;
            long sourceId = 0;
            bool addressedCopy = false;
            for (int i = 0; i < ids.Count; i++)
            {
                var addressed = Get(report.SerializedFile, ids[i]);
                if (addressed == original) { matches++; sourceId = ids[i]; }
                if (addressed == copy) addressedCopy = true;
            }
            if (matches != 1)
                throw new ArgumentException("A retained stock copy requires its exact addressed original Material.");
            if (addressedCopy || ContainsPreparedMaterial(copy))
                throw new InvalidOperationException("The caller stock copy already has a prepared or addressed Material owner.");
            var association = new RetainedStockMaterialAssociation(this, owner, sourceId, original, copy,
                () => retainedStockCopies.Remove(copy));
            retainedStockCopies.Add(copy, association); return association;
        }
    }

    // The existing consumer calls this boundary immediately after new Material(original).
    // It grants only copy provenance; camera inputs and per-view scheduling keep their own owners.
    internal sealed class RetainedStockMaterialAssociation : IDisposable
    {
        internal readonly LoadedRetainedStockCameraShader Owner;
        internal readonly Material Original, Copy;
        internal readonly PreviewMaterialColorCopy Witness;
        private readonly LoadedCurrentUrpForwardBundle bundle;
        private readonly long materialId;
        private readonly Shader shader;
        private readonly Action remove;
        private readonly int thread = System.Threading.Thread.CurrentThread.ManagedThreadId;
        private int users;
        private bool disposed;

        internal RetainedStockMaterialAssociation(LoadedCurrentUrpForwardBundle bundle, LoadedRetainedStockCameraShader owner,
            long materialId, Material original, Material copy, Action remove)
        {
            this.bundle = bundle; Owner = owner; this.materialId = materialId;
            Original = original; Copy = copy; this.remove = remove; shader = owner.OriginalShader;
            ValidateLive();
            Witness = original.HasProperty("_Color") ? PreviewMaterialColorCopy.Borrow(original, copy)
                : PreviewMaterialColorCopy.BorrowUnchanged(original, copy);
            if (original.HasProperty("_Color") && !Same(original.GetColor("_Color"), copy.GetColor("_Color")))
                throw new NotSupportedException("Associate the actual new retained stock Material copy before recoloring it.");
            Validate();
        }
        internal void ValidateLive()
        {
            CheckThread();
            if (disposed) throw new ObjectDisposedException(nameof(RetainedStockMaterialAssociation));
            if (!Original || !Copy || !shader || Original == Copy || Original.shader != shader || Copy.shader != shader
                || bundle.Get(Owner.Report.SerializedFile, materialId) != Original
                || bundle.Get(Owner.Report.SerializedFile, Owner.Report.ShaderPathId) != shader)
                throw new NotSupportedException("Retained stock copy lost its exact addressed source/copy/Shader getters.");
        }
        internal void Validate()
        {
            ValidateLive(); Owner.Validate();
            if (Owner.PreparedShader.AddressedMaterialIds == null || !ReferenceEquals(Owner.PreparedShader.Report, Owner.Report)
                || !Owner.PreparedShader.AddressedMaterialIds.Contains(materialId))
                throw new NotSupportedException("Retained stock copy lost its exact prepared stock family.");
            Witness.Validate();
        }
        internal void Retain() { Validate(); users = checked(users + 1); }
        internal void Release()
        {
            CheckThread();
            if (users == 0) throw new InvalidOperationException("Retained stock Material receipt released twice.");
            users--;
        }
        public void Dispose()
        {
            CheckThread();
            if (disposed) return;
            if (users != 0)
                throw new InvalidOperationException("Retained stock copies remain borrowed through all-view executed-fence cleanup.");
            remove(); disposed = true;
        }
        private void CheckThread()
        {
            if (System.Threading.Thread.CurrentThread.ManagedThreadId != thread)
                throw new InvalidOperationException("Use retained stock Material receipts on their creating Unity thread.");
        }
        [StructLayout(LayoutKind.Explicit)] private struct Word { [FieldOffset(0)] internal float Value; [FieldOffset(0)] internal int Bits; }
        private static bool Same(float first, float second) => new Word { Value = first }.Bits == new Word { Value = second }.Bits;
        private static bool Same(Color first, Color second) => Same(first.r, second.r) && Same(first.g, second.g) && Same(first.b, second.b) && Same(first.a, second.a);
    }
}
