using System;

namespace ShaderConversion.Core
{
    /// <summary>Closed original SM5 triangle tessellation stage plan; native addresses and shader arithmetic remain unchanged.</summary>
    /// <remarks>This is offline conversion evidence, never a native draw provider or runtime admission. The caller qualifies the
    /// original exclusive sixteen-byte Int32 eye group, whole native resources, paired selectors and every four-stage link.</remarks>
    public sealed class OriginalTessellationStagePlan
    {
        /// <summary>Creates a plan for an original VS, HS, DS or PS and a fresh shared control-point eye register.</summary>
        /// <param name="stage">DXBC stage: 1 vertex, 3 hull, 4 domain or 0 pixel.</param>
        /// <param name="native">Unrelocated native bindings. Its stage is 1 for VS/HS/DS or 0 for PS; its stereo flag identifies SPS.</param>
        /// <param name="eyeControlPointRegister">Fresh register absent from every original VS output, HS input/output and DS input.</param>
        public OriginalTessellationStagePlan(int stage, ProgramRetargetingPlan native, int eyeControlPointRegister)
        {
            if (stage != 0 && stage != 1 && stage != 3 && stage != 4) throw new ArgumentOutOfRangeException(nameof(stage));
            Native = native ?? throw new ArgumentNullException(nameof(native));
            if (eyeControlPointRegister < 0 || eyeControlPointRegister >= 32) throw new ArgumentOutOfRangeException(nameof(eyeControlPointRegister));
            Stage = stage; EyeControlPointRegister = eyeControlPointRegister;
        }
        /// <summary>Original DXBC stage; never changes when converted.</summary>
        public int Stage { get; }
        /// <summary>Exact whole-source resource bindings; no address relocation or semantic aliases.</summary>
        public ProgramRetargetingPlan Native { get; }
        /// <summary>Fresh UInt32 scalar-x control-point carrier shared by VS, implicit HS passthrough and DS.</summary>
        public int EyeControlPointRegister { get; }
        /// <summary>Always false. Native patch topology, instanced draw delivery and stage/device services remain unfulfilled.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }
}
