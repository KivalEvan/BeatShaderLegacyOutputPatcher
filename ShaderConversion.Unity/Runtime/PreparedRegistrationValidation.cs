namespace ShaderConversion.Unity
{
    /// <summary>Controls when prepared shader registrations repeat structural ownership checks.</summary>
    public enum PreparedShaderValidationPolicy
    {
        /// <summary>Validate during registration; retire and register again after structural changes.</summary>
        AdmissionOnly,
        /// <summary>Repeat structural audits during rendering for explicit diagnostics.</summary>
        ContinuousDiagnostics
    }

    internal sealed class PreparedRegistrationValidation
    {
        private bool approved;
        internal event System.Action Changed;
        internal PreparedShaderValidationPolicy Policy { get; private set; } = PreparedShaderValidationPolicy.ContinuousDiagnostics;
        internal bool RequiresStructuralValidation => !approved || Policy == PreparedShaderValidationPolicy.ContinuousDiagnostics;
        internal bool IsApproved => approved;
        internal void Approve(PreparedShaderValidationPolicy policy) { Policy = policy; approved = true; Changed?.Invoke(); }
        internal void BeginRetirement()
        {
            if (!approved) return;
            approved = false; Changed?.Invoke();
        }
    }
}
