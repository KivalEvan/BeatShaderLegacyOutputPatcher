using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using AssetsTools.NET;
using ShaderConversion.Core;

namespace ShaderConversion.Unity
{
    // The existing converter emits this bounded SPI carrier for ordinary SM4 geometry passes.
    // Qualify every selected executable stage before collecting its independently serviced inputs.
    internal static class PreviewGeometryStageProof
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        private sealed class Program
        {
            internal AssetTypeValueField Record;
            internal object[] Instructions, Inputs, Outputs;
        }

        internal static void Validate(AssetTypeValueField tree, Dictionary<string, AssetTypeValueField[]> records,
            Dictionary<long, string> names, bool legacy, ShaderConversionReport report)
        {
            Require(records.Count == 3 && records.Values.All(stage => stage.Length == 1),
                "Geometry preview requires one exact added SPI vertex/geometry/fragment cohort.");
            Require(report.StageConversions.Count == report.OutputProgramCount - report.OriginalProgramCount,
                "Geometry preview requires complete converted stage/report association.");
            var layout = ShaderMetadataAccess.ReadLayout(tree, legacy ? 8 : 12, legacy ? "2018.1.6f1" : "2019.3.15f1", true, false, failureContext: "Geometry stage executable proof failed: ");
            ValidateStages(layout.TargetPrograms.ToArray(), records, names, legacy, report, true);
        }

