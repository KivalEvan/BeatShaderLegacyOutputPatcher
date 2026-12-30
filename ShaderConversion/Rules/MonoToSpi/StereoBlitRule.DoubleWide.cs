using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static partial class StereoBlitRule
    {
        private const string EyeBuffer = "UnityStereoEyeIndex", Scale = "unity_StereoScaleOffset";

        // A packed vertex can prepare the entire UV for an eye-independent
        // fragment. Those captures must reach the normal material and sprite
        // paths. This only selects the projection proof, never approves a row.
        internal static bool HasPackedFragmentEye(AssetTypeValueField pass)
        {
            long packed = -1, eye = -1;
            foreach (var pair in Items(pass, "m_NameIndices"))
            {
                string key = Text(pair, "first");
                if (key == DoubleWide) packed = Number(pair, "second");
                else if (key == EyeBuffer) eye = Number(pair, "second");
            }
            if (packed < 0 || eye < 0) return false;
            foreach (var row in Items(Field(pass, "progFragment"), "m_SubPrograms"))
            {
                foreach (var keyword in Items(row, Globals))
                {
                    if (Number(keyword) != packed) continue;
                    foreach (var buffer in Items(row, "m_ConstantBuffers"))
                        if (Number(buffer, "m_NameIndex") == eye) return true;
                    break;
                }
            }
            return false;
        }

        // The original SPS record owns its compiled bindings. Only mutate a private
        // row/program copy, including for light siblings used only as proof inputs.
        private static Original2021StagePlan Project(int stage, AssetTypeValueField original, AssetTypeValueField row,
            UnityProgram program, Func<long, string> name, long spi, HashSet<string> arrays,
            int texture, out int layer, Dictionary<string, AssetTypeValueField> instances = null,
            bool depth = false, bool procedural = false)
        {
            bool vertex = stage == 1, mesh = arrays == null;
            string Label(AssetTypeValueField field) => name(Number(field, "m_NameIndex"));
            var buffers = Items(row, "m_ConstantBuffers");
            var bindings = Items(row, "m_ConstantBufferBindings");
            var eye = buffers.Find(c => Label(c) == EyeBuffer);
            var slot = bindings.Find(c => Label(c) == EyeBuffer);
            var stereo = buffers.Find(c => Label(c) == "UnityStereoGlobals");
            layer = -1;
            Original2021StagePlan prepared = null;
            if (instances != null && !vertex)
                Require(eye == null && stereo == null, "Packed instance fragment consumes the eye");
            if ((mesh || depth) && !vertex && eye == null)
            {
                Require(slot == null && stereo == null, "Unowned packed eye");
                DxbcPackedCaptureProjection.RequireFullViewPixel(program.Dxbc, procedural);
                if (!mesh)
                {
                    // Some depth readers use only the projected UV from the vertex.
                    // Their pixel stage has no old eye scalar to replace.
                    Require(depth && texture >= 0 && instances == null, "Expected a projected depth texture");
                    var source = OriginalSpiSourceLayout.Read(row, name, 0, true);
                    var pixel = new ProgramRetargetingPlan(0, Slots(source),
                        source.Plan.Textures.Select(t => t.Register == texture ? new TextureSlot(texture, 3, true) : t),
                        source.Plan.Samplers, System.Array.Empty<BufferScalarLocation>(), null, System.Array.Empty<StereoRowMapping>(), true);
                    var result = D3D11ProgramRetargeter.Convert(program.Dxbc, pixel);
                    RequireProgram(result.RejectionKind, "Cannot project depth fragment: " + string.Join(" ", result.Diagnostics));
                    program.Bindings = UnityBindings.Rewrite(program, original, name, System.Array.Empty<BufferBindingEdit>(), arrays);
                    program.Dxbc = result.Program;
                    layer = result.Report.EyeInputRegister;
                }
                else if (procedural)
                {
                    Require(!buffers.Any(b => Label(b) == "UnityDrawCallInfo") && Items(row, "m_BufferParams").Count == 0,
                        "Procedural fragment cannot index particle data");
                }
                else if (instances != null)
                {
                    var source = OriginalSpiSourceLayout.ReadInstanced(row, name, 0, true, instances, program.Dxbc);
                    var pixel = new ProgramRetargetingPlan(0, Slots(source), source.Plan.Textures, source.Plan.Samplers,
                        System.Array.Empty<BufferScalarLocation>(), null, System.Array.Empty<StereoRowMapping>(), false,
                        true, null, System.Array.Empty<SignedScalarInputRange>(), null, source.InstanceStage);
                    var result = D3D11ProgramRetargeter.Convert(program.Dxbc, pixel);
                    RequireProgram(result.RejectionKind, "Unqualified packed instance fragment: " + string.Join(" ", result.Diagnostics));
                    Require(program.Dxbc.AsSpan().SequenceEqual(result.Program), "Changed logical instance fragment");
                }
            }
            else
            {
                bool eyeDepth = depth && !vertex && texture >= 0 && stereo == null;
                Require(eye != null && (stereo != null || eyeDepth) && slot != null && Number(eye, "m_Size") == 16 &&
                    buffers.Count(c => Label(c) == EyeBuffer) == 1 && bindings.Count(c => Label(c) == EyeBuffer) == 1 &&
                    bindings.Count(c => Number(c, "m_Index") == Number(slot, "m_Index")) == 1 &&
                    Items(eye, "m_MatrixParams").Count == 0 && Items(eye, "m_VectorParams").Count == 1 &&
                    Items(eye, "m_StructParams").Count == 0, "Unqualified packed stereo buffers");
                var scalar = Items(eye, "m_VectorParams")[0];
                Require(Label(scalar) == "unity_StereoEyeIndex" && Number(scalar, "m_Index") == 0 && Number(scalar, "m_Dim") == 1 &&
                    Number(scalar, "m_ArraySize") == 0 && Number(scalar, "m_Type") == 1, "Invalid packed eye index");
                Require(Number(slot, "m_Index") is >= 0 and < 14, "Invalid packed eye register");
                int eyeSlot = (int)Number(slot, "m_Index");
                var vectors = stereo == null ? null : Items(stereo, "m_VectorParams");
                var scale = vectors?.Find(v => Label(v) == Scale);
                var edits = new List<BufferBindingEdit> { new BufferBindingEdit { SourceName = EyeBuffer, ReplacementGroup = System.Array.Empty<byte>() } };
                if (vertex && (!mesh || scale != null))
                {
                    Require(scale != null && Number(scale, "m_Index") == 1056 && Number(scale, "m_Type") == 0 &&
                        Number(scale, "m_Dim") == 4 && Number(scale, "m_ArraySize") == 2, "Unexpected double-wide viewport");
                    vectors.Remove(scale);
                    ReplaceArray(ShaderFields.Array(Field(stereo, "m_VectorParams")), vectors);
                    edits.Add(new BufferBindingEdit { SourceName = "UnityStereoGlobals", TargetName = "UnityStereoGlobals",
                        TargetSize = 1088, ParameterOffsets = { [Scale] = null } });
                }
                else Require(scale == null, "Packed fragment requires viewport arithmetic");
                buffers.Remove(eye);
                bindings.Remove(slot);
                ReplaceArray(ShaderFields.Array(Field(row, "m_ConstantBuffers")), buffers);
                ReplaceArray(ShaderFields.Array(Field(row, "m_ConstantBufferBindings")), bindings);
                // The structured particle index and ordinary instanced properties
                // have different bindings even when both variants share one pass.
                var view = procedural ? OriginalProceduralSourceProfile.ReadSpi(row, name, stage, true, instances, program.Dxbc) :
                    instances == null ? OriginalSpiSourceLayout.Read(row, name, stage, true) :
                    OriginalSpiSourceLayout.ReadInstanced(row, name, stage, true, instances, program.Dxbc);
                OriginalProceduralParticleInstancingPlan particle = null;
                if (procedural)
                {
                    Require(vertex && view.Plan.BaseBuffer.HasValue && scale == null, "Missing particle transform base");
                    particle = DxbcProceduralParticleProof.TransformPlan(program.Dxbc, view.Plan.BaseBuffer.Value, paired: true);
                }
                program.Bindings = UnityBindings.Rewrite(program, original, name, edits, vertex ? null : arrays, particle);
                var layout = view.Plan;
                if (instances == null && (mesh || vertex)) prepared = layout;
                Require(layout.StereoBuffer.HasValue || eyeDepth, "Missing packed stereo inputs");
                var banks = layout.StereoBanks.ToList();
                if (scale != null) banks.Add(new StereoRowMapping(66, 2, 0, true));
                var cb = Slots(view, particle);
                cb.Add(new ConstantBufferSlot(eyeSlot, 1, new[] { 1 }));
                var origin = new ProgramRetargetingPlan(stage, cb,
                    layout.Textures.Select(t => t.Register == texture ? new TextureSlot(t.Register, 3, true) : t),
                    layout.Samplers, new[] { new BufferScalarLocation(eyeSlot, 0, 0) }, layout.StereoBuffer, banks,
                    true, true, null, System.Array.Empty<SignedScalarInputRange>(), null, view.InstanceStage, particle);
                var converted = D3D11ProgramRetargeter.ConvertDoubleWide(program.Dxbc, origin);
                RequireProgram(converted.RejectionKind, "Cannot convert packed stage: " + string.Join(" ", converted.Diagnostics));
                program.Dxbc = converted.Program;
                layer = vertex ? converted.Report.EyeOutputRegister : converted.Report.EyeInputRegister;
            }
            var globals = Items(row, Globals);
            int index = System.Array.IndexOf(program.Keywords, DoubleWide);
            Require(index >= 0 && program.Version == 201806140u, "Expected a packed shader program");
            program.Keywords[index] = Stereo;
            SetNumber(globals[index], spi);
            if (!vertex && !mesh)
                foreach (var input in Items(row, "m_TextureParams"))
                    if (arrays.Contains(Label(input))) SetNumber(Field(input, "m_Dim"), 5);
            if (procedural && vertex) UnityBindings.ValidateParticleVertex(program, row, name);
            else UnityBindings.Validate(program, row, name);
            return instances == null ? prepared ?? OriginalSpiSourceLayout.Read(row, name, stage, true).Plan : null;

            static List<ConstantBufferSlot> Slots(OriginalSpiSourceLayout view, OriginalProceduralParticleInstancingPlan particle = null)
            {
                var slots = new List<ConstantBufferSlot>(view.Plan.Buffers.Count + 1);
                foreach (var buffer in view.Plan.Buffers)
                {
                    var array = view.InstanceStage?.Arrays.SingleOrDefault(a => a.Register == buffer.Register);
                    slots.Add(new ConstantBufferSlot(buffer.Register, buffer.Rows, array?.ReadableMasks ??
                        (particle?.BaseBufferRegister == buffer.Register ? new[] { 1 } :
                        view.InstanceStage?.BaseBufferRegister == buffer.Register ? buffer.ReadableMasks : null)));
                }
                return slots;
            }
        }

        internal static void ProjectLightingPair(ref (AssetTypeValueField Record, UnityProgram Program) vertex,
            ref (AssetTypeValueField Record, UnityProgram Program) pixel,
            Func<long, string> name, long spi)
        {
            var v = vertex.Record.Clone();
            var p = pixel.Record.Clone();
            var vs = Project(1, vertex.Record, v, vertex.Program, name, spi, null, -1, out int layer);
            var ps = Project(0, pixel.Record, p, pixel.Program, name, spi, null, -1, out int input);
            if (input >= 0 && input != layer)
                pixel.Program.Dxbc = D3D11MonoToSpiRetargeter.AlignCaptureFrontFace(pixel.Program.Dxbc, layer);
            var proof = D3D11Original2021Source.ValidateRoutedLink(vertex.Program.Dxbc, vs, pixel.Program.Dxbc, ps);
            RequireProgram(proof.RejectionKind, string.Join(" ", proof.Diagnostics));
            vertex.Record = v;
            pixel.Record = p;
        }

        private static void AppendDoubleWide(AssetTypeValueField pass, List<BlitSelector> selectors, string source,
            List<byte[]> programs, Func<long, string> name, long spi, Dictionary<string, AssetTypeValueField> properties, bool mesh)
        {
            bool depth = mesh && source != null;
            Require(!depth || source == OriginalSpiCaptureCameraAliasProof.DepthTexture, "Unexpected projected depth binding");
            // The lighting planner proves its own receiver and per-object light
            // variants. Never expose their raw packed programs as SPI selectors.
            bool DeferredLightVariant(BlitSelector s) => mesh &&
                (s.Global.Contains("SHADOWS_SCREEN") || s.Global.Contains("VERTEXLIGHT_ON"));
            var arrays = source == null ? null : new HashSet<string>(StringComparer.Ordinal) { source };
            var vs = new Dictionary<string, List<(BlitSelector selector, UnityProgram program, Original2021StagePlan plan, int layer)>>();
            int linked = 0;
            foreach (var s in selectors)
            {
                if (!s.Packed) continue;
                if (DeferredLightVariant(s)) continue;
                Require(s.Program.Version == 201806140u && s.Program.Encode().SequenceEqual(programs[(int)Number(s.Record, "m_BlobIndex")]),
                    "Unsupported projected source envelope");
                bool vertex = s.Stage == 1;
                var program = s.Program.Clone();
                var row = s.Record.Clone();
                bool instance = s.Instanced || s.Procedural;
                var plan = Project(s.Stage, s.Record, row, program, name, spi, depth && s.Texture < 0 ? null : arrays,
                    s.Texture, out int carrier, instance ? properties : null, depth, s.Procedural);
                if (instance) s.Record = row;
                if (vertex)
                {
                    if (!vs.TryGetValue(s.LinkKey, out var group)) vs.Add(s.LinkKey, group = new List<(BlitSelector, UnityProgram, Original2021StagePlan, int)>());
                    group.Add((s, program, plan, carrier));
                }
                else
                {
                    Require(vs.TryGetValue(s.LinkKey, out var pairs), "Double-wide pass lacks a matched vertex");
                    int layer = pairs[0].layer;
                    if (carrier >= 0 && layer != carrier)
                    {
                        try { program.Dxbc = D3D11MonoToSpiRetargeter.AlignCaptureFrontFace(program.Dxbc, layer); }
                        catch (UnsupportedProgramException e) { throw new UnsupportedShaderException(e.Message); }
                    }
                    foreach (var v in pairs)
                    {
                        Require(v.layer == layer && ++linked <= UnityProgramTable.MaximumOutputProgramCount, "Ambiguous double-wide link");
                        Require(Number(v.selector.Record, "m_ShaderRequirements") == Number(row, "m_ShaderRequirements"),
                            "Packed pair has different requirements");
                        Require(s.Instanced == v.selector.Instanced && s.Procedural == v.selector.Procedural,
                            "Mismatched packed instance selectors");
                        if (depth && s.Texture >= 0)
                        {
                            Require(!instance && v.plan.StereoBuffer.HasValue && !plan.StereoBuffer.HasValue,
                                "Unqualified depth projection pair");
                            var eye = Items(s.Record, "m_ConstantBufferBindings")
                                .SingleOrDefault(b => name(Number(b, "m_NameIndex")) == EyeBuffer);
                            D3D11ProgramRetargeter.RequireProjectedDepth(v.selector.Program.Dxbc, s.Program.Dxbc,
                                v.plan.StereoBuffer.Value, s.Texture, eye == null ? null : (int?)Number(eye, "m_Index"));
                        }
                        var proof = instance ? D3D11OriginalSpiPipelineSource.ValidateSharedViewportLink(new[] { v.program.Dxbc, program.Dxbc }, new[]
                        {
                            OriginalSpiPipelineSourceLayout.Read(v.selector.Record, name, 1, true, s.Instanced, s.Procedural, v.program.Dxbc).Plan,
                            OriginalSpiPipelineSourceLayout.Read(row, name, 0, true, s.Instanced, s.Procedural, program.Dxbc).Plan
                        }) : mesh ? D3D11Original2021Source.ValidateRoutedLink(v.program.Dxbc, v.plan, program.Dxbc, plan) :
                            D3D11OriginalCaptureArrayContract.ValidateSceneColor(v.program.Dxbc, program.Dxbc, v.plan, plan, s.Texture, s.Sampler);
                        RequireProgram(proof.RejectionKind, "Unqualified packed stage link: " + string.Join(" ", proof.Diagnostics));
                        v.selector.Linked = s.Linked = true;
                    }
                }
                SetNumber(Field(row, "m_BlobIndex"), programs.Count);
                programs.Add(program.Encode());
                var check = ReadSelector(row, vertex, programs, name, null, out _, particleVertex: vertex && s.Procedural);
                RequirePreserved(program.Dxbc.SequenceEqual(check.Dxbc), "Packed stereo program mismatch");
                var target = ShaderFields.Array(Field(Field(pass, vertex ? "progVertex" : "progFragment"), "m_SubPrograms"));
                target.Children.Add(row);
                ReplaceArray(target, target.Children);
            }
            Require(linked != 0 && selectors.All(s => !s.Packed || s.Linked || DeferredLightVariant(s)), "Unpaired packed stage");
            ShaderFields.Array(Field(pass, "m_NameIndices")).Children.Sort((a, b) => string.CompareOrdinal(Text(a, "first"), Text(b, "first")));
        }
    }
}
