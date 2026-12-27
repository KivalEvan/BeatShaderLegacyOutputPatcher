using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering.Universal.Internal;

namespace ShaderConversion.Unity
{
    // Retain the stock list, filters, sorting, native per-object data and complete arrays.
    // Only private certified carriers can match the appended camera tag.
    internal sealed class PreviewNativeStockTagHandoff : IDisposable
    {
        private enum Role { NullableStatic, CurrentTransparent, RetainedColor }
        private readonly Role role;
        internal bool IsRetainedColor => role == Role.RetainedColor;
        internal const string CameraTag = "SCNullableStaticCamera";
        internal const int MaximumCameraPasses = 8;
        private static readonly string[] CameraPassNames = CreateCameraPassNames();
        private static string[] CreateCameraPassNames()
        {
            var names = new string[MaximumCameraPasses];
            names[0] = CameraTag;
            for (int index = 1; index < names.Length; index++) names[index] = CameraTag + "_" + index;
            return names;
        }
        internal static string CameraPassTag(int ordinal)
        {
            if (ordinal < 0 || ordinal >= MaximumCameraPasses) throw new ArgumentOutOfRangeException(nameof(ordinal));
            return CameraPassNames[ordinal];
        }
        internal static bool IsCameraTag(string tag)
        {
            for (int index = 0; index < CameraPassNames.Length; index++)
                if (CameraPassNames[index] == tag) return true;
            return false;
        }
        internal static bool IsCameraTag(ShaderTagId tag)
        {
            var tags = RuntimeTags.CameraPassIds;
            for (int index = 0; index < tags.Length; index++)
                if (tags[index] == tag) return true;
            return false;
        }
        private static class RuntimeTags
        {
            internal static readonly ShaderTagId[] CameraPassIds;
            // Metadata preparation uses the string helpers without Unity native calls.
            static RuntimeTags()
            {
                CameraPassIds = new ShaderTagId[MaximumCameraPasses];
                for (int index = 0; index < CameraPassIds.Length; index++)
                    CameraPassIds[index] = new ShaderTagId(CameraPassNames[index]);
            }
        }
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly string[] Fields = { "m_RenderOpaqueForwardPass", "m_RenderOpaqueForwardOnlyPass",
            "m_RenderOpaqueForwardWithRenderingLayersPass", "m_RenderTransparentForwardPass" };
        private static readonly Lazy<ConsumerAccess> Consumers = new Lazy<ConsumerAccess>(() => new ConsumerAccess());
        private readonly UniversalRenderer renderer;
        internal readonly PreviewNativeStockTagHandoff StockBaseline;
        private readonly FieldInfo tagsField, opaqueField;
        private readonly ConsumerAccess consumers;
        private readonly Entry[] entries;
        private bool applied, disposed;
        internal bool IsApplied => applied && !disposed;
        internal bool NeedsTransparency => consumers.NeedsTransparency(renderer);
        internal PreviewNativeStockCapturePartition NullableTransparentSupplement { get; private set; }
        internal void PrepareNullableTransparentSupplement()
        {
            if (NullableTransparentSupplement == null)
            {
                if (role != Role.NullableStatic || !IsApplied)
                    throw new NotSupportedException("A nullable stock tag reservation is required for supplemental transparents.");
                NullableTransparentSupplement = PreviewNativeStockCapturePartition.CreateWholeTransparent(this, null);
            }
        }
        private sealed class Entry
        {
            internal FieldInfo Field;
            internal object Pass;
            internal List<ShaderTagId> List;
            internal ShaderTagId[] Original, Owned, Private;
            internal bool Opaque;
        }
        private sealed class ConsumerAccess
        {
            internal readonly Func<UniversalRenderer, bool> ReadRenderingLayers, NeedsTransparency;

