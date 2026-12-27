using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Security.Cryptography;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using Newtonsoft.Json.Linq;
using ShaderConversion;
using ShaderConversion.Core;
using ShaderConversion.Unity;
using UnityEngine;
using UnityEngine.Rendering;

namespace AssetBundlePreview
{
    // A closed, capture-free stencil dependency may share the existing ordered
    // controlled phase. No state value or render event is changed by this proof.
    internal sealed class PreviewStencilClosure : IDisposable
    {
        private const int MaximumStencilStateArtifactBytes = 512 * 1024 * 1024;
        private static readonly IComparer<Renderer> RendererIdOrder = Comparer<Renderer>.Create(
            (left, right) => left.GetInstanceID().CompareTo(right.GetInstanceID()));

        internal sealed class Value
        {
            internal readonly int Literal;
            internal readonly string Property;
            internal Value(AssetTypeValueField field, int maximum, bool material = false)
            {
                if (field.IsDummy || field.TemplateField.Type != "SerializedShaderFloatValue") throw new NotSupportedException("Stencil closure requires its exact serialized float-value state schema.");
                var number = field["val"].AsFloat; var name = field["name"].AsString;
                if (float.IsNaN(number) || float.IsInfinity(number) || number != (int)number || number < 0 || number > maximum)
                    throw new NotSupportedException("Stencil closure requires bounded exact integer state values.");
                Literal = (int)number;
                if (!string.IsNullOrEmpty(name) && name != "<noninit>")
                {
                    if (!material) throw new NotSupportedException("Dynamic stencil operations, masks or raster state need a separate producer proof.");
                    Property = name;
                }
            }
            internal int Effective(Material material)
            {
                if (Property == null) return Literal;
                if (!material.HasProperty(Property) || !material.shader) throw new NotSupportedException("A named stencil reference has no exact owning Material getter.");
                int index = material.shader.FindPropertyIndex(Property);
                if (index < 0 || material.shader.GetPropertyType(index) != ShaderPropertyType.Float && material.shader.GetPropertyType(index) != ShaderPropertyType.Range)
                    throw new NotSupportedException("A named stencil reference requires its original declared Float/Range getter.");
                float value = material.GetFloat(Property);
                if (float.IsNaN(value) || float.IsInfinity(value) || value < 0 || value > 255 || value != (int)value)
                    throw new NotSupportedException("A named stencil reference is not an exact byte-valued Material input.");
                return (int)value;
            }
        }
        internal sealed class State
        {
            internal readonly Value Reference;
            internal readonly int ReadMask, WriteMask;
            internal readonly bool Reader, Writer;
            internal readonly string[] Properties;
            internal readonly JObject Description;
            internal State(AssetTypeValueField state)
            {
                // Legacy fog commands do not define the stencil/raster tests or
                // color-neutral writer operations certified by this closure.
                var legacyFog = new[] { state["fogStart"], state["fogEnd"], state["fogDensity"], state["fogColor"], state["fogMode"] };
                RequireLiteralState(state, state["stencilRef"], legacyFog);
                int Number(AssetTypeValueField f, int maximum) => new Value(f, maximum).Literal;
                var faces = new[] { "stencilOp", "stencilOpFront", "stencilOpBack" }.Select(face => state[face]).ToArray();
                var ops = faces.Select(face => new[] { Number(face["comp"], 8), Number(face["pass"], 7), Number(face["fail"], 7), Number(face["zFail"], 7) }).ToArray();
                ReadMask = Number(state["stencilReadMask"], 255); WriteMask = Number(state["stencilWriteMask"], 255);
                Reference = new Value(state["stencilRef"], 255, material: true);
                bool neutralFaces = ops.Skip(1).All(op => op.SequenceEqual(new[] { 8, 0, 0, 0 }));
                bool noUse = ops.All(op => (op[0] == 0 || op[0] == 8) && op.Skip(1).All(value => value == 0));
                Reader = neutralFaces && ops[0].SequenceEqual(new[] { 3, 0, 0, 0 }) && ReadMask != 0;
                Writer = neutralFaces && ops[0].SequenceEqual(new[] { 8, 2, 0, 0 }) && WriteMask != 0;
                if (!noUse && !Reader && !Writer) throw new NotSupportedException("Stencil closure does not service this exact front/back compare/operation combination.");
                var blend = state["rtBlend0"];
                int zwrite = Number(state["zWrite"], 1), ztest = Number(state["zTest"], 8), cull = Number(state["culling"], 2);
                var blendValues = new[] { "srcBlend", "destBlend", "srcBlendAlpha", "destBlendAlpha", "blendOp", "blendOpAlpha", "colMask" }
                    .ToDictionary(name => name, name => Number(blend[name], 15));
                if (Writer && (zwrite != 0 || !(blendValues["colMask"] == 0
                    || blendValues["srcBlend"] == 0 && blendValues["destBlend"] == 1 && blendValues["srcBlendAlpha"] == 0
                    && blendValues["destBlendAlpha"] == 1 && blendValues["blendOp"] == 0 && blendValues["blendOpAlpha"] == 0)))
                    throw new NotSupportedException("Only color/depth-neutral stencil writers can move into the controlled dependency phase.");
                Properties = Reference.Property == null ? Array.Empty<string>() : new[] { Reference.Property };
                using var digest = SHA256.Create();
                Description = new JObject { ["completeStateSha256"] = BitConverter.ToString(digest.ComputeHash(state.WriteToByteArray(false))).Replace("-", "").ToLowerInvariant(),
                    ["baseComparePassFailZFail"] = new JArray(ops[0]),
                    ["frontComparePassFailZFail"] = new JArray(ops[1]), ["backComparePassFailZFail"] = new JArray(ops[2]),
                    ["readMask"] = ReadMask, ["writeMask"] = WriteMask, ["referenceProperty"] = Reference.Property,
                    ["referenceLiteral"] = Reference.Literal, ["zWrite"] = zwrite, ["zTest"] = ztest, ["culling"] = cull,
                    ["blend"] = new JObject(blendValues.Select(pair => new JProperty(pair.Key, pair.Value))), ["reader"] = Reader, ["writer"] = Writer };
            }
        }
        private static void RequireLiteralState(AssetTypeValueField field, AssetTypeValueField stencilReference, AssetTypeValueField[] legacyFog)
        {
            if (legacyFog.Any(fog => ReferenceEquals(field, fog))) return;
            if (field.TemplateField.Type == "SerializedShaderFloatValue" && !ReferenceEquals(field, stencilReference))
            {
                string name = field["name"].AsString;
                if (!string.IsNullOrEmpty(name) && name != "<noninit>")
                    throw new NotSupportedException("Dynamic raster state outside the exact stencil reference requires its original producer: " + field.FieldName + "/" + name + ".");
            }
            foreach (var child in field.Children) RequireLiteralState(child, stencilReference, legacyFog);
        }
        private sealed class Use
        {
            internal Renderer Renderer;
            internal int Slot, Reference, Queue, SortingLayer, SortingOrder;
            internal Material Source;
            internal Shader Shader;
            internal State State;
        }
        private readonly GameObject root;
        private readonly Camera camera;
        private readonly int threadId = Thread.CurrentThread.ManagedThreadId;
        private readonly Renderer[] renderers, sortedRenderers;
        private readonly List<Renderer> observedRenderers;
        private readonly List<Material> observedMaterials = new List<Material>();
        private readonly Use[] uses;
        private readonly Transform parent;
        private readonly Dictionary<Renderer, Material[]> currentSlots = new Dictionary<Renderer, Material[]>();
        private readonly Dictionary<Material, Shader> currentShaders = new Dictionary<Material, Shader>();
        private readonly MaterialPropertyBlock block = new MaterialPropertyBlock();
        private bool subscribed, disposed;
        private int validations;
        internal string Error { get; private set; }
        internal Shader[] Writers { get; }

