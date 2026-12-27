using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.OriginalDependencies;
using UnityEngine;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>A private camera execution projection alongside a retained complete original content plan.</summary>
    /// <remarks>Load this plan as a second controlled lease. Its original-object copies are never substituted into the
    /// source scene. The source lease keeps original Materials, Shaders, caster and other-role receipts unchanged.</remarks>
    public sealed class OriginalCurrentUrpForwardPreviewPlan
    {
        internal readonly OriginalContentPlanData Data, SourceData;
        internal readonly PreviewCurrentUrpForwardArtifact Artifact;
        internal readonly string MemberId;
        private OriginalCurrentUrpForwardPreviewPlan(OriginalContentPlanData data, OriginalContentPlanData source,
            PreviewCurrentUrpForwardArtifact artifact, string memberId)
        { Data=data; SourceData=source; Artifact=artifact; MemberId=memberId; }
        /// <summary>Always false; current camera adaptation does not admit the original native contract.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Exact private camera archive hash.</summary>
        public string ConsumerSha256 => Data.ConsumerSha256;
        /// <summary>Hash of the unchanged required shared dependency projection.</summary>
        public string SharedSha256 => Data.SharedSha256;
        /// <summary>Returns caller-owned private consumer bytes without changing this plan.</summary>
        public byte[] CopyConsumerArtifactBytes() => (byte[])Data.ConsumerBytes.Clone();
        /// <summary>Returns caller-owned unchanged shared dependency bytes.</summary>
        public byte[] CopySharedArtifactBytes() => (byte[])Data.SharedBytes.Clone();
        /// <summary>Creates a current camera projection from a complete retained source plan.</summary>
        public static OriginalCurrentUrpForwardPreviewPlan Create(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, ShaderConversionReport report, int passIndex=0)
        {
            if(source==null||graph==null||report==null) throw new ArgumentNullException();
            if(source.Data.ConsumerSha256!=PreviewCameraCaptureArtifact.Hash(graph.ConsumerArtifactBytes)
                || source.OriginalFullSharedSha256!=PreviewCameraCaptureArtifact.Hash(graph.SharedArtifactBytes)
                || !graph.Shaders.Any(shader=>ReferenceEquals(shader.Report,report)))
                throw new ArgumentException("Current forward requires the exact retained graph/source/report association.");
            return CreateCore(source.Data,report,passIndex);
        }
        /// <summary>Creates a separate camera projection while preserving an existing original-depth plan and its source objects.</summary>
        /// <remarks>The caller loads the depth plan separately, then supplies that original lease and its exact owned preview root.</remarks>
        public static OriginalCurrentUrpForwardPreviewPlan Create(OriginalOpaqueDepthPreviewPlan source,
            ShaderConversionReport report, int passIndex=0)
        {
            if(source==null||report==null) throw new ArgumentNullException();
            if(source.SourceShaderPathId!=report.ShaderPathId) throw new ArgumentException("Forward/depth original Shader owners differ.");
            return CreateCore(source.Data,report,passIndex);
        }
        private static OriginalCurrentUrpForwardPreviewPlan CreateCore(OriginalContentPlanData source, ShaderConversionReport report, int passIndex)
        {
            var member=source.Members.Single(item=>item.Serialized&&item.Name==report.SerializedFile&&item.Role==OriginalArchiveRole.Consumer
                && item.Objects.TryGetValue(report.ShaderPathId,out int type)&&type==(int)AssetClassID.Shader);
            var artifact=PreviewCurrentUrpForwardArtifact.Create(source.ConsumerBytes,report,passIndex);
            var raw=OriginalContentArchive.Read(artifact.Snapshot,256*1024*1024,4096,false);
            var members=source.Members.Select(item=>new OriginalContentLoadPlan.Member {
                Id=item.Id,Name=item.Name,Role=item.Role,Serialized=item.Serialized,
                Bytes=item.Id==member.Id?(ulong)raw.Single(value=>value.Name==item.Name).Bytes.Length:item.Bytes,
                Objects=item.Objects==null?null:item.Objects.Concat(item.Id==member.Id
                    ?new[]{new KeyValuePair<long,int>(artifact.PrivateShaderPathId,(int)AssetClassID.Shader)}
                    :Array.Empty<KeyValuePair<long,int>>()).ToDictionary(pair=>pair.Key,pair=>pair.Value),
                Dependencies=(string[])item.Dependencies.Clone() }).ToArray();
            var data=new OriginalContentPlanData(artifact.Snapshot,(byte[])source.SharedBytes.Clone(),members,
                artifact.Sha256,source.SharedSha256,source.SharedPrefix,source.ConsumerPrefix,source.ConsumerMemberId,
                source.ContainerAddress,source.PrefabPathId,source.StreamReads);
            return new OriginalCurrentUrpForwardPreviewPlan(data,source,artifact,member.Id);
        }
        internal Func<long,UnityEngine.Object> Getter(OriginalContentLease source, OriginalContentLease projection)
        {
            RequireLeases(source,projection);
            return id=> { RequireLeases(source,projection); return id==Artifact.PrivateShaderPathId
                ? projection.GetObject(MemberId,id):source.GetObject(MemberId,id); };
        }
        internal void RequireLeases(OriginalContentLease source, OriginalContentLease projection)
        {
            if(source==null||projection==null||ReferenceEquals(source,projection)||!source.OwnsCurrentForwardPlan(this,false)
                ||!projection.OwnsCurrentForwardPlan(this,true)||!source.IsLoaded||!projection.IsLoaded)
                throw new InvalidOperationException("Current forward requires both exact live original and private projection leases.");
        }
        /// <summary>Registers the explicit current-engine camera role on an existing original static preview root.</summary>
        /// <param name="runtime">Attached diagnostic paired-camera runtime.</param>
        /// <param name="source">Original plan lease, still owned by the caller and retained for any original roles.</param>
        /// <param name="projection">Exclusively transferred private projection lease. This owner releases it after registration drain.</param>
        /// <param name="root">Borrowed complete static scene root using original lease Materials and meshes.</param>
        /// <param name="materialPathId">Exact original member-local Material ID selected by this root.</param>
        /// <returns>A used registration owner; Dispose then PumpCleanup until IsReleased before releasing the borrowed root.</returns>
        /// <remarks>Original lease early Release remains deferred by a borrow until the private lease has actually unloaded.
        /// Shadows additionally require this renderer's existing exact original-depth producer and genuine current collector.
        /// With actual shadows disabled, the adapted shader executes no shadow resource read.</remarks>
        public PreviewCurrentUrpForwardOwner Register(PreviewMonoShaderRuntime runtime, OriginalContentLease source,
            OriginalContentLease projection, GameObject root, long materialPathId)
            => PreviewCurrentUrpForwardOwner.Create(this,runtime,source,projection,root,materialPathId);
    }

    /// <summary>Ordered ownership of one current-forward registration and its separate original/private content leases.</summary>
    public sealed class PreviewCurrentUrpForwardOwner : IDisposable
    {
        private readonly PreviewMonoShaderRuntime runtime;
        private readonly OriginalContentLease source, projection;
        private PreviewCurrentUrpForwardArtifact artifact;
        private IDisposable sourceBorrow, projectionBorrow;
        private PreviewMonoShaderRegistration registration;
        private bool retired, released, releasingProjection;
        private PreviewCurrentUrpForwardOwner(PreviewMonoShaderRuntime runtime,OriginalContentLease source,OriginalContentLease projection)
        {this.runtime=runtime;this.source=source;this.projection=projection;}
        internal static PreviewCurrentUrpForwardOwner Create(OriginalCurrentUrpForwardPreviewPlan plan,PreviewMonoShaderRuntime runtime,
            OriginalContentLease source,OriginalContentLease projection,GameObject root,long materialId)
        {
            if(runtime==null||!root)throw new ArgumentNullException();plan.RequireLeases(source,projection);
            var owner=new PreviewCurrentUrpForwardOwner(runtime,source,projection) {artifact=plan.Artifact};
            // The runtime keeps this owner reachable even if construction fails after acquiring native resources.
            runtime.RetainCurrentForwardOwner(owner);
            try
            {
                owner.sourceBorrow=source.BorrowCurrentForwardObjects(plan,false);
                owner.projectionBorrow=projection.BorrowCurrentForwardObjects(plan,true);
                var getter=plan.Getter(source,projection);var material=getter(materialId) as Material;
                if(!material)throw new NotSupportedException("Current forward original Material owning getter is unavailable.");
                var passes=plan.Artifact.ReadMaterialFamily().Resolve(material,materialId,getter);
                owner.registration=runtime.RegisterCurrentUrpForwardPreview(root,new Dictionary<Material,PreviewMaterialPassSet>{{material,passes}});
                return owner;
            }
            catch {owner.retired=true;throw;}
        }
        /// <summary>True only after registration, private content lease and original borrow have drained.</summary>
        public bool IsReleased=>released;
        /// <summary>Allocation-free snapshot of the current camera registration and lease states.</summary>
        public readonly struct Observation
        {
            /// <summary>Whether the controlled camera registration is ready.</summary>
            public bool RegistrationReady { get; }
            /// <summary>The current registration failure, if any.</summary>
            public string RegistrationError { get; }
            /// <summary>Distinct camera frames bound by this registration.</summary>
            public int BoundFrameCount { get; }
            /// <summary>Material bindings owned by this registration.</summary>
            public int AppliedMaterialCount { get; }
            /// <summary>Renderers owned by this registration.</summary>
            public int LegacyPassRendererCount { get; }
            private readonly OriginalContentLeaseState originalLease, projectionLease;
            private readonly bool released;

            internal Observation(PreviewCurrentUrpForwardOwner owner)
            {
                var registration = owner.registration;
                RegistrationReady = registration?.IsReady == true;
                RegistrationError = registration?.Error;
                BoundFrameCount = registration?.BoundFrameCount ?? 0;
                AppliedMaterialCount = registration?.AppliedMaterialCount ?? 0;
                LegacyPassRendererCount = registration?.LegacyPassRendererCount ?? 0;
                originalLease = owner.source.State;
                projectionLease = owner.projection.State;
                released = owner.released;
            }

            /// <summary>Materializes the captured values in the current-forward diagnostics format.</summary>
            public IReadOnlyDictionary<string, object> GetDiagnostics() => new Dictionary<string, object>
            {
                ["RegistrationReady"] = RegistrationReady, ["RegistrationError"] = RegistrationError,
                ["BoundFrameCount"] = BoundFrameCount, ["AppliedMaterialCount"] = AppliedMaterialCount,
                ["LegacyPassRendererCount"] = LegacyPassRendererCount,
                ["OriginalLease"] = originalLease.ToString(), ["ProjectionLease"] = projectionLease.ToString(),
                ["CameraOnly"] = true, ["SourceObjectsReplaced"] = false, ["Released"] = released
            };
        }

        /// <summary>Captures current registration and lease states on the owning thread.</summary>
        public Observation CaptureObservation() => new Observation(this);

        /// <summary>Current registration status and explicit camera-only role scope.</summary>
        public IReadOnlyDictionary<string, object> GetDiagnostics() => CaptureObservation().GetDiagnostics();
        /// <summary>Requests camera retirement. Keep pumping the runtime and OriginalContentLoader until IsReleased.</summary>
        public void Dispose(){if(retired)return;retired=true;registration?.Dispose();}
        internal void PumpCleanup()
        {
            if(released)return;
            if(!source.IsLoaded||!projection.IsLoaded)Dispose();
            if(!retired||registration!=null&&!registration.IsReleased||runtime.HasCurrentForwardResources(artifact))return;
            if(!releasingProjection){projectionBorrow?.Dispose();projectionBorrow=null;projection.Release();releasingProjection=true;}
            if(!projection.IsReleased)return;
            sourceBorrow?.Dispose();sourceBorrow=null;released=true;
        }
    }
}
