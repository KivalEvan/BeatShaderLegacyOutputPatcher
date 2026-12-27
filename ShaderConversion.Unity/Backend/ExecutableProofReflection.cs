using System;
using System.IO;
using System.Linq;
using System.Reflection;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        // Executable-analysis and conversion proofs still inspect internal Core
        // models. Layout and Unity-envelope metadata use ShaderMetadataAccess.
        private const BindingFlags ProofMembers = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

        private static object ProofMember(object value, string name) => value.GetType().GetField(name, ProofMembers)?.GetValue(value)
            ?? value.GetType().GetProperty(name, ProofMembers)?.GetValue(value);

        private static object InvokeProof(Type type, string method, params object[] values)
        {
            var candidate = type.GetMethods(ProofMembers).Single(member => member.IsStatic && member.Name == method
                && member.GetParameters().Length == values.Length
                && member.GetParameters().Select((parameter, index) => values[index] == null
                    ? !parameter.ParameterType.IsValueType || Nullable.GetUnderlyingType(parameter.ParameterType) != null
                    : parameter.ParameterType.IsInstanceOfType(values[index])).All(matches => matches));
            try { return candidate.Invoke(null, values); }
            catch (TargetInvocationException error)
            { throw new InvalidDataException("Exact shader executable proof failed: " + error.InnerException?.Message, error.InnerException); }
        }
    }
}