        private PreviewStencilClosure(GameObject root, Camera camera, Renderer[] renderers, Use[] uses, Shader[] writers)
        {
            this.root = root; this.camera = camera; this.renderers = renderers; this.uses = uses; Writers = writers;
            parent = root.transform.parent;
            sortedRenderers = (Renderer[])renderers.Clone();
            Array.Sort(sortedRenderers, RendererIdOrder);
            observedRenderers = new List<Renderer>(renderers.Length);
        }

        internal static PreviewStencilClosure TryCreate(GameObject root, Camera camera, Renderer[] renderers,
            IReadOnlyDictionary<Renderer, Material[]> originals, IReadOnlyDictionary<Shader, ShaderConversionReport> reports,
            Func<ShaderConversionReport, byte[]> artifact, Func<Material, bool> controlled, Func<Material, bool> solePass,
            Func<Shader, bool> legacy, JObject diagnostics)
        {
            var observation = new JObject { ["applied"] = false }; diagnostics["nativeStencilClosure"] = observation;
            PreviewStencilClosure candidate = null;
            // Absence is optional; malformed archive/report ownership is never hidden.
            try
            {
                var usedShaders = new HashSet<Shader>(originals.Values.SelectMany(slots => slots).Where(material => material && material.shader).Select(material => material.shader));
                if (usedShaders.Any(shader => !reports.ContainsKey(shader))) throw new NotSupportedException("An owned Shader has no exact stencil report state.");
                var states = ReadStates(reports.Where(pair => usedShaders.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value), artifact);
                var uses = new List<Use>();
                foreach (var renderer in renderers)
                {
                    if (!renderer || !originals.TryGetValue(renderer, out var slots)) throw new NotSupportedException("Stencil closure lost an exact owned renderer/array.");
                    var particle = renderer as ParticleSystemRenderer; var system = particle ? particle.GetComponent<ParticleSystem>() : null;
                    for (int slot = 0; slot < slots.Length; slot++)
                    {
                        if (particle && (slot == 0 && particle.renderMode == ParticleSystemRenderMode.None || slot == 1 && system && !system.trails.enabled)) continue;
                        var material = slots[slot]; if (!material || !material.shader || !states.TryGetValue(material.shader, out var state))
                            throw new NotSupportedException("Stencil closure has an unqualified owned Material/Shader state.");
                        if (!state.Reader && !state.Writer) continue;
                        if (!solePass(material) || PreviewCameraCaptureArtifact.DeclaresCapture(reports[material.shader]))
                            throw new NotSupportedException("Stencil closure requires one exact selected capture-free camera pass per participating slot.");
                        if (!(renderer is MeshRenderer) && !(particle && system && particle.renderMode == ParticleSystemRenderMode.Billboard && !system.trails.enabled)
                            && !(particle && system && particle.renderMode == ParticleSystemRenderMode.None && system.trails.enabled && slot == 1))
                            throw new NotSupportedException("Stencil closure has an unsupported native geometry owner.");
                        if (state.Reader && !controlled(material)) throw new NotSupportedException("A stencil reader is outside the existing controlled camera schedule.");
                        uses.Add(new Use { Renderer = renderer, Slot = slot, Source = material, Shader = material.shader, State = state,
                            Reference = state.Reference.Effective(material), Queue = material.renderQueue,
                            SortingLayer = renderer.sortingLayerID, SortingOrder = renderer.sortingOrder });
                    }
                }
                var readers = uses.Where(use => use.State.Reader).ToArray(); var writers = uses.Where(use => use.State.Writer).ToArray();
                if (readers.Length == 0 || writers.Length == 0 || !writers.Any(use => legacy(use.Shader))) return null;
                foreach (var writer in writers)
                    if (!readers.Any(reader => (writer.State.WriteMask & reader.State.ReadMask) == reader.State.ReadMask
                        && (writer.Reference & reader.State.ReadMask) == (reader.Reference & reader.State.ReadMask)))
                        throw new NotSupportedException("A writer has no complete owned reader dependency; partial Shader promotion is not permitted.");
                foreach (var reader in readers)
                {
                    if (!writers.Any(writer => (writer.State.WriteMask & reader.State.ReadMask) == reader.State.ReadMask
                        && (writer.Reference & reader.State.ReadMask) == (reader.Reference & reader.State.ReadMask)))
                        throw new NotSupportedException("An owned stencil reader has no complete writer dependency.");
                    foreach (var writer in writers.Where(writer => (writer.State.WriteMask & reader.State.ReadMask) != 0))
                        if (writer.SortingLayer != reader.SortingLayer || writer.SortingOrder != reader.SortingOrder
                            || writer.Queue <= 2500 || reader.Queue <= writer.Queue)
                            throw new NotSupportedException("The existing controlled sorter cannot preserve this authored stencil dependency sequence.");
                }
                var promoted = writers.Where(use => legacy(use.Shader)).Select(use => use.Shader).Distinct().ToArray();
                foreach (var shader in promoted)
                    foreach (var pair in originals)
                        for (int slot = 0; slot < pair.Value.Length; slot++)
                            if (pair.Value[slot] && pair.Value[slot].shader == shader && !writers.Any(use => use.Renderer == pair.Key && use.Slot == slot))
                                throw new NotSupportedException("A writer Shader has an owned use outside the qualified closure.");
                var closure = candidate = new PreviewStencilClosure(root, camera, renderers, uses.ToArray(), promoted);
                foreach (var use in closure.uses) closure.ValidateSource(use);
                observation["ordering"] = "Local owned capture-free closure only: identical sorting layer/order and strict transparent queue separation under the existing complete sorter; no host-transparent-interleave parity claim.";
                observation["writerShaderIds"] = new JArray(promoted.Select(shader => shader.GetInstanceID()));
                observation["uses"] = new JArray(uses.Select(use => new JObject { ["rendererId"] = use.Renderer.GetInstanceID(), ["slot"] = use.Slot,
                    ["sourceMaterialId"] = use.Source.GetInstanceID(), ["sourceShaderId"] = use.Shader.GetInstanceID(), ["reference"] = use.Reference,
                    ["queue"] = use.Queue, ["state"] = use.State.Description.DeepClone() }));
                return closure;
            }
            catch (NotSupportedException reason) { candidate?.Dispose(); observation["decline"] = reason.Message; return null; }
        }

