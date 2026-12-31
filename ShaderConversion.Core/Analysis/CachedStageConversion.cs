using System;
using System.Collections.Generic;
using static ShaderConversion.Core.DxbcParsingScope;
using QualifiedStageLink = ShaderConversion.Core.D3D11OriginalTessellationSource.QualifiedStageLink;

namespace ShaderConversion.Core
{
    // The owner's ByteKey already compares the complete input. Most programs have
    // just one or two plans, so bound the chain instead of allocating a dictionary
    // per program. A miss or a full cache always runs the normal conversion.
    internal sealed class CachedStageConversion
    {
        private const int MaximumPlansPerProgram = 8;
        private readonly CachedStageConversion previous;
        private readonly ProgramRetargetingPlan plan;
        private readonly byte[] program;
        private readonly StageConversionReport report;
        internal readonly QualifiedStageLink Link;
        private readonly int count;

        private CachedStageConversion(CachedStageConversion previous, ProgramRetargetingPlan plan,
            StageConversionResult result, QualifiedStageLink link)
        {
            this.previous = previous;
            count = (previous?.count ?? 0) + 1;
            this.plan = plan;
            Link = link;
            program = (byte[])result.Program.Clone();
            report = result.Report.CopyForOccurrence();
        }

        internal StageConversionResult CopyResult()
            => new StageConversionResult((byte[])program.Clone(), report.CopyForOccurrence(), Array.Empty<string>());

        internal static CachedStageConversion Find(ByteKey key, ProgramRetargetingPlan plan,
            OriginalTessellationStagePlan tessellation = null)
        {
            ConversionMeasurements.Add(tessellation == null ? "dxbc.cache.retarget.requests" : "dxbc.cache.tessellation.requests");
            for (var entry = Current.Find(key)?.Conversions; entry != null; entry = entry.previous)
            {
                if (entry.Link == null ? tessellation != null : !entry.Link.MatchesStage(tessellation)) continue;
                if (!SamePlan(entry.plan, plan)) continue;
                ConversionMeasurements.Add(tessellation == null ? "dxbc.cache.retarget.hits" : "dxbc.cache.tessellation.hits");
                return entry;
            }
            return null;
        }

        internal static void Store(ByteKey key, ProgramRetargetingPlan plan, StageConversionResult result, QualifiedStageLink link = null)
        {
            if (!result.Success) return;
            var scope = Current;
            if (scope.Find(key)?.Conversions?.count >= MaximumPlansPerProgram) return;
            long bytes = RetainedBytes(plan, result) + (link?.RetainedBytes() ?? 0);
            var facts = scope.Admit(key, bytes, link == null ? "retarget" : "tessellation");
            if (facts != null) facts.Conversions = new CachedStageConversion(facts.Conversions, plan, result, link);
        }

        // Ordered constructor snapshots are immutable. Compare the private mode
        // flags too, including those omitted from public report serialization.
        private static bool SamePlan(ProgramRetargetingPlan a, ProgramRetargetingPlan b)
            => a.Stage == b.Stage && a.StereoInstancing == b.StereoInstancing && a.ForwardEye == b.ForwardEye
            && a.StereoBuffer == b.StereoBuffer
            && Same(a.Buffers, b.Buffers, static (x, y) => x.Register == y.Register && x.Rows == y.Rows
                && SameInts(x.ReadableMasks, y.ReadableMasks))
            && Same(a.Textures, b.Textures, static (x, y) => x.Register == y.Register && x.Dimension == y.Dimension && x.StereoArray == y.StereoArray)
            && SameInts(a.Samplers, b.Samplers)
            && Same(a.EyeLocations, b.EyeLocations, static (x, y) => x.Register == y.Register && x.Row == y.Row && x.Component == y.Component)
            && Same(a.StereoRows, b.StereoRows, static (x, y) => x.SourceRow == y.SourceRow && x.RowCount == y.RowCount
                && x.TargetRow == y.TargetRow && x.IdentityScaleOffset == y.IdentityScaleOffset)
            && a.PerEyeScalarTail?.Register == b.PerEyeScalarTail?.Register
            && a.PerEyeScalarTail?.SourceRow == b.PerEyeScalarTail?.SourceRow
            && a.PerEyeScalarTail?.Component == b.PerEyeScalarTail?.Component
            && Same(a.SignedScalarInputRanges, b.SignedScalarInputRanges, static (x, y) => x.LocationKey == y.LocationKey
                && x.Minimum == y.Minimum && x.Maximum == y.Maximum)
            && a.ObjectInstancing?.InputRegister == b.ObjectInstancing?.InputRegister
            && a.ObjectInstancing?.Mode == b.ObjectInstancing?.Mode
            && a.ObjectInstancing?.BaseBufferRegister == b.ObjectInstancing?.BaseBufferRegister
            && a.ObjectInstancing?.ObjectBufferRegister == b.ObjectInstancing?.ObjectBufferRegister
            && SameInstanceStage(a.InstanceStage, b.InstanceStage) && SameParticle(a.ProceduralParticle, b.ProceduralParticle);

