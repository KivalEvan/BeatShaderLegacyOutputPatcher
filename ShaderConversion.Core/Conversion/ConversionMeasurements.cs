using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace ShaderConversion.Core
{
    /// <summary>Opt-in request-local timing and work accounting. No recorder exists unless the host creates and activates one.</summary>
    /// <remarks>Ambient activation follows ExecutionContext, including Task.Run. Hosts must not suppress its flow when measuring workers.
    /// Measurements never retain input buffers or Unity objects. Disabled calls read the ambient context and allocate no scope.
    /// Span completion means only that the instrumented scope ended; it does not imply success or native resource retirement.</remarks>
    public static class ConversionMeasurements
    {
        private static readonly AsyncLocal<Context> Ambient = new AsyncLocal<Context>();
        internal sealed class Context
        {
            internal ConversionMeasurementSession Session;
            internal long Parent;
        }

        /// <summary>Creates an independent recorder. Activate it around the request to include library instrumentation.</summary>
        /// <param name="requestName">Host-defined request label; no filename or input identity is inferred.</param>
        public static ConversionMeasurementSession CreateRequest(string requestName) => new ConversionMeasurementSession(requestName);

        /// <summary>True only while a host-owned recorder is active in this execution context.</summary>
        public static bool IsEnabled => Ambient.Value != null;

        /// <summary>The recorder active in this execution context, or null. Its lifetime remains owned by the host.</summary>
        public static ConversionMeasurementSession CurrentSession => Ambient.Value?.Session;

        /// <summary>Starts a nested monotonic span, or returns null when disabled. Dispose in stack order in the creating execution context.</summary>
        /// <param name="name">Stable operation name. It describes work, not its success.</param>
        public static IDisposable BeginSpan(string name)
        {
            var context = Ambient.Value;
            return context == null ? null : BeginEnabledSpan(context, name);
        }

        private static IDisposable BeginEnabledSpan(Context context, string name)
        {
            var span = context.Session.StartSpan(name, context.Parent);
            var current = new Context { Session = context.Session, Parent = span.Id };
            Ambient.Value = current;
            return new ActionScope(() => { span.Dispose(); if (ReferenceEquals(Ambient.Value, current)) Ambient.Value = context; });
        }

        /// <summary>Adds actual work to a request counter. Names should include the unit and distinguish attempts from completions.</summary>
        public static void Add(string name, long amount = 1) => Ambient.Value?.Session.Add(name, amount);

        internal static IDisposable Activate(ConversionMeasurementSession session, long parent)
        {
            var previous = Ambient.Value;
            Ambient.Value = new Context { Session = session, Parent = parent };
            return new ActionScope(() => Ambient.Value = previous);
        }

        private sealed class ActionScope : IDisposable
        {
            private Action action;
            internal ActionScope(Action value) { action = value; }
            public void Dispose() => Interlocked.Exchange(ref action, null)?.Invoke();
        }
    }

    /// <summary>A thread-safe recorder owned by one logical request. Snapshots contain immutable values and no mutable inputs.</summary>
    /// <remarks>Dispose ends the owner's request interval, not child work. Late workers may finish their scopes and counters afterward;
    /// capture again after joining them. This recorder neither owns cancellation nor cancels or releases native resources.</remarks>
    public sealed class ConversionMeasurementSession : IDisposable
    {
        private readonly object gate = new object();
        private readonly List<SpanData> spans = new List<SpanData>();
        private readonly Dictionary<string, long> counters = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> unavailable = new Dictionary<string, string>(StringComparer.Ordinal);
        private long nextId;
        private readonly SpanHandle request;
        private sealed class SpanData { internal long Id, Parent, Start; internal long? End; internal string Name; }

        internal ConversionMeasurementSession(string name)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("A measurement request name is required.", nameof(name));
            RequestName = name;
            request = StartSpan("request", 0);
            SetUnavailable("cancellation-lifecycle-timestamps", "This recorder does not own or register cancellation tokens. Selected hosts count requested/observed cancellation, without complete lifecycle timing.");
        }

        /// <summary>Gets the label provided by the host. It is not an artifact identity.</summary>
        public string RequestName { get; }

        /// <summary>Activates instrumentation beneath this request on the current execution context. Dispose on that same context.</summary>
        public IDisposable Activate() => ConversionMeasurements.Activate(this, request.Id);

        /// <summary>Starts an explicit span for coroutine or host lifecycle work. A zero parent selects the request span.</summary>
        /// <param name="name">Stable operation name.</param><param name="parentSpanId">Parent in this recorder, or zero for the request.</param>
        /// <returns>A thread-safe idempotent scope. Disposing it records scope end only.</returns>
        public SpanHandle StartSpan(string name, long parentSpanId = 0)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("A span name is required.", nameof(name));
            lock (gate)
            {
                var parent = parentSpanId == 0 ? request?.Id ?? 0 : parentSpanId;
                if (parent != 0 && (parent < 1 || parent > nextId)) throw new ArgumentException("Parent ID does not exist in this recorder.", nameof(parentSpanId));
                var data = new SpanData { Id = ++nextId, Parent = parent, Name = name, Start = Stopwatch.GetTimestamp() };
                spans.Add(data);
                return new SpanHandle(this, data.Id);
            }
        }

        /// <summary>Activates an explicit span as parent context for synchronous/async library calls; late work may follow an ended span.</summary>
        /// <param name="span">A scope belonging to this recorder.</param>
        public IDisposable Activate(SpanHandle span)
        {
            if (span == null || !ReferenceEquals(span.Owner, this)) throw new ArgumentException("Span belongs to another recorder.", nameof(span));
            return ConversionMeasurements.Activate(this, span.Id);
        }

        /// <summary>Adds an observed count or byte quantity. No input buffers or artifact identity are stored.</summary>
        public void Add(string name, long amount = 1)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("A counter name is required.", nameof(name));
            lock (gate) { counters.TryGetValue(name, out var value); counters[name] = value + amount; }
        }

        /// <summary>Records a metric that this host cannot establish, instead of inventing a numeric zero.</summary>
        public void SetUnavailable(string name, string reason)
        {
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(reason)) throw new ArgumentException("Metric and reason are required.");
            lock (gate) unavailable[name] = reason;
        }

        /// <summary>Copies immutable values under a lock. Open spans use the capture time and remain explicitly open.</summary>
        /// <remarks>Exclusive ticks subtract the union of direct-child intervals, clipped to the parent's interval.
        /// Overlapping spans must not be summed as request wall time. Capture and serialization costs can be measured by the host separately.</remarks>
        public ConversionMeasurementSnapshot Capture()
        {
            lock (gate)
            {
                long captured = Stopwatch.GetTimestamp();
                var values = new List<ConversionSpanSnapshot>(spans.Count);
                var children = spans.ToLookup(s => s.Parent);
                foreach (var span in spans)
                {
                    long end = span.End ?? captured, childTicks = 0, coveredTo = span.Start;
                    foreach (var child in children[span.Id].OrderBy(s => s.Start))
                    {
                        long start = Math.Max(span.Start, child.Start), childEnd = Math.Min(end, child.End ?? captured);
                        if (childEnd <= start) continue;
                        childTicks += Math.Max(0, childEnd - Math.Max(start, coveredTo));
                        coveredTo = Math.Max(coveredTo, childEnd);
                    }
                    values.Add(new ConversionSpanSnapshot(span.Id, span.Parent, span.Name, span.Start, span.End,
                        end - span.Start, Math.Max(0, end - span.Start - childTicks)));
                }
                return new ConversionMeasurementSnapshot(RequestName, captured, values,
                    new Dictionary<string, long>(counters, StringComparer.Ordinal), new Dictionary<string, string>(unavailable, StringComparer.Ordinal));
            }
        }

        /// <summary>Ends only the request owner's scope. Does not join workers, freeze the recorder, or establish native retirement.</summary>
        public void Dispose() => request.Dispose();

        private void End(long id)
        { lock (gate) { var span = spans[(int)id - 1]; if (!span.End.HasValue) span.End = Stopwatch.GetTimestamp(); } }

        /// <summary>Idempotent handle for one observed interval; may be ended from another thread.</summary>
        public sealed class SpanHandle : IDisposable
        {
            internal ConversionMeasurementSession Owner { get; }
            /// <summary>Request-local span identity, usable as an explicit parent.</summary>
            public long Id { get; }
            internal SpanHandle(ConversionMeasurementSession owner, long id) { Owner = owner; Id = id; }
            /// <summary>Records scope end. It makes no success or resource-release claim.</summary>
            public void Dispose() => Owner.End(Id);
        }
    }

    /// <summary>Immutable point-in-time measurement values. Timestamps and durations use Stopwatch ticks and its supplied frequency.</summary>
    public sealed class ConversionMeasurementSnapshot
    {
        /// <summary>Host request label.</summary>
        public string RequestName { get; }
        /// <summary>Stopwatch ticks per second in this process.</summary>
        public long TimestampFrequency => Stopwatch.Frequency;
        /// <summary>Capture timestamp, meaningful only within this process.</summary>
        public long CapturedTimestamp { get; }
        /// <summary>Immutable span records, including still-open work.</summary>
        public IReadOnlyList<ConversionSpanSnapshot> Spans { get; }
        /// <summary>Observed named counts. A missing key means unobserved, not zero work.</summary>
        public IReadOnlyDictionary<string, long> Counters { get; }
        /// <summary>Unavailable metrics and the host's reason.</summary>
        public IReadOnlyDictionary<string, string> UnavailableMetrics { get; }
        internal ConversionMeasurementSnapshot(string name, long captured, List<ConversionSpanSnapshot> spans,
            Dictionary<string, long> counters, Dictionary<string, string> unavailable)
        { RequestName = name; CapturedTimestamp = captured; Spans = spans.AsReadOnly(); Counters = new ReadOnlyDictionary<string, long>(counters); UnavailableMetrics = new ReadOnlyDictionary<string, string>(unavailable); }
    }

    /// <summary>Immutable interval. EndTimestamp is absent for live work, including work continuing after request disposal.</summary>
    public sealed class ConversionSpanSnapshot
    {
        /// <summary>Request-local identity.</summary>
        public long Id { get; }
        /// <summary>Request-local parent, or zero for the root.</summary>
        public long ParentId { get; }
        /// <summary>Instrumented operation name.</summary>
        public string Name { get; }
        /// <summary>Monotonic start timestamp.</summary>
        public long StartTimestamp { get; }
        /// <summary>Monotonic scope-end timestamp, absent while open.</summary>
        public long? EndTimestamp { get; }
        /// <summary>Elapsed ticks through scope end or capture, including child intervals.</summary>
        public long InclusiveTicks { get; }
        /// <summary>Inclusive ticks excluding the union of direct-child intervals.</summary>
        public long ExclusiveTicks { get; }
        internal ConversionSpanSnapshot(long id, long parent, string name, long start, long? end, long inclusive, long exclusive)
        { Id = id; ParentId = parent; Name = name; StartTimestamp = start; EndTimestamp = end; InclusiveTicks = inclusive; ExclusiveTicks = exclusive; }
    }
}
