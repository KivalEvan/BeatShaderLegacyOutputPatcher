using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion
{
    /// <summary>A rejected conversion route and any rejected alternatives it tried.</summary>
    /// <remarks>Only attempted routes are recorded. Their order is selection order, not a ranking of likely causes.</remarks>
    public sealed class ShaderRuleAttempt
    {
        internal ShaderRuleAttempt(string rule, UnsupportedShaderException rejection, ShaderConversionLocation location = null)
        { Rule = rule; Message = rejection.Message; Attempts = rejection.RuleAttempts; Location = location; }

        /// <summary>Name of the attempted conversion route.</summary>
        public string Rule { get; }
        /// <summary>The route's original rejection, including nested alternatives when present.</summary>
        public string Message { get; }
        /// <summary>Rejected alternatives inside this route, in attempt order. Empty for a leaf rejection.</summary>
        public IReadOnlyList<ShaderRuleAttempt> Attempts { get; }
        /// <summary>Exact operation location when supplied by the graph coordinator; null for older standalone routes.</summary>
        public ShaderConversionLocation Location { get; }
    }

    /// <summary>Immutable diagnostic location of one conversion operation; never a conversion capability.</summary>
    public sealed class ShaderConversionLocation
    {
        internal ShaderConversionLocation(string stage, string route = null, string archive = null,
            string memberId = null, string serializedFile = null, long? shaderPathId = null)
        { Stage = stage; Route = route; Archive = archive; MemberId = memberId; SerializedFile = serializedFile; ShaderPathId = shaderPathId; }
        /// <summary>Actual operation stage.</summary>
        public string Stage { get; }
        /// <summary>Attempted conversion or preservation route, when known.</summary>
        public string Route { get; }
        /// <summary>Actual archive role, or null for a cross-archive operation.</summary>
        public string Archive { get; }
        /// <summary>Actual member binding key, or null for an archive-wide operation.</summary>
        public string MemberId { get; }
        /// <summary>Exact serialized member name, when known.</summary>
        public string SerializedFile { get; }
        /// <summary>Actual source object identity, or null for member/archive operations.</summary>
        public long? ObjectPathId => ShaderPathId;
        /// <summary>Legacy Shader-oriented name for ObjectPathId. Graph pointer/preservation operations can concern another class.</summary>
        public long? ShaderPathId { get; }
    }

    internal static class ShaderRuleDiagnostics
    {
        internal static UnsupportedShaderException Rejected(params ShaderRuleAttempt[] attempts)
        {
            var snapshot = Array.AsReadOnly((ShaderRuleAttempt[])attempts.Clone());
            return new UnsupportedShaderException("No supported shader conversion route completed. "
                + string.Join(" | ", snapshot.Select(attempt => attempt.Rule + ": " + attempt.Message)), snapshot);
        }
    }
}
