using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AssetsTools.NET;
using ShaderConversion.Core;
using ShaderConversion.Experimental.BundleIdentity;

namespace ShaderConversion.Unity
{
    public sealed partial class PreparedCacheRetention
    {
        private static readonly bool SupportedLayout = IntPtr.Size == 8 && Type.GetType("Mono.Runtime") != null;

        /// <summary>Tries to estimate a complete standalone preparation on 64-bit Mono and watch its retained storage.</summary>
        /// <remarks>Call on a worker after the first owned native binding finishes, with the original, producer-owned
        /// receipts. Unknown layouts, live objects, partial graphs and unsupported retained state return null. Do not
        /// mutate a prepared receipt after publishing it. Tracked deferred packs and memoized proof growth retire the
        /// cache entry before the producer commits the additional storage. The callback must not access that producer.</remarks>
        public static PreparedCacheRetention TryCaptureStandalone(BundleConversionResult conversion,
            ConvertedShaderAddressCatalog catalog, PreparedCurrentUrpForwardBundle forward,
            PreparedParticleShapeTextureInputs particles, long maximumBytes, CancellationToken cancellationToken = default)
        {
            if (!SupportedLayout || conversion == null || !conversion.Success || catalog == null || forward == null
                || forward.GraphContentPlan != null || maximumBytes <= 0) return null;
            var result = new PreparedCacheRetention();
            bool captured = false;
            try
            {
                var meter = new Meter(result, maximumBytes, cancellationToken);
                if (meter.Measure(conversion, catalog, forward, particles))
                {
                    result.EstimatedBytes = meter.Bytes;
                    captured = true;
                    return result;
                }
            }
            catch (Exception error) when (error is ArgumentException || error is NotSupportedException || error is MemberAccessException)
            {
                // A platform or private framework layout that cannot be inspected does not opt in.
            }
            finally { if (!captured) result.Dispose(); }
            return null;
        }

        private sealed class Meter
        {
            // Overshoot ordinary 64-bit Mono headers/alignment, including small boxed values and arrays.
            private const int ObjectHeader = 24, ArrayHeader = 40, StringHeader = 32, MaximumVisits = 250000;
            private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            private static readonly Assembly backend = typeof(BundleConversionResult).Assembly;
            private static readonly Assembly core = typeof(ConversionMeasurements).Assembly;
            private static readonly Assembly adapter = typeof(PreparedCacheRetention).Assembly;
            private static readonly Assembly assetsTools = typeof(AssetTypeValueField).Assembly;
            private static readonly Assembly system = typeof(Uri).Assembly, systemCore = typeof(Enumerable).Assembly, runtime = typeof(object).Assembly;

            private readonly PreparedCacheRetention watch;
            private readonly long limit;
            private readonly CancellationToken token;
            private readonly Dictionary<Type, Layout> layouts = new Dictionary<Type, Layout>();
            private readonly HashSet<object> seen = new HashSet<object>(ReferenceIdentity.Instance);
            private readonly HashSet<object> knownLazy = new HashSet<object>(ReferenceIdentity.Instance);
            private readonly Stack<Node> pending = new Stack<Node>();
            private int visits;
            private bool rejected;
            internal long Bytes { get; private set; }

            internal Meter(PreparedCacheRetention watch, long limit, CancellationToken token)
            { this.watch = watch; this.limit = limit; this.token = token; }

            internal bool Measure(params object[] roots)
            {
                foreach (object root in roots) Queue(root);
                while (!rejected && pending.Count != 0)
                {
                    if ((pending.Count & 255) == 0 || (visits & 1023) == 0) token.ThrowIfCancellationRequested();
                    Visit(pending.Pop());
                }
                token.ThrowIfCancellationRequested();
                return !rejected && watch.IsCurrent;
            }

            private void Charge(long bytes)
            {
                if (bytes < 0 || bytes > limit - Bytes) rejected = true;
                else Bytes += bytes;
            }

            private void Queue(object value, bool inline = false)
            {
                if (rejected || value == null || !inline && !seen.Add(value)) return;
                if (++visits > MaximumVisits) { rejected = true; return; }
                pending.Push(new Node(value, inline));
            }