            internal ConsumerAccess()
            {
                var layers = typeof(UniversalRenderer).GetField("m_RenderingLayerProvidesRenderObjectPass", Members);
                var transparency = typeof(UniversalRenderer).GetProperty("needTransparencyPass", Members);
                if (layers?.FieldType != typeof(bool) || transparency?.PropertyType != typeof(bool) || transparency.GetMethod == null)
                    throw new NotSupportedException("Pinned stock color-pass consumer signatures changed.");
                ReadRenderingLayers = PinnedUrpContract.BindFieldGetter<UniversalRenderer, bool>(layers);
                NeedsTransparency = (Func<UniversalRenderer, bool>)transparency.GetMethod.CreateDelegate(typeof(Func<UniversalRenderer, bool>));
            }
        }
        internal PreviewNativeStockTagHandoff(UniversalRenderer renderer, bool currentTransparent = false)
            : this(renderer, currentTransparent ? Role.CurrentTransparent : Role.NullableStatic) { }
        internal static PreviewNativeStockTagHandoff ForRetainedColor(UniversalRenderer renderer, bool preparedCapture,
            PreviewNativeStockTagHandoff stockBaseline = null)
            => new PreviewNativeStockTagHandoff(renderer, Role.RetainedColor, preparedCapture, stockBaseline);
        private PreviewNativeStockTagHandoff(UniversalRenderer renderer, Role role, bool preparedCapture = false,
            PreviewNativeStockTagHandoff stockBaseline = null)
        {
            if (renderer == null) throw new ArgumentNullException(nameof(renderer));
            PinnedUrpContract.Validate(); PinnedUrpContract.ValidateRenderer(renderer, false, true);
            this.renderer = renderer; this.role = role;
            bool currentTransparent = role == Role.CurrentTransparent;
            bool retainedColor = role == Role.RetainedColor;
            StockBaseline = stockBaseline;
            if (stockBaseline != null)
            {
                if (!retainedColor || preparedCapture || stockBaseline.role != Role.NullableStatic
                    || !ReferenceEquals(renderer, stockBaseline.renderer) || !stockBaseline.IsApplied)
                    throw new NotSupportedException("A retained color companion needs the same active nullable stock-tag owner.");
                stockBaseline.Validate();
            }
            var type = typeof(DrawObjectsPass);
            tagsField = type.GetField("m_ShaderTagIdList", Members); opaqueField = type.GetField("m_IsOpaque", Members);
            if (tagsField?.FieldType != typeof(List<ShaderTagId>) || opaqueField?.FieldType != typeof(bool))
                throw new NotSupportedException("Pinned stock color-pass tag/consumer signatures changed.");
            consumers = Consumers.Value;
            var result = new List<Entry>();
            foreach (string name in Fields)
            {
                var field = typeof(UniversalRenderer).GetField(name, Members);
                if (field == null || !type.IsAssignableFrom(field.FieldType))
                    throw new NotSupportedException("Pinned stock color-pass owner signature changed: " + name + ".");
                var pass = field.GetValue(renderer);
                if (pass == null || result.Any(entry => ReferenceEquals(entry.Pass, pass))) continue;
                var list = (List<ShaderTagId>)tagsField.GetValue(pass);
                if (list == null || list.Count == 0 || list.Count + (retainedColor ? (preparedCapture ? 2 : 1) : MaximumCameraPasses) > DrawingSettings.maxShaderPasses
                    || list.Any(tag => stockBaseline == null && IsCameraTag(tag) || (currentTransparent || retainedColor) && tag.name == PreviewCurrentUrpForwardArtifact.CameraTag
                        || tag.name == PreparedRetainedStockCameraShader.ColorPassTag))
                    throw new NotSupportedException("Stock tags have no exclusive bounded private camera-tag reservation.");
                bool opaque = (bool)opaqueField.GetValue(pass);
                var extra = retainedColor ? (preparedCapture
                    ? new[] { new ShaderTagId(PreparedRetainedStockCameraShader.ColorPassTag), RuntimeTags.CameraPassIds[0] }
                    : new[] { new ShaderTagId(PreparedRetainedStockCameraShader.ColorPassTag) }) : currentTransparent
                    ? (opaque ? Enumerable.Empty<ShaderTagId>() : new[] { new ShaderTagId(PreviewCurrentUrpForwardArtifact.CameraTag) })
                    : RuntimeTags.CameraPassIds;
                var privateTags = extra.ToArray();
                var owned = list.Concat(privateTags).ToArray();
                if (owned.Length > DrawingSettings.maxShaderPasses)
                    throw new NotSupportedException("The exact transparent stock tag list has no bounded current-forward reservation.");
                result.Add(new Entry { Field = field, Pass = pass, List = list, Original = list.ToArray(), Owned = owned, Private = privateTags, Opaque = opaque });
            }
            entries = result.ToArray();
            if (!entries.Any(entry => entry.Opaque) || !entries.Any(entry => !entry.Opaque))
                throw new NotSupportedException("Both stock color queues require exact private tag owners.");
        }
        internal void Apply()
        {
            if (applied || disposed) throw new InvalidOperationException("Stock camera tags can be claimed once.");
            Validate(); applied = true;
            try { foreach (var entry in entries) { entry.List.Clear(); entry.List.AddRange(entry.Owned); } }
            catch { Dispose(); throw; }
        }
        internal void Unapply()
        {
            Validate();
            if (!applied) return;
            foreach (var entry in entries) { entry.List.Clear(); entry.List.AddRange(entry.Original); }
            applied = false; Validate();
        }
        internal void Validate()
        {
            if (disposed) throw new ObjectDisposedException(nameof(PreviewNativeStockTagHandoff));
            RequireStockBaseline();
            PinnedUrpContract.ValidateRenderer(renderer, true, true);
            foreach (var entry in entries)
                if (!ReferenceEquals(entry.Field.GetValue(renderer), entry.Pass)
                    || !ReferenceEquals(tagsField.GetValue(entry.Pass), entry.List)
                    || !SameTags(entry.List, applied ? entry.Owned : entry.Original))
                    throw new NotSupportedException("Stock camera-pass tags or owner identity changed; retire the private tag reservation.");
        }
        internal bool ValidateActivePass(bool transparent, RenderPassEvent inputEvent, bool afterOpaqueCopy = false, bool requireDefaultUnlit = false)
        {
            Validate();
            // RenderGraph invokes these consumers directly in OnMainRendering; the
            // activeRenderPassQueue contains custom passes and is not a stock-pass witness.
            string field = transparent ? "m_RenderTransparentForwardPass"
                : consumers.ReadRenderingLayers(renderer) ? "m_RenderOpaqueForwardWithRenderingLayersPass" : "m_RenderOpaqueForwardPass";
            var consumer = FindPass(field);
            var expectedEvent = transparent ? RenderPassEvent.BeforeRenderingTransparents : RenderPassEvent.BeforeRenderingOpaques;
            if (consumer == null || consumer.Opaque == transparent || (afterOpaqueCopy
                ? !transparent || inputEvent < expectedEvent || inputEvent >= RenderPassEvent.AfterRenderingTransparents
                : inputEvent >= expectedEvent) || requireDefaultUnlit && !consumer.Original.Contains(new ShaderTagId("SRPDefaultUnlit")))
                throw new NotSupportedException("Native carrier preparation lost its exact later Forward stock color-list consumer or required untagged-pass selection."
                    + $" Field={field}, present={consumer != null}, opaque={consumer?.Opaque}, transparent={transparent},"
                    + $" inputEvent={inputEvent}({(int)inputEvent}), expectedEvent={expectedEvent}({(int)expectedEvent}),"
                    + $" afterOpaqueCopy={afterOpaqueCopy}, requireDefaultUnlit={requireDefaultUnlit},"
                    + $" renderingLayers={consumers.ReadRenderingLayers(renderer)},"
                    + " originalTags=[" + (consumer == null ? "<missing>" : string.Join(",", consumer.Original.Select(tag => tag.name)))
                    + "], ownedTags=[" + (consumer == null ? "<missing>" : string.Join(",", consumer.Owned.Select(tag => tag.name))) + "].");
            return !transparent || consumers.NeedsTransparency(renderer);
        }
        internal bool ValidateActiveTransparentConsumer()
        {
            Validate(); CapturePass(false);
            // The distinct current-stock scheduler proves actual execution order;
            // its final custom499 pass is before native transparency despite the
            // native pass's BeforeRenderingTransparents(450) event label.
            return consumers.NeedsTransparency(renderer);
        }
        private Entry CapturePass(bool opaque)
        {
            if (opaque && consumers.ReadRenderingLayers(renderer))
                throw new NotSupportedException("Opaque capture has no equivalent rendering-layer MRT stock continuation.");
            string field = opaque ? "m_RenderOpaqueForwardPass" : "m_RenderTransparentForwardPass";
            var entry = FindPass(field);
            if (entry == null || entry.Opaque != opaque || entry.Pass.GetType() != typeof(DrawObjectsPass))
                throw new NotSupportedException("Capture needs the exact active stock DrawObjectsPass owner.");
            return entry;
        }
        private Entry FindPass(string field)
        {
            foreach (var entry in entries)
                if (entry.Field.Name == field) return entry;
            return null;
        }
        internal static bool SameTags(IReadOnlyList<ShaderTagId> actual, IReadOnlyList<ShaderTagId> expected)
        {
            int count = actual.Count;
            if (count != expected.Count) return false;
            for (int index = 0; index < count; index++)
                if (!actual[index].Equals(expected[index])) return false;
            return true;
        }
        internal object BorrowCapturePass(bool opaque, out ShaderTagId[] original)
        {
            Validate(); var entry = CapturePass(opaque);
            original = (ShaderTagId[])entry.Original.Clone(); return entry.Pass;
        }
        internal void ValidateCapturePass(object pass, bool opaque)
        {
            Validate();
            if (!ReferenceEquals(CapturePass(opaque).Pass, pass))
                throw new NotSupportedException("The active stock capture consumer changed during its filter lease.");
        }
        internal void ValidatePartitionedCapturePass(object pass, bool opaque, IReadOnlyList<ShaderTagId> temporaryTags)
        {
            if (disposed || temporaryTags == null || (IsRetainedColor ? applied : !applied))
                throw new NotSupportedException("The temporary stock capture tags have no live exact reservation.");
            RequireStockBaseline();
            PinnedUrpContract.ValidateRenderer(renderer, true, true);
            var capture = CapturePass(opaque);
            if (!ReferenceEquals(capture.Pass, pass))
                throw new NotSupportedException("The actual stock reflection consumer changed during partition recording.");
            if (IsRetainedColor && !SameTags(temporaryTags, capture.Owned) && !SameTags(temporaryTags, capture.Private))
                throw new NotSupportedException("Retained reflection requires the exact combined or private-only reserved query tags.");
            // Retained stock changes only this query's tags; other native passes
            // retain their original domain throughout the temporary constructor.
            foreach (var entry in entries)
                if (!ReferenceEquals(entry.Field.GetValue(renderer), entry.Pass)
                    || !ReferenceEquals(tagsField.GetValue(entry.Pass), entry.List)
                    || !SameTags(entry.List, ReferenceEquals(entry, capture) ? temporaryTags
                        : IsRetainedColor ? entry.Original : entry.Owned))
                    throw new NotSupportedException("The stock reflection partition changed a pass/tag owner outside its exact temporary lease.");
        }
        private void RequireStockBaseline()
        {
            if (StockBaseline != null && !StockBaseline.IsApplied)
                throw new NotSupportedException("The inherited stock-tag owner retired before its retained trail companion.");
        }
        public void Dispose()
        {
            if (disposed) return; disposed = true;
            NullableTransparentSupplement = null;
            if (!applied) return;
            foreach (var entry in entries)
                if (ReferenceEquals(tagsField.GetValue(entry.Pass), entry.List) && SameTags(entry.List, entry.Owned))
                { entry.List.Clear(); entry.List.AddRange(entry.Original); }
        }
    }
}
