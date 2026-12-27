using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Unity
{
    /// <summary>Exclusive native serialized-member ownership across distinct AssetBundle derivatives.</summary>
    /// <remarks>Acquire before native create. Dispose only after all requests, users, unload and cached-file close have drained.
    /// Hashes do not distinguish two derivatives retaining the same original native member identity.</remarks>
    public sealed class PreviewNativeConsumerReservation : IDisposable
    {
        private static readonly HashSet<string> retained = new HashSet<string>(StringComparer.Ordinal);
        private readonly string[] names;
        private bool released;
        private PreviewNativeConsumerReservation(string[] names) { this.names = names; }
        private static string Key(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Contains("\\")) throw new ArgumentException("An exact serialized archive member name is required.");
            string key = name.Substring(name.LastIndexOf('/') + 1);
            if (key.Length == 0) throw new ArgumentException("A native serialized member identity cannot be empty.");
            return key;
        }
        /// <summary>Reserves every original serialized native member atomically.</summary>
        /// <param name="memberNames">Exact original names, including a preserved optional content/ prefix.</param>
        /// <returns>A retained ownership token; a rejected acquisition reserves nothing.</returns>
        /// <exception cref="ArgumentException">The set is empty or contains duplicate/invalid native identities.</exception>
        /// <exception cref="InvalidOperationException">A previous owner still retains one member.</exception>
        public static PreviewNativeConsumerReservation Acquire(IEnumerable<string> memberNames)
        {
            if (memberNames == null) throw new ArgumentNullException(nameof(memberNames));
            var names = memberNames.Select(Key).ToArray();
            if (names.Length == 0 || names.Distinct(StringComparer.Ordinal).Count() != names.Length)
                throw new ArgumentException("A nonempty distinct native member set is required.");
            lock (retained)
            {
                if (names.Any(retained.Contains)) throw new InvalidOperationException("A native serialized consumer member is still owned by another AssetBundle derivative.");
                foreach (var name in names) retained.Add(name);
            }
            return new PreviewNativeConsumerReservation(names);
        }
        /// <summary>Returns exact supplied names conflicting with retained native identities.</summary>
        /// <param name="memberNames">Candidate serialized names.</param>
        /// <returns>A detached conflict snapshot; no ownership is acquired.</returns>
        public static string[] FindConflicts(IEnumerable<string> memberNames)
        {
            if (memberNames == null) throw new ArgumentNullException(nameof(memberNames));
            lock (retained) return memberNames.Where(name => retained.Contains(Key(name))).ToArray();
        }
        /// <summary>Releases this token after its complete native lifetime has drained; safe to call again.</summary>
        public void Dispose()
        {
            lock (retained)
            {
                if (released) return;
                foreach (var name in names) retained.Remove(name);
                released = true;
            }
        }
    }
}