        private static bool SameParticle(OriginalProceduralParticleInstancingPlan a, OriginalProceduralParticleInstancingPlan b)
            => a == b || a != null && b != null && a.TransformOnly == b.TransformOnly && a.InputRegister == b.InputRegister
            && a.BaseBufferRegister == b.BaseBufferRegister && a.ShadowCaster == b.ShadowCaster && a.AlphaBlend == b.AlphaBlend
            && a.ReconstructForwardInverse == b.ReconstructForwardInverse && a.TransfersUnusedInstanceId == b.TransfersUnusedInstanceId
            && a.PairedStereo == b.PairedStereo && SameInts(a.ReadableWordOffsets, b.ReadableWordOffsets);

        private static bool SameInstanceStage(OriginalInstanceStagePlan a, OriginalInstanceStagePlan b)
            => a == b || a != null && b != null && a.Stage == b.Stage && a.Mode == b.Mode && a.BaseBufferRegister == b.BaseBufferRegister
            && a.TransfersInstanceId == b.TransfersInstanceId && a.ConstantCarrierValue == b.ConstantCarrierValue
            && a.UsesStaticInstanceArrays == b.UsesStaticInstanceArrays && a.UsesIdentityOnlyVertex == b.UsesIdentityOnlyVertex
            && a.AllowsInstanceIndependentLoops == b.AllowsInstanceIndependentLoops
            && Same(a.Arrays, b.Arrays, static (x, y) => x.Register == y.Register && x.Profile == y.Profile
                && x.DeclaredRows == y.DeclaredRows && x.ElementStrideBytes == y.ElementStrideBytes && x.UsesStaticIndices == y.UsesStaticIndices
                && SameInts(x.ReadableMasks, y.ReadableMasks) && SameMetadata(x.Metadata, y.Metadata));

        private static bool SameMetadata(OriginalInstanceArrayMetadata a, OriginalInstanceArrayMetadata b)
            => a == b || a != null && b != null && a.Register == b.Register && a.ElementStrideBytes == b.ElementStrideBytes
            && SameInts(a.DeclaredMasks, b.DeclaredMasks)
            && Same(a.Fields, b.Fields, static (x, y) => x.ByteOffset == y.ByteOffset && x.ComponentCount == y.ComponentCount && x.MatrixRows == y.MatrixRows);

        private static bool SameInts(IReadOnlyList<int> a, IReadOnlyList<int> b)
        {
            if (a == b) return true;
            if (a == null || b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private static bool Same<T>(IReadOnlyList<T> a, IReadOnlyList<T> b, Func<T, T, bool> equal) where T : class
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                var x = a[i]; var y = b[i];
                if (x != y && (x == null || y == null || !equal(x, y))) return false;
            }
            return true;
        }

        private static long RetainedBytes(ProgramRetargetingPlan plan, StageConversionResult result)
        {
            // Include collection wrappers, backing arrays and the report shell.
            var report = result.Report;
            long size = 2048L + ArrayBytes(result.Program.Length, 1) + 8L * report.ChangedOriginalInstructionOffsets.Count
                + 128L * plan.Buffers.Count + 80L * (plan.Textures.Count + plan.EyeLocations.Count + plan.StereoRows.Count
                + plan.SignedScalarInputRanges.Count) + 4L * plan.Samplers.Count;
            foreach (var input in report.OriginalInputs) size += 192L + 2L * input.Semantic.Length;
            foreach (var buffer in plan.Buffers)
                if (buffer.ReadableMasks != null) size += 128L + 4L * buffer.ReadableMasks.Count;
            if (plan.ObjectInstancing != null) size += 512;
            if (plan.ProceduralParticle != null) size += 384;
            if (plan.InstanceStage != null)
            {
                size += 256;
                foreach (var array in plan.InstanceStage.Arrays)
                {
                    size += 256L + 4L * array.ReadableMasks.Count;
                    if (array.Metadata != null) size += 384L + 4L * array.Metadata.DeclaredMasks.Count + 80L * array.Metadata.Fields.Count;
                }
            }
            return size;
        }
    }
}
