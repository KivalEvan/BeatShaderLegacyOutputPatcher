using System;
using UnityEngine;

namespace ShaderConversion.Unity
{
    internal sealed class OrdinaryOptionalAudioMaterialCopy : IDisposable
    {
        private readonly PreviewMaterialColorCopy witness;
        private readonly Action remove;
        private readonly int thread = System.Threading.Thread.CurrentThread.ManagedThreadId;
        private int users;
        private bool disposed;

        internal OrdinaryOptionalAudioMaterialCopy(Material original, Material copy, Action remove)
        {
            this.remove = remove;
            HasTint = original.HasProperty("_Color");
            witness = HasTint ? PreviewMaterialColorCopy.Borrow(original, copy) : PreviewMaterialColorCopy.BorrowUnchanged(original, copy);
        }

        internal Material Original => witness.Original;
        internal Material Copy => witness.Material;
        internal bool HasTint { get; }

        internal void Validate()
        {
            if (disposed) throw new ObjectDisposedException(nameof(OrdinaryOptionalAudioMaterialCopy));
            witness.Validate();
        }

        internal void Retain() => users = checked(users + 1);
        internal void Release() => users--;

        public void Dispose()
        {
            if (thread != System.Threading.Thread.CurrentThread.ManagedThreadId)
                throw new InvalidOperationException("Use ordinary AudioLink consumer material associations on their creating thread.");
            if (disposed) return;
            if (users != 0) throw new InvalidOperationException("An ordinary AudioLink renderer still uses this consumer Material copy.");
            remove();
            disposed = true;
        }
    }
}
