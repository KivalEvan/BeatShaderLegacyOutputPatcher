using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace ShaderConversion.Unity
{
    // Created by the existing consumer callback immediately after new Material(original).
    // This receipt grants source-copy provenance only, never particle geometry or Shader support.
    internal sealed class ParticleTrailMaterialAssociation : IDisposable
    {
        internal readonly PreparedParticleTrailMaterial Owner;
        internal readonly Material Original, Copy;
        internal readonly PreviewMaterialColorCopy Witness;
        private readonly Shader shader;
        private readonly Action remove;
        private readonly int thread = System.Threading.Thread.CurrentThread.ManagedThreadId;
        private int users;
        private bool disposed;
        internal ParticleTrailMaterialAssociation(PreparedParticleTrailMaterial owner, Material original, Material copy, Action remove)
        {
            Owner = owner; Original = original; Copy = copy; this.remove = remove; shader = original.shader;
            Witness = original.HasProperty("_Color") ? PreviewMaterialColorCopy.Borrow(original, copy)
                : PreviewMaterialColorCopy.BorrowUnchanged(original, copy);
            if (original.HasProperty("_Color") && !Same(original.GetColor("_Color"), copy.GetColor("_Color")))
                throw new NotSupportedException("Associate the actual new particle trail Material copy before recoloring it.");
            Validate();
        }
        internal void ValidateLive()
        {
            if (System.Threading.Thread.CurrentThread.ManagedThreadId != thread) throw new InvalidOperationException("Use particle Material receipts on their creating Unity thread.");
            if (disposed) throw new ObjectDisposedException(nameof(ParticleTrailMaterialAssociation));
            if (!Original || !Copy || !shader || Original.shader != shader || Copy.shader != shader)
                throw new NotSupportedException("The particle trail copy lost its actual creation-boundary source identity.");
        }
        internal void Validate() { ValidateLive(); Witness.Validate(); }
        internal void Retain() { Validate(); users = checked(users + 1); }
        internal void Release()
        {
            if (System.Threading.Thread.CurrentThread.ManagedThreadId != thread) throw new InvalidOperationException("Release particle Material receipts on their creating Unity thread.");
            if (users == 0) throw new InvalidOperationException("Particle Material receipt released twice."); users--;
        }
        public void Dispose()
        {
            if (disposed) return;
            if (System.Threading.Thread.CurrentThread.ManagedThreadId != thread) throw new InvalidOperationException("Dispose particle Material receipts on their creating Unity thread.");
            if (users != 0) throw new InvalidOperationException("Particle Material copies remain borrowed through executed-fence retirement.");
            remove(); disposed = true;
        }
        [StructLayout(LayoutKind.Explicit)] private struct Word { [FieldOffset(0)] internal float Value; [FieldOffset(0)] internal int Bits; }
        private static bool Same(float first, float second) => new Word { Value = first }.Bits == new Word { Value = second }.Bits;
        private static bool Same(Color first, Color second) => Same(first.r, second.r) && Same(first.g, second.g) && Same(first.b, second.b) && Same(first.a, second.a);
    }
}