        private static Dictionary<Shader, State> ReadStates(IReadOnlyDictionary<Shader, ShaderConversionReport> reports,
            Func<ShaderConversionReport, byte[]> artifact)
        {
            var result = new Dictionary<Shader, State>();
            foreach (var group in reports.GroupBy(pair => artifact(pair.Value)))
            {
                var bytes = group.Key;
                if (bytes == null || bytes.Length < 32) throw new InvalidDataException("Stencil state artifact is unavailable or malformed.");
                if (bytes.Length > MaximumStencilStateArtifactBytes) throw new NotSupportedException("Stencil state artifact exceeds the optional bounded metadata profile.");
                var manager = new AssetsManager();
                try
                {
                    var bundle = manager.LoadBundleFile(new MemoryStream(bytes, false), "stencil-state", true);
                    foreach (var member in group.GroupBy(pair => pair.Value.SerializedFile))
                    {
                        var indices = Enumerable.Range(0, bundle.file.BlockAndDirInfo.DirectoryInfos.Count).Where(index => bundle.file.GetFileName(index) == member.Key).ToArray();
                        if (indices.Length != 1) throw new InvalidDataException("Exact stencil report member must occur once.");
                        var file = manager.LoadAssetsFileFromBundle(bundle, indices[0], false);
                        foreach (var pair in member)
                        {
                            var info = file.file.GetAssetsOfType(AssetClassID.Shader).Single(value => value.PathId == pair.Value.ShaderPathId);
                            var tree = manager.GetBaseField(file, info); var subs = tree["m_ParsedForm"]["m_SubShaders"]["Array"].Children;
                            if (subs.Count != 1) throw new NotSupportedException("Stencil closure requires one flat exact serialized subshader.");
                            var passes = subs[0]["m_Passes"]["Array"].Children;
                            if (passes.Count != 1 || passes[0]["m_Type"].AsInt != 0) throw new NotSupportedException("Stencil closure needs an exact sole ordinary primary pass.");
                            result.Add(pair.Key, new State(passes[0]["m_State"]));
                        }
                    }
                }
                finally { manager.UnloadAll(); }
            }
            return result;
        }

