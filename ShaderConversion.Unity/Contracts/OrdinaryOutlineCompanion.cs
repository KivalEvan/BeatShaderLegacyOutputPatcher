using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using Dxbc = ShaderConversion.Core.DxbcFormat;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    // A front-face cull is not proof of an optional pass. Require both the
    // separately defined outline inputs and an exact native body-pass witness.
    internal static class OrdinaryOutlineCompanion
    {
        internal const string HoldTag = "SCOrdinaryOmittedOutline";
        internal const string OmissionReason = "The exact authored body pass renders without its unsupported decorative outline.";
        private const string OutlineWidth = "_OutlineWidth";
        private const string OutlineColor = "_OutlineColor";
        private static readonly string[] StencilFaces = { "stencilOp", "stencilOpFront", "stencilOpBack" };
        private static readonly string[] ProgramStages = { "progVertex", "progFragment" };

        // Schedule the actual shell after the body. Unlike omission this needs no sibling,
        // but it must not stand in for a depth prepass, a stencil operation or a capture.
        internal static bool CanDrawShell(AssetTypeValueField form, List<AssetTypeValueField> passes, ShaderConversionReport report)
        {
            if (Get(form, "m_FallbackName").AsString.Length != 0 || Items(form, "m_Dependencies").Count != 0
                || report.RuntimeBufferPlans.Any(plan => !SupportContract.ValidatePlan(plan, out _))) return false;
            for (int i = 0; i < 2; i++)
            {
                var pass = passes[i];
                var state = Get(pass, "m_State");
                var blend = Get(state, "rtBlend0");
                if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6
                    || Items(Get(pass, "progVertex"), "m_SubPrograms").Count == 0
                    || Items(Get(pass, "progFragment"), "m_SubPrograms").Count == 0
                    || Items(Get(state, "m_Tags"), "tags").Any(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                    || (i == 1 && !Literal(state, "culling", 1))
                    || !Literal(state, "zTest", 4) || !Literal(state, "zWrite", 1)
                    || !Literal(state, "offsetFactor", 0) || !Literal(state, "offsetUnits", 0)
                    || !(Literal(blend, "colMask", 15) || Literal(blend, "colMask", 14))
                    || !Literal(blend, "blendOp", 0) || Get(state, "rtSeparateBlend").AsBool
                    || !StencilFaces.All(face => Literal(Get(state, face), "comp", 8) && Literal(Get(state, face), "pass", 0)
                        && Literal(Get(state, face), "fail", 0) && Literal(Get(state, face), "zFail", 0))) return false;
            }
            return true;
        }

        internal static AssetTypeValueField RequireOutline(AssetTypeValueField source, bool bigEndian)
        {
            Require(!bigEndian, "An ordinary outline fallback requires a little-endian source.");
            var form = Get(source, "m_ParsedForm");
            Require(Get(form, "m_FallbackName").AsString.Length == 0 && Items(form, "m_Dependencies").Count == 0,
                "An ordinary outline fallback cannot replace authored fallback or dependency roles.");
            var sub = Items(form, "m_SubShaders");
            Require(sub.Count == 1 && Items(sub[0], "m_Passes").Count == 2, "An ordinary outline fallback requires exactly two authored passes.");
            var passes = Items(sub[0], "m_Passes");
            var outline = passes[1];
            var state = Get(outline, "m_State");
            var blend = Get(state, "rtBlend0");
            Require(Opaque(passes[0]) && Opaque(outline) && Number(outline, "m_Type") == 0 && Number(outline, "m_ProgramMask") == 6
                && Literal(state, "culling", 1)
                && Literal(blend, "srcBlend", 5) && Literal(blend, "destBlend", 10)
                && Literal(blend, "blendOp", 0) && Literal(blend, "colMask", 15)
                && !Get(state, "rtSeparateBlend").AsBool
                && StencilFaces.All(face => Literal(Get(state, face), "comp", 8) && Literal(Get(state, face), "pass", 0)
                    && Literal(Get(state, face), "fail", 0) && Literal(Get(state, face), "zFail", 0)),
                "An ordinary outline fallback requires an ordinary opaque body and a front-culled alpha color outline without stencil effects.");
            Require(HasName(outline, OutlineWidth) && HasName(outline, OutlineColor)
                && !HasName(passes[0], OutlineWidth) && !HasName(passes[0], OutlineColor),
                "The outline inputs must be separate from the authored body pass.");
            return outline;
        }

        // A stored name alone proves nothing. In every retained and added stage
        // variant, require the actual outline constant operand and no sampled or
        // writable external resources. This is still a visible omission.
        internal static void RequireOutlinePrograms(AssetTypeValueField outline, byte[][] programs)
        {
            var names = new Dictionary<int, string>();
            foreach (var pair in Items(outline, "m_NameIndices"))
            {
                int index = Number(pair, "second");
                Require(!names.ContainsKey(index), "The outline has an ambiguous shader name index.");
                names.Add(index, Get(pair, "first").AsString);
            }
            foreach (string stage in ProgramStages)
            {
                string input = stage == "progVertex" ? OutlineWidth : OutlineColor;
                int width = stage == "progVertex" ? 1 : 4;
                var records = Items(Get(outline, stage), "m_SubPrograms");
                Require(records.Count != 0 && records.Count <= 32, "The outline needs a bounded, complete executable stage family.");
                foreach (var record in records)
                {
                    Require(Items(record, "m_TextureParams").Count == 0 && Items(record, "m_Samplers").Count == 0
                        && Items(record, "m_UAVParams").Count == 0 && Items(record, "m_BufferParams").Count == 0,
                        "An optional outline cannot consume sampled, structured or writable external resources.");
                    var globals = Items(record, "m_ConstantBuffers").Where(b => Name(b) == "$Globals").ToArray();
                    var slots = Items(record, "m_ConstantBufferBindings").Where(b => Name(b) == "$Globals").ToArray();
                    Require(globals.Length == 1 && slots.Length == 1, "The outline input needs its exact bound material constant group.");
                    var fields = Items(globals[0], "m_VectorParams");
                    Require(fields.Count == 1 && Name(fields[0]) == input && Number(fields[0], "m_Type") == 0
                        && Number(fields[0], "m_Dim") == width && Number(fields[0], "m_ArraySize") == 0
                        && Items(globals[0], "m_MatrixParams").Count == 0,
                        "The outline stage needs only its exact scalar width or vector color material input.");
                    int index = Number(record, "m_BlobIndex");
                    int slot = Number(slots[0], "m_Index"), offset = Number(fields[0], "m_Index");
                    Require(index >= 0 && index < programs.Length && slot >= 0 && offset >= 0 && offset % 4 == 0
                        && offset % 16 + width * 4 <= 16, "The outline program or its exact constant row falls outside the supported layout.");
                    Require(ReadsOutlineField(programs[index], slot, offset, width), "The authored outline program does not read its advertised input.");
                }
            }
            string Name(AssetTypeValueField field) => names.TryGetValue(Number(field, "m_NameIndex"), out var name) ? name : null;
        }

        private static bool ReadsOutlineField(byte[] program, int register, int offset, int width)
        {
            var executable = ShaderMetadataAccess.ParseProgram(program, failureContext: "Exact outline program: ").Dxbc;
            Dxbc.Shader shader;
            try
            {
                var code = Dxbc.ParseContainer(executable).Single(x => x.Tag == "SHDR" || x.Tag == "SHEX");
                shader = Dxbc.DecodeShader(code.Data);
            }
            catch (Exception e) when (e is InvalidOperationException || e is ArgumentException || e is InvalidDataException)
            { throw new InvalidDataException("The outline executable could not be decoded exactly.", e); }
            int wanted = ((1 << width) - 1) << (offset % 16 / 4);
            foreach (var instruction in shader.Instructions)
            {
                if (Dxbc.IsDeclaration(instruction.Opcode)) continue;
                foreach (var operand in instruction.Operands)
                {
                    if (operand.Kind != Dxbc.Cb || operand.Indices.Length != 2
                        || operand.Indices[0].Relative != null || operand.Indices[1].Relative != null
                        || operand.Indices[0].Immediate != register || operand.Indices[1].Immediate != offset / 16) continue;
                    int mask = 0;
                    if (operand.Selection == 0) mask = operand.Components;
                    else if (operand.Selection == 2) mask = 1 << operand.Components;
                    else if (operand.Selection == 1)
                        for (int lane = 0; lane < 4; lane++) mask |= 1 << (operand.Components >> (lane * 2) & 3);
                    if ((mask & wanted) != 0) return true;
                }
            }
            return false;
        }

        internal static void RequireClosedReport(ShaderConversionReport report)
        {
            var schedule = report.RuntimeRequirements.Where(r => r.Kind == "PassScheduling").OrderBy(r => r.PassIndex).ToArray();
            Require(schedule.Length == 2 && schedule[0].PassIndex == 0 && schedule[1].PassIndex == 1
                && schedule.All(r => r.SubShaderIndex == 0 && r.BindingName == "")
                && report.RuntimeRequirements.All(r => r.Kind == "PassScheduling" || r.Kind == "ConstantBuffer" || r.Kind == "MaterialKeyword")
                && report.RuntimeRequirements.Count(r => r.Kind == "MaterialKeyword" && r.BindingName == SupportContract.Keyword) == 1
                && report.StageConversions.Count != 0 && report.StageConversions.All(s => s.Stage == "Vertex" || s.Stage == "Fragment"),
                "An outline fallback requires exact untagged vertex/fragment scheduling and no native resource or dependency roles.");
        }

        internal static ShaderConversionReport Find(AssetTypeValueField source, ShaderConversionReport report, string version,
            byte[][] sourcePrograms, Func<long, AssetTypeValueField> read, IEnumerable<ShaderConversionReport> reports)
        {
            var form = Get(source, "m_ParsedForm");
            var sourceSub = Items(form, "m_SubShaders")[0];
            var sourcePass = Items(sourceSub, "m_Passes")[0];
            var sourcePlans = Plans(report).ToArray();
            foreach (var sibling in reports)
            {
                if (ReferenceEquals(report, sibling) || sibling.SerializedFile != report.SerializedFile
                    || sibling.RuntimeRequirements.Any(r => r.Kind != "ConstantBuffer" && r.Kind != "MaterialKeyword")
                    || !SupportContract.ValidateReports(new[] { sibling }, out _)
                    || !Plans(sibling).All(sourcePlans.Contains)
                    || !sibling.RuntimeRequirements.Any(r => r.Kind == "MaterialKeyword" && r.BindingName == SupportContract.Keyword)) continue;
                var tree = read(sibling.ShaderPathId);
                if (tree == null || !ShaderSerializationSchema.TryRead(tree, out var schema) || schema.IsPlayer) continue;
                var siblingForm = Get(tree, "m_ParsedForm");
                var subs = Items(siblingForm, "m_SubShaders");
                if (subs.Count != 1 || Items(subs[0], "m_Passes").Count != 1
                    || Get(siblingForm, "m_FallbackName").AsString.Length != 0 || Items(siblingForm, "m_Dependencies").Count != 0
                    || !MetadataEqual(sourceSub, subs[0], "m_Passes")) continue;
                var siblingPass = Items(subs[0], "m_Passes")[0];
                var programs = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, version, true, false).TargetPrograms;
                if (programs.Count != sibling.OutputProgramCount || !PassEqual(sourcePass, siblingPass, sourcePrograms, programs)) continue;
                return sibling;
            }
            throw new NotSupportedException("No exact source-member sole-pass witness proves the authored body can execute without its outline.");
        }

        private static IEnumerable<string> Plans(ShaderConversionReport report)
            => report.RuntimeBufferPlans.Select(p => p.BindingName + SupportContract.PlanKey(p)).OrderBy(x => x, StringComparer.Ordinal);

        private static bool PassEqual(AssetTypeValueField a, AssetTypeValueField b, IReadOnlyList<byte[]> aPrograms, IReadOnlyList<byte[]> bPrograms)
        {
            var x = a.Clone(); var y = b.Clone();
            // These IDs are serialization addresses, not shader-visible values.
            Get(Get(x, "m_State"), "gpuProgramID").AsUInt = 0;
            Get(Get(y, "m_State"), "gpuProgramID").AsUInt = 0;
            foreach (var stage in ProgramStages)
            {
                var aa = Items(Get(x, stage), "m_SubPrograms");
                var bb = Items(Get(y, stage), "m_SubPrograms");
                if (aa.Count == 0 || aa.Count != bb.Count) return false;
                for (int i = 0; i < aa.Count; i++)
                {
                    var first = Get(aa[i], "m_BlobIndex");
                    var second = Get(bb[i], "m_BlobIndex");
                    if (first.AsUInt >= aPrograms.Count || second.AsUInt >= bPrograms.Count
                        || !aPrograms[(int)first.AsUInt].AsSpan().SequenceEqual(bPrograms[(int)second.AsUInt])) return false;
                    first.AsUInt = second.AsUInt = 0;
                }
            }
            return x.WriteToByteArray(false).AsSpan().SequenceEqual(y.WriteToByteArray(false));
        }

        private static bool MetadataEqual(AssetTypeValueField a, AssetTypeValueField b, string except)
        {
            var aa = a.Children.Where(f => f.FieldName != except).ToArray();
            var bb = b.Children.Where(f => f.FieldName != except).ToArray();
            return aa.Length == bb.Length && aa.Zip(bb, (x, y) => x.FieldName == y.FieldName
                && x.WriteToByteArray(false).AsSpan().SequenceEqual(y.WriteToByteArray(false))).All(x => x);
        }

        private static bool Opaque(AssetTypeValueField pass)
        {
            var tags = Items(Get(Get(pass, "m_State"), "m_Tags"), "tags");
            if (tags.Count < 1 || tags.Count > 2 || tags.Count(x => Get(x, "first").AsString == "RenderType"
                && Get(x, "second").AsString == "Opaque") != 1) return false;
            return tags.Count == 1 || tags.Any(x => Get(x, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)
                && Get(x, "second").AsString.Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase));
        }
        private static bool HasName(AssetTypeValueField pass, string name)
            => Items(pass, "m_NameIndices").Any(pair => Get(pair, "first").AsString == name);
        private static bool Literal(AssetTypeValueField group, string name, float value)
        {
            var field = Get(group, name);
            return Get(field, "name").AsString == "<noninit>" && Get(field, "val").AsFloat == value;
        }
    }
}
