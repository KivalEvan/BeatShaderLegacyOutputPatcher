using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    /// <summary>One map-owned projected Material per exact stored stock particle owner.</summary>
    /// <remarks>Use on the loaded graph's main thread. This set owns copies and their Shader borrows, not scene objects.</remarks>
    public sealed class PreparedStableStockParticleSet
    {
        internal sealed class Entry
        {
            internal Material Source, Copy;
            internal Shader SourceShader, PrivateShader;
            internal IDisposable Lease;
            internal int[] GuardedProperties;
            internal bool ConvertedColor, RequiresNormal, RequiresParticlePair, OpaquePairTrail;
        }

        private static readonly string[] NativeBanks = {
            "$Globals", "UnityPerDraw", "UnityPerFrame", "UnityStereoGlobals", "UnityStereoViewBuffer",
            "unity_ObjectToWorld", "unity_MatrixVP", "unity_StereoMatrixVP"
        };
        private readonly Dictionary<Material, Entry> entries = new Dictionary<Material, Entry>();
        private readonly HashSet<Material> copies = new HashSet<Material>();
        private readonly HashSet<Renderer> published = new HashSet<Renderer>();
        private readonly List<ParticleSystemVertexStream> streams = new List<ParticleSystemVertexStream>();
        private readonly List<Material> inspection = new List<Material>();
        private readonly List<string> holds = new List<string>();
        private readonly List<(Material Copy, IDisposable Lease)> rejected = new List<(Material, IDisposable)>();
        private readonly int thread = System.Threading.Thread.CurrentThread.ManagedThreadId;
        private MaterialPropertyBlock block;
        private bool retiring, retired;
        internal LoadedCurrentUrpForwardBundle Bundle { get; }
        /// <summary>Number of prepared source body Material entries in this loaded set.</summary>
        public int MaterialCount => entries.Count;
        /// <summary>Preparation messages for particle body materials that could not receive stable stock publication.</summary>
        public IReadOnlyList<string> Holds { get; }

        internal PreparedStableStockParticleSet(LoadedCurrentUrpForwardBundle bundle, OriginalPreparedGraphCaptureLoadPlan capture,
            OriginalContentLease graphLease)
        {
            Bundle = bundle;
            Holds = holds.AsReadOnly();
            foreach (var receipt in capture?.StableStockParticleMaterials ?? bundle.Prepared.StockParticleColorMaterials)
            {
                if (receipt.HoldReason != null) { Hold(receipt, receipt.HoldReason); continue; }
                try
                {
                    var original = bundle.Get(receipt.MemberId, receipt.PathId) as Material;
                    if (!original || !original.shader || !bundle.ShaderReports.TryGetValue(original.shader, out var report)
                        || !ReferenceEquals(report, receipt.Report) || entries.ContainsKey(original))
                        throw new NotSupportedException("The live Material does not match its exact prepared owner.");
                    if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
                        throw new NotSupportedException("The prepared stock particle pass is for D3D11.");
                    if (original.enableInstancing || !MatchesQueueRole(original, receipt.OpaquePairTrail)
                        || receipt.RequiresParticlePair && !MatchesLegacyPairState(original, receipt)
                        || !original.GetShaderPassEnabled("ForwardBase") || !original.GetShaderPassEnabled("")
                        || (receipt.ConvertedColor ? !MatchesConvertedSource(original, receipt)
                            : original.passCount != 1 || !original.GetShaderPassEnabled(original.GetPassName(0))))
                        throw new NotSupportedException("The live Material changed its transparent, enabled, non-instanced pass.");
                    IDisposable lease = null;
                    Shader shader;
                    if (receipt.ConvertedColor) shader = bundle.Get(receipt.ShaderMemberId, receipt.PrivateShaderPathId) as Shader;
                    else lease = capture.BorrowStableStockParticleShader(graphLease, receipt, out shader);
                    Material copy = null;
                    try
                    {
                        if (!shader || shader == original.shader || shader.name != receipt.ShaderName
                            || shader.subshaderCount != 1 || shader.GetPassCountInSubshader(0) != 1
                            || !string.Equals(shader.FindPassTagValue(0, 0, new ShaderTagId("LIGHTMODE")).name,
                                StockTransparentParticlePreparation.PassTag, StringComparison.OrdinalIgnoreCase))
                            throw new NotSupportedException("The private particle Shader has no exact stock transparent pass.");
                        copy = new Material(original) { shader = shader };
                        if (receipt.ConvertedColor) copy.hideFlags = HideFlags.HideAndDontSave;
                        copy.CopyPropertiesFromMaterial(original);
                        copy.renderQueue = original.renderQueue;
                        var marker = shader.keywordSpace.FindKeyword(StockTransparentParticlePreparation.Marker);
                        if (!marker.isValid) throw new NotSupportedException("The private particle Shader lacks its compatibility selector.");
                        copy.SetKeyword(in marker, true);
                        if (copy.shader != shader || !copy.IsKeywordEnabled(marker) || copy.enableInstancing
                            || !copy.GetShaderPassEnabled(StockTransparentParticlePreparation.PassTag)
                            || copy.IsKeywordEnabled("STEREO_INSTANCING_ON"))
                            throw new NotSupportedException("The private Material would not select the ordinary mono and SPI stock pass.");
                        foreach (var state in receipt.KeywordStates)
                            if (original.IsKeywordEnabled(state.Key) != state.Value || copy.IsKeywordEnabled(state.Key) != state.Value)
                                throw new NotSupportedException("The live Material differs from its fixed selector proof.");
                        var entry = new Entry { Source = original, Copy = copy, PrivateShader = shader, SourceShader = original.shader,
                            Lease = lease, GuardedProperties = ValidateProperties(original, copy), ConvertedColor = receipt.ConvertedColor,
                            RequiresNormal = receipt.RequiresNormal, RequiresParticlePair = receipt.RequiresParticlePair,
                            OpaquePairTrail = receipt.OpaquePairTrail };
                        if (receipt.RequiresParticlePair && !MatchesLegacyPairState(copy, receipt))
                            throw new NotSupportedException("The private particle color pass changed the selected primary SubShader or depth state.");
                        entries.Add(original, entry);
                        copies.Add(copy);
                    }
                    catch
                    {
                        if (copy) { Object.Destroy(copy); rejected.Add((copy, lease)); }
                        else lease?.Dispose();
                        throw;
                    }
                }
                catch (NotSupportedException failure) { Hold(receipt, failure.Message); }
            }
        }

        private static bool MatchesQueueRole(Material material, bool opaque)
            => opaque ? material.renderQueue >= 0 && material.renderQueue <= (int)RenderQueue.GeometryLast
                : material.renderQueue > (int)RenderQueue.GeometryLast && material.renderQueue <= 5000;

        private static bool MatchesLegacyPairState(Material material, PreparedStableStockParticleMaterial receipt)
        {
            var primary = System.Linq.Enumerable.Single(receipt.Report.RuntimeRequirements, r =>
                r.Kind == OriginalAuthoredSubshaderSelectionRule.RequirementKind).AuthoredSubshaderSelection;
            return primary != null && material.GetTag(primary.TagName, false, "") == primary.TagValue
                && material.HasProperty("_ZWrite") && material.GetFloat("_ZWrite") == (receipt.OpaquePairTrail ? 1 : 0)
                && MatchesQueueRole(material, receipt.OpaquePairTrail);
        }

        private static bool MatchesConvertedSource(Material material, PreparedStableStockParticleMaterial receipt)
        {
            if (material.GetShaderPassEnabled("ALWAYS") || !Off("_SoftParticlesEnabled") || !Off("_DistortionEnabled")
                || !Off("_CameraFadingEnabled")) return false;
            var keywords = material.shaderKeywords;
            if (keywords.Length != receipt.KeywordStates.Count) return false;
            foreach (string keyword in keywords)
                if (!receipt.KeywordStates.ContainsKey(keyword)) return false;
            return true;

            bool Off(string property) => material.HasProperty(property) && material.GetFloat(property) == 0;
        }

        private void Hold(PreparedStableStockParticleMaterial receipt, string reason)
            => holds.Add(receipt.MemberId + ":" + receipt.PathId + " " + reason);

        /// <summary>Gets the exact typed event destination without probing renderers or cameras.</summary>
        public Material GetProjection(Material source)
            => !retiring && source && entries.TryGetValue(source, out var entry) && entry.Copy ? entry.Copy : null;

        private static int[] ValidateProperties(Material source, Material copy)
        {
            var original = source.shader;
            var target = copy.shader;
            var guards = new HashSet<int>();
            foreach (var bank in NativeBanks) guards.Add(Shader.PropertyToID(bank));
            if (original.GetPropertyCount() != target.GetPropertyCount())
                throw new NotSupportedException("The private particle Material changed its property count.");
            for (int index = 0; index < original.GetPropertyCount(); index++)
            {
                int id = original.GetPropertyNameId(index);
                var type = original.GetPropertyType(index);
                if (id != target.GetPropertyNameId(index) || type != target.GetPropertyType(index) || !copy.HasProperty(id))
                    throw new NotSupportedException("The private particle Material changed a typed property.");
                guards.Add(id);
                bool same;
                switch (type)
                {
                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range: same = source.GetFloat(id).Equals(copy.GetFloat(id)); break;
                    case ShaderPropertyType.Int: same = source.GetInteger(id) == copy.GetInteger(id); break;
                    case ShaderPropertyType.Color: same = source.GetColor(id).Equals(copy.GetColor(id)); break;
                    case ShaderPropertyType.Vector: same = source.GetVector(id).Equals(copy.GetVector(id)); break;
                    case ShaderPropertyType.Texture:
                        var name = original.GetPropertyName(index);
                        guards.Add(Shader.PropertyToID(name + "_ST")); guards.Add(Shader.PropertyToID(name + "_TexelSize"));
                        same = source.GetTexture(id) == copy.GetTexture(id) && source.GetTextureOffset(id).Equals(copy.GetTextureOffset(id))
                            && source.GetTextureScale(id).Equals(copy.GetTextureScale(id)); break;
                    default: same = false; break;
                }
                if (!same) throw new NotSupportedException("The private particle Material changed an authored property value.");
            }
            var result = new int[guards.Count]; guards.CopyTo(result); return result;
        }

        internal bool TryCapture(GameObject root, Renderer renderer, out Occurrence occurrence)
        {
            Check(); occurrence = null;
            if (retiring || entries.Count == 0 || !root || !(renderer is ParticleSystemRenderer body) || !body
                || !UnderRoot(root, renderer) || !body.sharedMaterial || !entries.TryGetValue(body.sharedMaterial, out var entry)
                || entry.OpaquePairTrail) return false;
            body.GetSharedMaterials(inspection);
            Entry trail = null;
            if (entry.RequiresParticlePair)
            {
                if (inspection.Count != 2 || !inspection[1] || body.trailMaterial != inspection[1]
                    || !entries.TryGetValue(inspection[1], out trail) || !trail.OpaquePairTrail) return false;
            }
            else if (inspection.Count < 1 || inspection.Count > 2 || inspection.Count == 2 && inspection[1]) return false;
            if (inspection[0] != entry.Source || !IsSupportedBody(body, entry, trail)) return false;
            occurrence = new Occurrence(this, root, body, entry, trail, inspection.ToArray());
            return true;
        }

        private static bool UnderRoot(GameObject root, Renderer renderer)
            => renderer.gameObject == root || renderer.transform.IsChildOf(root.transform);

        private bool IsSupportedBody(ParticleSystemRenderer body, Entry entry, Entry trail)
        {
            var system = body.GetComponent<ParticleSystem>();
            if (!system || system.trails.enabled != (trail != null) || body.renderMode != ParticleSystemRenderMode.Billboard
                || body.alignment != (entry.ConvertedColor ? ParticleSystemRenderSpace.View : ParticleSystemRenderSpace.Facing) || body.isPartOfStaticBatch
                || body.GetComponentInParent<SortingGroup>(true) || !entry.Source || entry.Source.shader != entry.SourceShader
                || !entry.Copy || entry.Copy.shader != entry.PrivateShader) return false;
            if (entry.ConvertedColor && (body.shadowCastingMode != ShadowCastingMode.Off || body.receiveShadows)) return false;
            streams.Clear(); body.GetActiveVertexStreams(streams);
            if (!(streams.Count == 4 && streams[0] == ParticleSystemVertexStream.Position && streams[1] == ParticleSystemVertexStream.Normal
                && streams[2] == ParticleSystemVertexStream.Color && streams[3] == ParticleSystemVertexStream.UV)
                && !(entry.ConvertedColor && !entry.RequiresNormal && streams.Count == 3 && streams[0] == ParticleSystemVertexStream.Position
                    && streams[1] == ParticleSystemVertexStream.Color && streams[2] == ParticleSystemVertexStream.UV)) return false;
            if (trail != null)
            {
                if (!trail.Source || trail.Source.shader != trail.SourceShader
                    || !trail.Copy || trail.Copy.shader != trail.PrivateShader) return false;
                streams.Clear();
                body.GetActiveTrailVertexStreams(streams);
                if (streams.Count != 4 || streams[0] != ParticleSystemVertexStream.Position || streams[1] != ParticleSystemVertexStream.Normal
                    || streams[2] != ParticleSystemVertexStream.Color || streams[3] != ParticleSystemVertexStream.UV) return false;
            }
            if (!body.HasPropertyBlock()) return true;
            block ??= new MaterialPropertyBlock();
            body.GetPropertyBlock(block);
            if (OverridesGuardedInput(entry) || trail != null && OverridesGuardedInput(trail)) return false;
            body.GetPropertyBlock(block, 0);
            if (OverridesGuardedInput(entry)) return false;
            if (trail == null) return true;
            body.GetPropertyBlock(block, 1);
            return !OverridesGuardedInput(trail);
        }

        private bool OverridesGuardedInput(Entry entry)
        {
            if (block.isEmpty) return false;
            foreach (int id in entry.GuardedProperties)
                if (block.HasProperty(id) || block.HasBuffer(id) || block.HasConstantBuffer(id)) return true;
            return false;
        }

        /// <summary>One exact renderer occurrence awaiting a native compatibility group registration.</summary>
        public sealed class Occurrence
        {
            private readonly PreparedStableStockParticleSet set;
            private readonly GameObject root;
            internal readonly ParticleSystemRenderer Body;
            internal PreparedStableStockParticleSet Owner => set;
            internal GameObject Root => root;
            private readonly Entry entry;
            private readonly Entry trail;
            private readonly Material[] original;
            internal bool Installed { get; private set; }
            internal Occurrence(PreparedStableStockParticleSet set, GameObject root, ParticleSystemRenderer body, Entry entry, Entry trail, Material[] slots)
            {
                this.set = set; this.root = root; Body = body; this.entry = entry; this.trail = trail; original = slots;
            }
            internal void Install()
            {
                if (Installed || set.retiring || !root || !Body || !UnderRoot(root, Body) || set.published.Contains(Body))
                    throw new NotSupportedException("The particle occurrence is no longer an independent owned Renderer.");
                Body.GetSharedMaterials(set.inspection);
                if (!set.IsSupportedBody(Body, entry, trail))
                    throw new NotSupportedException("The prepared particle geometry, flags or effective property block changed before publication.");
                // Unity can omit an unused null trail slot on activation. The proof
                // still requires native trails off, and cannot drop any real material.
                int actual = set.inspection.Count;
                if (actual != original.Length && !(entry.ConvertedColor && original.Length == 2 && !original[1] && actual == 1))
                    throw new NotSupportedException($"The prepared particle Material slot count changed from {original.Length} to {actual} before publication.");
                for (int index = 0; index < actual; index++)
                    if (set.inspection[index] != original[index])
                        throw new NotSupportedException("The prepared particle changed an exact source slot before publication.");
                set.inspection[0] = entry.Copy;
                if (trail != null) set.inspection[1] = trail.Copy;
                Body.SetSharedMaterials(set.inspection);
                set.published.Add(Body); Installed = true;
                if (trail != null && (Body.sharedMaterial != entry.Copy || Body.trailMaterial != trail.Copy))
                {
                    Restore();
                    throw new NotSupportedException("Unity did not publish both exact prepared particle body0/trail1 slots.");
                }
            }

            internal void Restore()
            {
                if (!Installed) return;
                if (Body)
                {
                    Body.GetSharedMaterials(set.inspection);
                    bool changed = false;
                    if (set.inspection.Count != 0 && set.inspection[0] == entry.Copy)
                    {
                        set.inspection[0] = original[0];
                        changed = true;
                    }
                    if (trail != null && set.inspection.Count > 1 && set.inspection[1] == trail.Copy)
                    {
                        set.inspection[1] = original[1];
                        changed = true;
                    }
                    if (changed) Body.SetSharedMaterials(set.inspection);
                }
                set.published.Remove(Body); Installed = false;
            }
        }

        /// <summary>Stops new publications and retires copies before releasing their Shader leases.</summary>
        /// <remarks>After roots and property-event users retire, call until true. A non-null reason identifies a remaining owner.</remarks>
        public bool TryRetire(out string reason)
        {
            Check(); reason = null;
            if (retired) return true;
            if (published.Count != 0) { reason = "Stable particle renderer publications have not retired."; return false; }
            if (!retiring)
            {
                if (copies.Count != 0)
                    foreach (var renderer in Resources.FindObjectsOfTypeAll<Renderer>())
                    {
                        if (!renderer) continue;
                        renderer.GetSharedMaterials(inspection);
                        foreach (var material in inspection)
                            if (copies.Contains(material)) { reason = "A renderer still uses a borrowed stock particle Material."; return false; }
                    }
                foreach (var copy in copies) if (copy) Object.Destroy(copy);
                retiring = true;
            }
            foreach (var copy in copies) if (copy) return false;
            foreach (var item in rejected) if (item.Copy) return false;
            foreach (var entry in entries.Values) entry.Lease?.Dispose();
            foreach (var item in rejected) item.Lease?.Dispose();
            copies.Clear(); entries.Clear(); rejected.Clear(); inspection.Clear(); retired = true;
            return true;
        }

        internal bool IsRetired => retired;

        private void Check()
        {
            if (System.Threading.Thread.CurrentThread.ManagedThreadId != thread)
                throw new InvalidOperationException("Stock particle Materials belong to the loaded graph thread.");
        }
    }

    public sealed partial class LoadedCurrentUrpForwardBundle
    {
        private PreparedStableStockParticleSet stableStockParticles;

        /// <summary>Builds stable particle copies once, before binding roots or dispatching authored material events.</summary>
        /// <remarks>Retire the returned set after its renderer and property-event users and before disposing the graph binding.</remarks>
        public PreparedStableStockParticleSet PrepareStableStockParticleMaterials()
        {
            CheckOwnerThread(); RequireNativeObjectsAvailable();
            return stableStockParticles ?? (stableStockParticles = new PreparedStableStockParticleSet(this, CaptureLoadPlan, graphLease));
        }

        /// <summary>Drains standalone stock particle materials after root retirement and before AssetBundle.Unload.</summary>
        public bool TryRetireStandaloneStockParticleMaterials()
        {
            CheckOwnerThread();
            return graphLease != null || stableStockParticles == null || stableStockParticles.TryRetire(out _);
        }
    }
}