        private void ValidateSource(Use use)
        {
            if (!use.Renderer || !use.Source || !use.Shader || use.Source.shader != use.Shader
                || use.Source.renderQueue != use.Queue || use.State.Reference.Effective(use.Source) != use.Reference
                || use.Renderer.sortingLayerID != use.SortingLayer || use.Renderer.sortingOrder != use.SortingOrder)
                throw new NotSupportedException("An owned stencil dependency changed its exact Shader, Material state or ordering.");
            foreach (string property in use.State.Properties)
            {
                block.Clear(); use.Renderer.GetPropertyBlock(block); if (block.HasProperty(Shader.PropertyToID(property)))
                    throw new NotSupportedException("An opaque whole-renderer stencil override requires its original producer.");
                block.Clear(); use.Renderer.GetPropertyBlock(block, use.Slot); if (block.HasProperty(Shader.PropertyToID(property)))
                    throw new NotSupportedException("An opaque per-slot stencil override requires its original producer.");
            }
        }

        internal void Install(PreviewMonoShaderRegistration registration, JObject diagnostics)
        {
            if (disposed || subscribed || registration == null || registration.Error != null) throw new NotSupportedException("Stencil closure requires its live controlled registration.");
            var bindings = registration.GetDiagnostics()["Bindings"] as IEnumerable<IReadOnlyDictionary<string, object>>;
            if (bindings == null) throw new NotSupportedException("Controlled stencil binding ownership is unavailable.");
            var copies = bindings.ToArray();
            foreach (var renderer in renderers) currentSlots.Add(renderer, renderer.sharedMaterials);
            foreach (var material in currentSlots.Values.SelectMany(slots => slots).Where(material => material).Distinct()) currentShaders.Add(material, material.shader);
            foreach (var use in uses)
            {
                var current = currentSlots[use.Renderer][use.Slot];
                if (current != use.Source && (!current || !copies.Any(copy => Equals(copy["SourceMaterialId"], use.Source.GetInstanceID())
                    && Equals(copy["OwnedMaterialId"], current.GetInstanceID()) && current.shader && Equals(copy["OwnedShaderId"], current.shader.GetInstanceID()))))
                    throw new NotSupportedException("An installed stencil slot has no exact controlled Material-copy lineage.");
                if (!copies.Any(copy => Equals(copy["SourceMaterialId"], use.Source.GetInstanceID())))
                    throw new NotSupportedException("A qualified stencil participant has no actual controlled input binding.");
            }
            Validate(); RenderPipelineManager.beginCameraRendering += BeforeCamera; subscribed = true;
            diagnostics["nativeStencilClosure"]["applied"] = true;
        }
        private void Validate()
        {
            if (Thread.CurrentThread.ManagedThreadId != threadId) throw new InvalidOperationException("Use stencil closure ownership on its creating Unity thread.");
            if (!root || root.transform.parent != parent || !RendererClosureMatches())
                throw new NotSupportedException("The owned stencil renderer closure or root ancestry changed before Cull.");
            foreach (var pair in currentSlots)
                if (!pair.Key || !MaterialSlotsMatch(pair.Key, pair.Value)) throw new NotSupportedException("The complete installed stencil owner array changed before Cull.");
            foreach (var pair in currentShaders)
                if (!pair.Key || !pair.Value || pair.Key.shader != pair.Value) throw new NotSupportedException("An installed stencil Shader owner changed before Cull.");
            foreach (var use in uses)
            {
                ValidateSource(use); var material = currentSlots[use.Renderer][use.Slot];
                if (!material || use.State.Reference.Effective(material) != use.Reference || material.renderQueue != use.Queue)
                    throw new NotSupportedException("An installed stencil Material copy changed its reference or queue.");
            }
            validations++;
        }
        private bool RendererClosureMatches()
        {
            try
            {
                root.GetComponentsInChildren(true, observedRenderers);
                if (observedRenderers.Count != renderers.Length) return false;
                if (Matches(observedRenderers, renderers)) return true;
                // Reordering the same renderer owners leaves the closure valid.
                observedRenderers.Sort(RendererIdOrder);
                return Matches(observedRenderers, sortedRenderers);
            }
            finally { observedRenderers.Clear(); }
        }
        private bool MaterialSlotsMatch(Renderer renderer, Material[] expected)
        {
            try
            {
                renderer.GetSharedMaterials(observedMaterials);
                return observedMaterials.Count == expected.Length && Matches(observedMaterials, expected);
            }
            finally { observedMaterials.Clear(); }
        }
        private static bool Matches<T>(List<T> current, T[] expected) where T : UnityEngine.Object
        {
            for (int index = 0; index < expected.Length; index++)
                if (!Equals(current[index], expected[index])) return false;
            return true;
        }
        private void BeforeCamera(ScriptableRenderContext context, Camera target)
        {
            if (Thread.CurrentThread.ManagedThreadId != threadId)
            { Error = "Stencil closure callback left its creating Unity thread."; Unsubscribe(); return; }
            if (target != camera || disposed || Error != null) return;
            try { Validate(); }
            catch (Exception failure)
            {
                Error = failure.Message; Unsubscribe(); ReleaseValidationBuffers(); if (root) root.SetActive(false);
            }
        }
        private void Unsubscribe() { if (subscribed) RenderPipelineManager.beginCameraRendering -= BeforeCamera; subscribed = false; }
        private void ReleaseValidationBuffers()
        {
            observedRenderers.Capacity = 0;
            observedMaterials.Capacity = 0;
        }
        internal JObject Diagnostics() => new JObject { ["error"] = Error, ["beforeCullValidations"] = validations,
            ["subscribed"] = subscribed, ["writerShaderCount"] = Writers.Length, ["participantCount"] = uses.Length,
            ["stateMutationPerformed"] = false };
        public void Dispose()
        {
            if (Thread.CurrentThread.ManagedThreadId != threadId) throw new InvalidOperationException("Retire stencil closure ownership on its creating Unity thread.");
            if (disposed) return; Unsubscribe(); ReleaseValidationBuffers(); block.Clear(); disposed = true;
        }
    }
}