        // The ordinary private color pass retains both camera modes. Structural
        // replay has already authenticated the occurrence indices and envelopes.
        internal static void ValidateStock(AssetTypeValueField pass, byte[][] envelopes,
            bool legacy, ShaderConversionReport report)
        {
            var names = PreviewMonoShaderContract.Items(pass, "m_NameIndices").ToDictionary(
                pair => (long)PreviewMonoShaderContract.Number(pair, "second"), pair => PreviewMonoShaderContract.Get(pair, "first").AsString);
            var mono = new Dictionary<string, AssetTypeValueField[]>();
            var stereo = new Dictionary<string, AssetTypeValueField[]>();
            foreach (var stage in report.StructuralStageOccurrences.Stages)
            {
                string key = "prog" + stage.Stage;
                var records = stage.StereoInstancing ? stereo : mono;
                Require(stage.SubShaderIndex == 0 && stage.PassIndex == 0 && !records.ContainsKey(key),
                    "Geometry stock requires an unambiguous stage per camera mode.");
                var record = PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(pass, key), "m_SubPrograms")[stage.AddedRecordIndex];
                records.Add(key, new[] { record });
            }
            Require(mono.Count == 3 && stereo.Count == 3, "Geometry stock requires both complete program triples.");
            ValidateStages(envelopes, mono, names, legacy, report, false);
            ValidateStages(envelopes, stereo, names, legacy, report, true);
        }

        private static void ValidateStages(byte[][] envelopes, Dictionary<string, AssetTypeValueField[]> records,
            Dictionary<long, string> names, bool legacy, ShaderConversionReport report, bool stereo)
        {
            Require(envelopes.Length == report.OutputProgramCount, "Geometry preview physical program table differs from its report.");
            var vertex = Read("progVertex", 1); var geometry = Read("progGeometry", 2); var fragment = Read("progFragment", 0);
            Require(geometry.Instructions.Count(instruction => Number(instruction, "Opcode") == 93) == 1
                && (Words(geometry.Instructions.Single(instruction => Number(instruction, "Opcode") == 93))[0] >> 11 & 31) == 3,
                "Geometry preview requires the original triangle input primitive.");
            Require(geometry.Inputs.All(input => Number(input, "SystemValue") == 0 || Number(input, "SystemValue") == 1 || Number(input, "SystemValue") == 4),
                "Geometry preview has an unqualified system-generated input.");
            if (stereo) { ValidateCarrier(vertex, false); ValidateCarrier(geometry, true); }
            ValidateLink(vertex, geometry); ValidateLink(geometry, fragment);

            Program Read(string stage, int kind)
            {
                var record = records[stage][0]; int index = PreviewMonoShaderContract.Number(record, "m_BlobIndex");
                Require(index >= report.OriginalProgramCount && index < envelopes.Length, "Geometry preview lacks its exact added program index.");
                var converted = report.StageConversions[index - report.OriginalProgramCount];
                string expected = kind == 1 ? "Vertex" : kind == 2 ? "Geometry" : "Fragment";
                Require(converted.Stage == expected && converted.StereoInstancing == stereo && converted.VersionToken == (uint)(kind << 16 | 0x40)
                    && PreviewMonoShaderContract.Number(record, "m_GpuProgramType") == (kind == 1 ? 15 : kind == 2 ? 19 : 17),
                    "Geometry preview stage/report/model association differs.");
                var keywords = (legacy ? PreviewMonoShaderContract.Items(record, "m_KeywordIndices")
                    : PreviewMonoShaderContract.Items(record, "m_GlobalKeywordIndices").Concat(PreviewMonoShaderContract.Items(record, "m_LocalKeywordIndices")))
                    .Select(keyword => names[keyword.AsInt]).ToArray();
                Require(!keywords.Any(keyword => keyword == "INSTANCING_ON" || keyword == "PROCEDURAL_INSTANCING_ON" || keyword == "DOTS_INSTANCING_ON"),
                    "Geometry preview does not supply original object/procedural instancing.");
                var unity = ShaderMetadataAccess.ParseProgram(envelopes[index], failureContext: "Geometry stage executable proof failed: ");
                var dxbc = unity.Dxbc; var validated = D3D11ProgramValidator.Validate(dxbc);
                Require(validated.Success, "Geometry preview executable is unqualified: " + string.Join("; ", validated.Diagnostics));
                var core = typeof(D3D11ProgramValidator).Assembly;
                var sections = Sequence(Invoke(core, "ShaderConversion.Core.DxbcFormat", "ParseContainer", dxbc));
                var code = sections.Single(section => (string)Member(section, "Tag") == "SHDR");
                var shader = Invoke(core, "ShaderConversion.Core.DxbcFormat", "DecodeShader", Member(code, "Data"));
                Require(Number(shader, "Version") == (kind << 16 | 0x40), "Geometry preview executable model differs from metadata.");
                object[] Signature(string tag) => Sequence(Invoke(core, "ShaderConversion.Core.DxbcFormat", "DecodeSignature",
                    Member(sections.Single(section => (string)Member(section, "Tag") == tag), "Data")));
                var program = new Program { Record = record, Instructions = Sequence(Member(shader, "Instructions")), Inputs = Signature("ISGN"), Outputs = Signature("OSGN") };
                ValidateResources(program, names);
                return program;
            }
        }

        private static void ValidateCarrier(Program program, bool geometry)
        {
            var input = program.Inputs.Where(signature => Number(signature, "SystemValue") == (geometry ? 4 : 8)).ToArray();
            var output = program.Outputs.Where(signature => Number(signature, "SystemValue") == 4).ToArray();
            Require(input.Length == 1 && output.Length == 1 && input.Concat(output).All(signature =>
                Number(signature, "SemanticIndex") == 0 && Number(signature, "ComponentType") == 1 && Number(signature, "Mask") == 1),
                "Geometry preview requires an exact UInt32 scalar eye carrier.");
            int source = Number(input[0], "Register"), target = Number(output[0], "Register");
            var declarations = program.Instructions.Where(instruction => Declaration(Number(instruction, "Opcode"))).ToArray();
            var inputDeclaration = declarations.Where(instruction => (Number(instruction, "Opcode") >= 95 && Number(instruction, "Opcode") <= 100)
                && Operands(instruction).Any(operand => Number(operand, "Kind") == 1 && Indices(operand).LastOrDefault() == source)).ToArray();
            var outputDeclaration = declarations.Where(instruction => Number(instruction, "Opcode") >= 101 && Number(instruction, "Opcode") <= 103
                && Operands(instruction).Any(operand => Number(operand, "Kind") == 2 && Indices(operand).LastOrDefault() == target)).ToArray();
            Require(inputDeclaration.Length == 1 && Number(inputDeclaration[0], "Opcode") == (geometry ? 97 : 96)
                && Indices(Operands(inputDeclaration[0]).Single()).SequenceEqual(geometry ? new[] { 3, source } : new[] { source })
                && Number(Operands(inputDeclaration[0]).Single(), "Components") == 1
                && Sequence(Member(inputDeclaration[0], "Suffix")).Select(Convert.ToInt32).SequenceEqual(new[] { geometry ? 4 : 8 })
                && outputDeclaration.Length == 1 && Number(outputDeclaration[0], "Opcode") == 103
                && Register(Operands(outputDeclaration[0]).Single(), 2, 1, target)
                && Sequence(Member(outputDeclaration[0], "Suffix")).Select(Convert.ToInt32).SequenceEqual(new[] { 4 }),
                "Geometry preview eye carrier executable declarations differ from its signatures.");
            var executable = program.Instructions.Where(instruction => !Declaration(Number(instruction, "Opcode"))).ToArray();
            Require(executable.Length != 0, "Geometry preview has no executable carrier producer.");
            var initialize = executable[0]; var initial = Operands(initialize);
            Require((Words(initialize)[0] & 0x00ffffffu) == 1 && initial.Length == 3 && Register(initial[0], 0, 1)
                && Number(initial[1], "Kind") == 1 && ScalarX(initial[1]) && Indices(initial[1]).SequenceEqual(geometry ? new[] { 0, source } : new[] { source })
                && Number(initial[2], "Kind") == 4 && Sequence(Member(initial[2], "Literals")).Select(Convert.ToInt32).SequenceEqual(new[] { 1 }),
                "Geometry preview eye is not initialized from the original input parity before control flow.");
            int temporary = Indices(initial[0])[0], emits = 0;
            foreach (var instruction in executable.Skip(1))
            {
                int opcode = Number(instruction, "Opcode"); var operands = Operands(instruction);
                Require(opcode != 20, "Geometry preview does not qualify combined emit/cut instructions.");
                int destinations = Convert.ToInt32(Invoke(typeof(D3D11ProgramValidator).Assembly, "ShaderConversion.Core.DxbcStructuredControlFlow", "DestinationCount", opcode));
                Require(!operands.Take(destinations).Any(operand => Number(operand, "Kind") == 0 && Indices(operand).SequenceEqual(new[] { temporary })
                    && (Number(operand, "Components") & 1) != 0), "Geometry preview eye temporary is overwritten.");
                Require(!operands.SelectMany(Walk).Any(operand => Number(operand, "Kind") == 1 && ReadsInputRegister(operand, source)),
                    "Geometry preview has an additional unqualified eye input read.");
                if (opcode != (geometry ? 19 : 62)) continue;
                int position = Array.IndexOf(executable, instruction); var before = position > 0 ? executable[position - 1] : null;
                Require(before != null && EyeWrite(before, target, temporary), "Geometry preview does not write the same eye immediately before every emitted vertex or return.");
                emits++;
            }
            Require(emits > 0, "Geometry preview has no qualified rasterizer carrier output.");
            Require(executable.Where(instruction => Operands(instruction).Take(Convert.ToInt32(Invoke(typeof(D3D11ProgramValidator).Assembly,
                    "ShaderConversion.Core.DxbcStructuredControlFlow", "DestinationCount", Number(instruction, "Opcode"))))
                .Any(operand => Number(operand, "Kind") == 2 && Indices(operand).SequenceEqual(new[] { target })))
                .All(instruction => EyeWrite(instruction, target, temporary)), "Geometry preview has another eye output producer.");

            bool EyeWrite(object instruction, int register, int value)
            {
                var operands = Operands(instruction);
                return (Words(instruction)[0] & 0x00ffffffu) == 54 && operands.Length == 2 && Register(operands[0], 2, 1, register)
                    && Register(operands[1], 0, -1, value) && ScalarX(operands[1]);
            }
            bool ReadsInputRegister(object operand, int register)
            {
                var indices = Sequence(Member(operand, "Indices"));
                Require(indices.Length == (geometry ? 2 : 1) && Member(indices.Last(), "Relative") == null,
                    "Geometry preview eye read cannot be separated from relative input-register addressing.");
                // The original GS may dynamically select a primitive vertex. Its input-register
                // dimension remains direct, so those source reads cannot alias the added eye lane.
                return Number(indices.Last(), "Immediate") == register;
            }
        }

        private static void ValidateLink(Program producer, Program consumer)
        {
            foreach (var input in consumer.Inputs.Where(input => Number(input, "UsedMask") != 0))
            {
                var matches = producer.Outputs.Where(output => ((string)Member(output, "Name")).Equals((string)Member(input, "Name"), StringComparison.OrdinalIgnoreCase)
                    && Number(output, "SemanticIndex") == Number(input, "SemanticIndex")).ToArray();
                Require(matches.Length == 1 && Number(matches[0], "ComponentType") == Number(input, "ComponentType")
                    && Number(matches[0], "SystemValue") == Number(input, "SystemValue")
                    && (Number(input, "UsedMask") & ~Number(matches[0], "Mask")) == 0
                    && (Number(input, "UsedMask") & Number(matches[0], "UsedMask")) == 0,
                    "Geometry preview consumed signature lacks its complete written preceding-stage output.");
            }
        }

        private static void ValidateResources(Program program, Dictionary<long, string> names)
        {
            var bindings = PreviewMonoShaderContract.Items(program.Record, "m_ConstantBufferBindings");
            var buffers = PreviewMonoShaderContract.Items(program.Record, "m_ConstantBuffers");
            var declarations = program.Instructions.Where(instruction => Number(instruction, "Opcode") == 89).ToArray();
            Require(bindings.Count == declarations.Length && buffers.Count == bindings.Count,
                "Geometry preview buffer metadata does not cover the complete executable declaration set.");
            foreach (var declaration in declarations)
            {
                var indices = Indices(Operands(declaration).Single());
                var matching = bindings.Where(binding => PreviewMonoShaderContract.Number(binding, "m_Index") == indices[0]).ToArray();
                Require(matching.Length == 1, "Geometry preview buffer slot has no unique native binding.");
                string name = PreviewMonoShaderContract.Name(matching[0], names);
                var metadata = buffers.Where(buffer => PreviewMonoShaderContract.Name(buffer, names) == name).ToArray();
                Require(metadata.Length == 1 && (long)indices[1] * 16 <= PreviewMonoShaderContract.Number(metadata[0], "m_Size"),
                    "Geometry preview executable buffer extent exceeds its serviced native metadata.");
            }
            var textures = PreviewMonoShaderContract.Items(program.Record, "m_TextureParams");
            var resources = program.Instructions.Where(instruction => Number(instruction, "Opcode") == 88).ToArray();
            Require(resources.Length == textures.Count, "Geometry preview texture declarations lack complete native metadata.");
            foreach (var resource in resources)
            {
                int slot = Indices(Operands(resource).Single())[0];
                var texture = textures.Where(item => PreviewMonoShaderContract.Number(item, "m_Index") == slot).ToArray();
                Require(texture.Length == 1 && !PreviewMonoShaderContract.Get(texture[0], "m_MultiSampled").AsBool,
                    "Geometry preview resource has no unique ordinary texture metadata.");
                int dimension = PreviewMonoShaderContract.Number(texture[0], "m_Dim");
                Require((Words(resource)[0] >> 11 & 31) == (dimension == 2 ? 3 : dimension == 3 ? 5 : dimension == 4 ? 6 : -1)
                    && Sequence(Member(resource, "Suffix")).Select(Convert.ToInt32).SequenceEqual(new[] { 0x5555 }),
                    "Geometry preview texture declaration differs from its serviced type/dimension.");
            }
            var samplers = new HashSet<int>(textures.Select(texture => PreviewMonoShaderContract.Number(texture, "m_SamplerIndex")).Where(slot => slot >= 0));
            foreach (var sampler in PreviewMonoShaderContract.Items(program.Record, "m_Samplers"))
            {
                Require(PreviewMonoShaderContract.Number(sampler, "sampler") == 1 || PreviewMonoShaderContract.Number(sampler, "sampler") == 2,
                    "Geometry preview has an unsupported inline sampler descriptor.");
                samplers.Add(PreviewMonoShaderContract.Number(sampler, "bindPoint"));
            }
            Require(samplers.SetEquals(program.Instructions.Where(instruction => Number(instruction, "Opcode") == 90)
                .Select(instruction => Indices(Operands(instruction).Single())[0])), "Geometry preview sampler declaration coverage differs from native metadata.");
        }

        private static bool Register(object operand, int kind, int mask, int? index = null) => Number(operand, "Kind") == kind
            && Number(operand, "Modifier") == 0 && Indices(operand).Length == 1 && (mask < 0 || Number(operand, "Selection") == 0 && Number(operand, "Components") == mask)
            && (!index.HasValue || Indices(operand)[0] == index.Value);
        private static bool ScalarX(object operand) => Number(operand, "Modifier") == 0 && Number(operand, "Selection") == 2 && Number(operand, "Components") == 0;
        private static int[] Indices(object operand)
        {
            var indices = Sequence(Member(operand, "Indices"));
            Require(indices.All(index => Member(index, "Relative") == null), "Geometry preview carrier/declaration has relative register addressing.");
            return indices.Select(index => Number(index, "Immediate")).ToArray();
        }
        private static IEnumerable<object> Walk(object operand)
        {
            yield return operand;
            foreach (var index in Sequence(Member(operand, "Indices")))
                if (Member(index, "Relative") is object relative) foreach (var child in Walk(relative)) yield return child;
        }
        private static bool Declaration(int opcode) => (bool)Invoke(typeof(D3D11ProgramValidator).Assembly, "ShaderConversion.Core.DxbcFormat", "IsDeclaration", opcode);
        private static object[] Operands(object instruction) => Sequence(Member(instruction, "Operands"));
        private static uint[] Words(object instruction) => (uint[])Member(instruction, "Words");
        private static object Member(object value, string name) => value.GetType().GetField(name, Flags)?.GetValue(value) ?? value.GetType().GetProperty(name, Flags)?.GetValue(value);
        private static object[] Sequence(object value) => ((IEnumerable)value).Cast<object>().ToArray();
        private static int Number(object value, string name) => Convert.ToInt32(Member(value, name));
        private static object Invoke(Assembly assembly, string type, string method, params object[] arguments)
        {
            try { return assembly.GetType(type, true).GetMethod(method, Flags).Invoke(null, arguments); }
            catch (TargetInvocationException exception) { throw new InvalidDataException("Geometry stage executable proof failed: " + exception.InnerException?.Message, exception.InnerException); }
        }
        private static void Require(bool condition, string message) { if (!condition) throw new NotSupportedException(message); }
    }
}
