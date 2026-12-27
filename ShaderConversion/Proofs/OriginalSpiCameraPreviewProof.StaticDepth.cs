using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public sealed partial class OriginalSpiCameraPreviewProof
    {
        internal bool ProjectsDepthVertex(int index)
        {
            if (projectedDepthPairs != null)
                foreach (var pair in projectedDepthPairs)
                    if (pair.Vertex == index) return true;
            return false;
        }

        // Called on the private execution clone after retained-prefix replay. Work only on
        // selected compatibility records. The report still describes the ordinary append.
        internal OriginalSpiCameraPreviewProof ProjectStaticDepth(AssetTypeValueField tree, string version,
            AssetTypeValueField[] vertices, AssetTypeValueField[] pixels, OriginalSpiSourceData[] sources, System.Func<long, string> name)
        {
            OriginalSpiSourceData Source(AssetTypeValueField record)
            {
                int index = checked((int)Number(record, "m_BlobIndex")) - report.OriginalProgramCount;
                Require((uint)index < (uint)sources.Length, "Static depth requires an appended compatibility record.");
                return sources[index];
            }
            bool firstEye = false;
            foreach (var vertex in vertices)
                if (Source(vertex).StaticFirstEye != null) { firstEye = true; break; }
            if (!firstEye) return this;
            foreach (var pixel in pixels)
            {
                var textures = Source(pixel).Textures;
                if (textures.Count != 1 || textures[0].BindingName != "_CameraDepthTexture") return this;
            }

            Require(staticExecutionSource && !UsesArrayBoundsRepair && projectedDepthPairs == null,
                "Static depth requires the original single camera execution source.");
            var layout = ShaderProgramLayout.Read(tree, ShaderSerializationSchema.Read(tree).EntrySize, version, true);
            var programs = layout.TargetPrograms.ToArray();
            byte[] Read(int index) => UnityProgram.Parse(programs[index]).Dxbc;
            var projectedVertices = new Dictionary<int, byte[]>();
            var arrayTextures = new HashSet<string>(System.StringComparer.Ordinal) { "_CameraDepthTexture" };
            var pairs = new HashSet<(int Vertex, int Pixel)>();
            foreach (var pixel in pixels)
            {
                var fragment = Source(pixel);
                var plan = fragment.Plan;
                int ps = checked((int)Number(pixel, "m_BlobIndex"));
                var tex = Items(pixel, "m_TextureParams");
                Require(plan.Stage == 0 && fragment.StaticFirstEye == null && fragment.CameraPosition == null
                    && !plan.StereoBuffer.HasValue && plan.StereoBanks.Count == 0 && !plan.BaseBuffer.HasValue
                    && !plan.StructuredBufferRegister.HasValue && plan.Textures.Count == 1 && plan.Samplers.Count == 1
                    && tex.Count == 1 && !ShaderSerializationSchema.MultisampledTexture(tex[0]),
                    "Static first-eye depth requires one resolved fragment texture and sampler.");
                var depth = fragment.Textures[0];
                int slot = depth.Register, sampler = depth.SamplerRegister;
                Require(depth.UnityDimension == 2
                    && plan.Textures[0].Register == slot && plan.Textures[0].Dimension == 3 && plan.Samplers[0] == sampler
                    && Number(tex[0], "m_Dim") == 2 && Number(tex[0], "m_Index") == slot
                    && Number(tex[0], "m_SamplerIndex") == sampler,
                    "Static first-eye depth must read its exact original 2D camera depth slot.");
                byte[] original = Read(fragment.OriginalProgramIndex);
                var program = UnityProgram.Parse(programs[ps]);
                RequirePreserved(original.SequenceEqual(program.Dxbc), "Static depth fragment already has a different derivative.");
                var conversion = new ProgramRetargetingPlan(0,
                    plan.Buffers.Select(b => new ConstantBufferSlot(b.Register, b.Rows, b.ReadableMasks)),
                    new[] { new TextureSlot(slot, 3, stereoArray: true) }, plan.Samplers,
                    System.Array.Empty<BufferScalarLocation>(), null, System.Array.Empty<StereoRowMapping>(), forwardEye: true);
                var converted = D3D11ProgramRetargeter.Convert(original, conversion);
                Require(converted.Success, "Static camera depth sample: " + string.Join("; ", converted.Diagnostics));
                var arrayPlan = new Original2021StagePlan(0, true, plan.Buffers,
                    new[] { TextureSlot.ForOriginalTexture2DArray(slot) }, plan.Samplers, null, plan.StereoBanks, null);
                foreach (var vertex in vertices)
                {
                    var source = Source(vertex);
                    if (!source.LinkedOriginalProgramIndices.Contains(fragment.OriginalProgramIndex)
                        || !fragment.LinkedOriginalProgramIndices.Contains(source.OriginalProgramIndex)) continue;
                    var pair = source.StaticFirstEye;
                    Require(pair != null && source.Textures.Count == 0 && source.Plan.Stage == 1,
                        "Static camera depth requires a paired first-eye vertex with no texture reads.");
                    int vs = checked((int)Number(vertex, "m_BlobIndex"));
                    var shared = D3D11OriginalStaticFirstEyeSource.CreateSharedViewportZero(
                        Read(pair.MonoProgramIndex), Read(source.OriginalProgramIndex), pair.Plan, Read(vs), original, plan);
                    Require(shared.Success, "Static depth vertex projection: " + string.Join("; ", shared.Diagnostics));
                    var link = D3D11Original2021Source.ValidateLink(shared.Program, pair.Plan.Stereo, converted.Program, arrayPlan);
                    Require(link.Success, "Static depth stage link: " + string.Join("; ", link.Diagnostics));
                    var proof = D3D11CaptureDepthArrayContract.Validate(shared.Program, converted.Program, slot, sampler);
                    Require(proof.Success, "Static depth eye routing: " + string.Join("; ", proof.Diagnostics));
                    Require(!projectedVertices.TryGetValue(vs, out var other) || other.SequenceEqual(shared.Program),
                        "Static depth consumers disagree about the shared vertex program.");
                    projectedVertices[vs] = shared.Program;
                    pairs.Add((vs, ps));
                }
                // Both the envelope and the serialized record carry the texture dimension.
                program.Bindings = UnityBindings.Rewrite(program, pixel, name, System.Array.Empty<BufferBindingEdit>(), arrayTextures);
                program.Dxbc = converted.Program;
                SetNumber(Field(tex[0], "m_Dim"), 5);
                SetNumber(Field(pixel, "m_ShaderRequirements"), Number(pixel, "m_ShaderRequirements") | (1L << 10));
                UnityBindings.Validate(program, pixel, name);
                programs[ps] = program.Encode();
            }
            foreach (var change in projectedVertices)
            {
                var program = UnityProgram.Parse(programs[change.Key]);
                program.Dxbc = change.Value;
                programs[change.Key] = program.Encode();
            }
            layout.Write(programs);
            return new OriginalSpiCameraPreviewProof(report, shaderHash, () => instances.Value, false,
                SourcePassIndex, SourcePassCount, OmittedPasses, true, pairs);
        }
    }
}
