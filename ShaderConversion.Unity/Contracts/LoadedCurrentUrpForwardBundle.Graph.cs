using System;
using System.Collections.Generic;
using UnityEngine;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    public sealed partial class LoadedCurrentUrpForwardBundle
    {
        private readonly OriginalContentLease graphLease;
        private IDisposable graphBindingBorrow;
        private int graphUsers;
        private int graphRetirements;
        private bool graphBindingDisposed;

        /// <summary>Binds original and prepared Shader identities from the exact live prepared graph lease.</summary>
        /// <remarks>Dispose after every root, view and deferred registration cleanup drains. The caller still owns the
        /// lease; this binding and each active root retain its native objects through the existing release barrier.</remarks>
        public static LoadedCurrentUrpForwardBundle BindGraph(PreparedCurrentUrpForwardBundle prepared, OriginalContentLease lease)
        {
            if (prepared?.GraphContentPlan == null || lease == null || !lease.IsLoaded
                || !lease.OwnsPreparedGraphPlan(prepared.GraphContentPlan, prepared.Source))
                throw new ArgumentException("Bind the exact live prepared graph lease and source receipt.");
            return BindGraphCore(prepared, lease, null);
        }

        /// <summary>Binds a distinct capture-load derivative; original report associations are source lineage, not loaded payload claims.</summary>
        public static LoadedCurrentUrpForwardBundle BindGraph(PreparedCurrentUrpForwardBundle prepared,
            OriginalPreparedGraphCaptureLoadPlan captureLoadPlan, OriginalContentLease lease)
        {
            if (prepared?.GraphContentPlan == null || captureLoadPlan == null
                || !ReferenceEquals(captureLoadPlan.Source, prepared.GraphContentPlan) || lease == null || !lease.IsLoaded
                || !lease.OwnsPreparedGraphPlan(captureLoadPlan, prepared.Source))
                throw new ArgumentException("Bind the exact capture-load derivative, prepared predecessor and live derivative lease.");
            return BindGraphCore(prepared, lease, captureLoadPlan);
        }

        private static LoadedCurrentUrpForwardBundle BindGraphCore(PreparedCurrentUrpForwardBundle prepared,
            OriginalContentLease lease, OriginalPreparedGraphCaptureLoadPlan captureLoadPlan)
        {
            var borrow = captureLoadPlan == null ? lease.BorrowPreparedGraphObjects(prepared.GraphContentPlan, prepared.Source)
                : lease.BorrowPreparedGraphObjects(captureLoadPlan, prepared.Source);
            try
            {
                var shaders = new Dictionary<Shader, ShaderConversionReport>();
                foreach (var report in prepared.Source.NativeReports)
                {
                    var identity = prepared.Source.Shader(report);
                    var shader = lease.GetObject(identity.MemberId, identity.PathId) as Shader;
                    if (!shader) throw new InvalidOperationException("A retained original graph Shader has no exact live native object.");
                    shaders.Add(shader, report);
                }
                var result = new LoadedCurrentUrpForwardBundle(prepared, shaders, new Dictionary<string, Object>(),
                    new Dictionary<string, Texture2D>(), lease, captureLoadPlan) { graphBindingBorrow = borrow };
                return result;
            }
            catch { borrow.Dispose(); throw; }
        }

        internal string ShaderMemberId(ShaderConversionReport report) => Prepared.Source.Shader(report).MemberId;
        internal bool NativeObjectsAvailable => !graphBindingDisposed && (graphLease == null || graphLease.IsLoaded);

        private void RequireNativeObjectsAvailable()
        {
            if (!NativeObjectsAvailable)
                throw new InvalidOperationException("The prepared graph source is closing or disposed; retire its registrations before releasing native objects.");
        }

        internal IDisposable BeginNativeRetirement()
        {
            CheckOwnerThread();
            if (graphLease == null) return null;
            if (graphBindingDisposed || graphBindingBorrow == null)
                throw new ObjectDisposedException(nameof(LoadedCurrentUrpForwardBundle));
            graphRetirements = checked(graphRetirements + 1);
            return new GraphRetirement(this);
        }

        internal IDisposable BorrowNativeObjects()
        {
            CheckOwnerThread(); RequireNativeObjectsAvailable();
            if (graphLease == null) return null;
            var borrow = CaptureLoadPlan == null ? graphLease.BorrowPreparedGraphObjects(Prepared.GraphContentPlan, Prepared.Source)
                : graphLease.BorrowPreparedGraphObjects(CaptureLoadPlan, Prepared.Source);
            graphUsers = checked(graphUsers + 1);
            return new GraphUse(this, borrow);
        }

        /// <summary>Releases this graph binding after all registrations and views have drained; standalone bindings own no native lease.</summary>
        public void Dispose()
        {
            CheckOwnerThread();
            if (graphLease == null || graphBindingDisposed) return;
            if (graphUsers != 0 || graphRetirements != 0) throw new InvalidOperationException("Retire all graph roots, views and deferred cleanup before disposing their loaded binding.");
            if (stableStockParticles != null && !stableStockParticles.IsRetired)
                throw new InvalidOperationException("Retire the stable stock particle Material set before releasing its loaded graph.");
            graphBindingBorrow.Dispose(); graphBindingBorrow = null;
            graphBindingDisposed = true;
            captureVertexInputs.Dispose();
        }

        private sealed class GraphRetirement : IDisposable
        {
            private LoadedCurrentUrpForwardBundle owner;
            internal GraphRetirement(LoadedCurrentUrpForwardBundle owner) { this.owner = owner; }
            public void Dispose()
            {
                if (owner == null) return;
                owner.CheckOwnerThread(); owner.graphRetirements--; owner = null;
            }
        }

        private sealed class GraphUse : IDisposable
        {
            private LoadedCurrentUrpForwardBundle owner;
            private IDisposable borrow;
            internal GraphUse(LoadedCurrentUrpForwardBundle owner, IDisposable borrow) { this.owner = owner; this.borrow = borrow; }
            public void Dispose()
            {
                if (owner == null) return;
                owner.CheckOwnerThread();
                borrow.Dispose();
                owner.graphUsers--; owner = null; borrow = null;
            }
        }
    }
}
