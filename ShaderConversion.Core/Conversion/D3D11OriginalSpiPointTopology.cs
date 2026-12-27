using System;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Explicit approximation of a contradictory triangle-tessellator to point-geometry source link.</summary>
    /// <remarks>This changes only the Hull output-topology declaration in a compatibility copy. It is not source parity:
    /// tessellation density and placement may change. The caller must opt in, retain every original program and validate
    /// the entire resulting stage chain. Native topology, draw inputs and execution remain unadmitted.</remarks>
    public static class D3D11OriginalSpiPointTopology
    {
        /// <summary>Creates a point-output Hull copy only when its original CW/CCW triangle output conflicts with an exact point GS input.</summary>
        /// <param name="hull">Original SM5 Hull container; copied and never modified.</param>
        /// <param name="geometry">Exact original downstream geometry container; copied and never modified.</param>
        /// <returns>The declaration-only compatibility derivative, or typed rejection. This alone proves no complete pipeline.</returns>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        public static StageConversionResult Convert(byte[] hull, byte[] geometry)
        {
            if (hull == null || geometry == null) throw new ArgumentNullException();
            try
            {
                var h = DxbcOriginalPipelineFormat.Parse((byte[])hull.Clone(), 3);
                var g = DxbcOriginalPipelineFormat.Parse((byte[])geometry.Clone(), 2);
                var topology = h.Shader.Instructions.Where(i => i.Opcode == 151).ToArray();
                var primitive = g.Shader.Instructions.Where(i => i.Opcode == 93).ToArray();
                Require(topology.Length == 1 && topology[0].Words.Length == 1
                    && (topology[0].Words[0] == 0x01001897u || topology[0].Words[0] == 0x01002097u)
                    && primitive.Length == 1 && primitive[0].Words.SequenceEqual(new[] { 0x0100085du }),
                    "Point-topology approximation requires an exact original triangle-CW/CCW Hull to point GS contradiction");
                Require(h.Shader.Instructions.Where(i => i.Opcode == 115 || i.Opcode == 116).All(i => topology[0].Offset < i.Offset),
                    "Point-topology declaration must precede every phase insertion so its original token offset is unchanged");
                var code = h.Sections.Single(s => s.Tag == "SHEX"); var changed = (byte[])code.Data.Clone();
                WriteUInt32(changed, topology[0].Offset * 4, 0x01000897u);
                var output = SerializeContainer(h.Sections.Select(s => s == code ? new Section(s.Tag, changed) : s).ToArray());
                var corrected = DxbcOriginalPipelineFormat.Parse(output, 3);
                RequireValid(corrected.Shader.Instructions.Length == h.Shader.Instructions.Length
                    && h.Shader.Instructions.Zip(corrected.Shader.Instructions, (a, b) => a == topology[0]
                        ? b.Words.SequenceEqual(new[] { 0x01000897u }) : a.Words.SequenceEqual(b.Words)).All(v => v),
                    "Point-topology derivative changed an unrelated instruction");
                return new StageConversionResult(output, new StageConversionReport { VersionToken = h.Shader.Version, Stage = "Hull",
                    OriginalInstructionCount = h.Shader.Instructions.Length, UnchangedOriginalInstructionCount = h.Shader.Instructions.Length - 1,
                    ChangedOriginalInstructionOffsets = Array.AsReadOnly(new[] { topology[0].Offset }), InsertedInstructionCount = 0,
                    EyeInputRegister = -1, EyeOutputRegister = -1 }, new string[0]);
            }
            catch (UnsupportedProgramException e) { return new StageConversionResult(null, null, new[] { e.Message }, e.Kind); }
        }
    }
}