            private void Visit(Node node)
            {
                object value = node.Value;
                Type type = value.GetType();
                if (value is string text) { Charge(Align(StringHeader + 2L * (text.Length + 1L))); return; }
                if (value is Array array)
                {
                    if (array.Rank != 1 || array.GetLowerBound(0) != 0) { rejected = true; return; }
                    Type element = type.GetElementType();
                    var fields = element.IsValueType ? GetLayout(element) : null;
                    Charge(Align(ArrayHeader + array.LongLength * (fields?.Size ?? 8)));
                    if (!rejected && (fields == null || fields.References.Count != 0))
                        foreach (object item in array)
                        {
                            Queue(item, element.IsValueType);
                            if (rejected) break;
                        }
                    return;
                }
                if (value is Delegate callable)
                {
                    Charge(160);
                    var list = callable.GetInvocationList();
                    if (list.Length == 1) Queue(callable.Target);
                    else
                    {
                        Charge(ArrayHeader + 8L * list.Length);
                        foreach (var item in list) Queue(item);
                    }
                    return;
                }
                if (value is UnityEngine.Object || value is MemberInfo || value is Assembly || value is Module
                    || value is Stream || value is SafeHandle || value is Task || value is Thread)
                { rejected = true; return; }

                if (value is PreparationArchive archive)
                {
                    if (!PreparedStorageGrowth.Watch(archive, watch)) { rejected = true; return; }
                    if (archive.RetainedPack != null) knownLazy.Add(archive.RetainedPack);
                    ReserveHash(archive.RetainedHash);
                    ReserveHash(archive.RetainedExpandedProofHash);
                }
                else if (value is PreparedCurrentUrpForwardBundle || value is PreviewMaterialPassFamily.SerializedCohortCache)
                {
                    if (!PreparedStorageGrowth.Watch(value, watch)) { rejected = true; return; }
                }
                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Lazy<>) && !knownLazy.Contains(value))
                { rejected = true; return; }

                var layout = GetLayout(type);
                if (!node.Inline) Charge(Align(ObjectHeader + layout.Size));
                if (!rejected)
                    foreach (var field in layout.References) Queue(field.GetValue(value), field.FieldType.IsValueType);
            }

            private void ReserveHash(Lazy<string> hash)
            {
                if (hash == null || !knownLazy.Add(hash) || hash.IsValueCreated) return;
                Charge(Align(StringHeader + 2L * 65));
            }

            private Layout GetLayout(Type type)
            {
                if (layouts.TryGetValue(type, out var layout)) return layout;
                layout = new Layout();
                layouts.Add(type, layout);
                if (type.IsEnum) { layout.Size = GetLayout(Enum.GetUnderlyingType(type)).Size; return layout; }
                if (type == typeof(bool) || type == typeof(byte) || type == typeof(sbyte)) { layout.Size = 1; return layout; }
                if (type == typeof(char) || type == typeof(short) || type == typeof(ushort)) { layout.Size = 2; return layout; }
                if (type == typeof(float) || type == typeof(int) || type == typeof(uint)) { layout.Size = 4; return layout; }
                if (type.IsPrimitive || type.IsPointer || type == typeof(decimal))
                { layout.Size = type == typeof(decimal) ? 16 : 8; return layout; }
                var owner = type.Assembly;
                if (!(owner == adapter || owner == backend || owner == core || owner == assetsTools
                    || owner == runtime || owner == system || owner == systemCore) || type.IsExplicitLayout)
                { rejected = true; return layout; }
                for (Type t = type; t != null; t = t.BaseType)
                    foreach (var field in t.GetFields(Fields))
                    {
                        Type ft = field.FieldType;
                        if (ft.IsPointer) { layout.Size += 8; continue; }
                        if (!ft.IsValueType) { layout.Size += 8; layout.References.Add(field); continue; }
                        var nested = GetLayout(ft);
                        layout.Size += Align(nested.Size);
                        if (nested.References.Count != 0) layout.References.Add(field);
                    }
                layout.Size = Math.Max(1, Math.Max(layout.Size, type.StructLayoutAttribute?.Size ?? 0));
                return layout;
            }

            private static long Align(long bytes) => (bytes + 7) & ~7L;

            private sealed class Layout
            {
                internal long Size;
                internal readonly List<FieldInfo> References = new List<FieldInfo>();
            }
            private readonly struct Node
            {
                internal readonly object Value;
                internal readonly bool Inline;
                internal Node(object value, bool inline) { Value = value; Inline = inline; }
            }
            private sealed class ReferenceIdentity : IEqualityComparer<object>
            {
                internal static readonly ReferenceIdentity Instance = new ReferenceIdentity();
                bool IEqualityComparer<object>.Equals(object a, object b) => ReferenceEquals(a, b);
                public int GetHashCode(object value) => RuntimeHelpers.GetHashCode(value);
            }
        }
    }
}
