using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ShaderConversion.Core;

namespace ShaderConversion
{
    /// <summary>Exact replayed SPI selection for a separately owned, bounded target instance-bank producer.</summary>
    /// <remarks>Every executable array lane is proved from the original checked DXBC. Unread source fields and padding remain in their
    /// original layout, but this target adapter does not reproduce historical allocation bits. Native dispatch, values and lifetime
    /// remain independent obligations. General source admission remains false.</remarks>
    public sealed class OriginalSpiInstancedCameraPreviewProof
    {
        private OriginalSpiInstancedCameraPreviewProof(int[] programs, OriginalInstanceSourceData[] stages)
        { ProgramIndices = Array.AsReadOnly(programs); Stages = Array.AsReadOnly(stages); }
        /// <summary>Exact appended vertex then fragment identity.</summary>
        public IReadOnlyList<int> ProgramIndices { get; }
        /// <summary>Replayed original vertex then fragment index, layout and executable-lane contracts.</summary>
        public IReadOnlyList<OriginalInstanceSourceData> Stages { get; }
        /// <summary>Always false; the caller must supply a separately owned current instance producer and draw.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Checks a fresh zero-based logical draw of one or two objects and complete paired eye invocations.</summary>
        /// <param name="count">Owned logical object count, exactly one or two.</param>
        /// <returns>Whether every selected original stage proves B=0, first=0 and physical count=2*count.</returns>
        public bool ContainsOwnedDraw(int count) => count >= 1 && count <= 2
            && Stages.All(source => source.InstanceStage.ContainsDraw(0, 0, (uint)count, 0, (uint)count * 2));

        /// <summary>Tests whether a complete retained member has any executable read in either metadata element.</summary>
        /// <param name="array">Exact array object in this replayed selection.</param>
        /// <param name="member">Exact complete declaration in that array.</param>
        /// <returns>True when at least one declared member word is read. False imposes no value/getter requirement.</returns>
        /// <exception cref="ArgumentException">The array/member belongs to another selection.</exception>
        public bool ConsumesMember(OriginalInstanceSourceArray array, RuntimeBufferParameter member)
        {
            if (array == null || member == null || !Stages.Any(stage => stage.Arrays.Contains(array)) || !array.Members.Contains(member))
                throw new ArgumentException("Consumed-member queries require this exact replayed array declaration.");
            return MemberRead(array, member);
        }
        private static bool MemberRead(OriginalInstanceSourceArray array, RuntimeBufferParameter member)
        {
            int words = member.MatrixRows == 4 ? 16 : member.ComponentCount;
            for (int element = 0; element < array.Layout.ElementCount; element++)
            for (int word = 0; word < words; word++)
            {
                int offset = element * array.Layout.ElementStrideBytes + member.ByteOffset + 4 * word;
                if ((array.Layout.ReadableMasks[offset / 16] & (1 << (offset % 16 / 4))) != 0) return true;
            }
            return false;
        }

        internal static OriginalSpiInstancedCameraPreviewProof Create(ShaderConversionReport report, IReadOnlyList<int> programs, IReadOnlyDictionary<Tuple<int, int>, OriginalInstanceSourceProfile[]> measured)
        {
            void Require(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
            Require(programs != null && programs.Count == 2 && programs.Distinct().Count() == 2
                && programs.All(index => index >= report.OriginalProgramCount && index < report.OutputProgramCount),
                "Owned original-SPI instances require one exact appended vertex/fragment pair.");
            var spi = report.RuntimeRequirements.Where(requirement => requirement.OriginalSpiSource != null).Select(requirement => requirement.OriginalSpiSource).ToArray();
            var selected = programs.Select(index => spi[index - report.OriginalProgramCount]).ToArray();
            Require(selected[0].Plan.Stage == 1 && selected[1].Plan.Stage == 0 && selected.All(source => source.Plan.Stereo
                && source.Plan.BaseBuffer.HasValue && !source.Plan.StructuredBufferRegister.HasValue
                && source.StaticFirstEye == null && source.CameraPosition == null && source.ConstantCarrier == null
                && source.UniformClippedExit == null && source.NativeFreeVaryingPair == null
                && source.OriginalBufferViewReads.Count == 0 && source.PairedMonoBufferViews.Count == 0
                && selected.Where(peer => peer != source).All(peer => source.LinkedOriginalProgramIndices.Contains(peer.OriginalProgramIndex))),
                "Owned original-SPI instances require complete ordinary paired source mechanics and original stage links.");
            var stages = selected.Select(source =>
            {
                var owners = report.RuntimeRequirements.Where(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex == 0
                    && requirement.OriginalInstanceSource?.Source.OriginalProgramIndex == source.OriginalProgramIndex
                    && requirement.OriginalInstanceSource.Source.Stage == source.Plan.Stage).Select(requirement => requirement.OriginalInstanceSource).ToArray();
                Require(owners.Length == 1, "Owned original-SPI instances require one independently replayed array descriptor for each selected source.");
                var owner = owners.Single(); var stage = owner.InstanceStage;
                Require(measured.TryGetValue(Tuple.Create(source.Plan.Stage, source.OriginalProgramIndex), out var originals)
                    && originals.Length != 0 && originals.All(original => SameMeasuredArrays(owner, original)),
                    "Owned original-SPI array descriptor differs from independently checked retained source reads or metadata.");
                Require(stage != null && stage.Stage == source.Plan.Stage && stage.Mode == OriginalObjectInstanceMode.PairedStereo
                    && stage.BaseBufferRegister == source.Plan.BaseBuffer && stage.TransfersInstanceId
                    && stage.ConstantCarrierValue == null && !stage.UsesFixedFirstObjectElement && !stage.UsesStaticInstanceArrays
                    && !stage.UsesIdentityOnlyVertex && !stage.AllowsInstanceIndependentFragmentLoops
                    && (stage.Stage != 1 || stage.RequiresGenuineVertexInstanceId),
                    "Owned original-SPI instances require genuine original paired indices and unchanged flat stage transfer.");
                Require(owner.Arrays.Count != 0 && owner.Arrays.Count == stage.Arrays.Count
                    && owner.Arrays.All(array => array.Layout.Metadata != null && array.Layout.ElementCount == 2
                        && array.Layout.ElementStrideBytes > 0 && array.Layout.ElementStrideBytes % 16 == 0
                        && array.Layout.ByteSize <= 65536 && !array.Layout.UsesStaticIndices
                        && array.Layout.ReadableMasks.Count == array.Layout.ByteSize / 16
                        && array.Layout.ReadableMasks.Zip(array.Layout.Metadata.DeclaredMasks, (read, declared) => (read & ~declared) == 0).All(value => value)),
                    "Owned original-SPI instances require exact two-element typed layouts and executable reads confined to their declared members.");
                foreach (var array in owner.Arrays)
                {
                    if (array.SourceBufferName == "UnityInstancing_PerDraw0")
                        Require(stage.Stage == 1 && array.StructureName == "unity_Builtins0Array" && array.Layout.ElementStrideBytes == 128
                            && array.Members.Count == 2 && array.Members.All(member => member.NumericType == UnityShaderNumericType.Float32
                                && member.ComponentCount == 4 && member.MatrixRows == 4 && member.ArrayCount == 0
                                && (member.Semantic == "unity_ObjectToWorldArray" && member.ByteOffset == 0
                                    || member.Semantic == "unity_WorldToObjectArray" && member.ByteOffset == 64)),
                            "Owned original-SPI object banks require the exact native object/inverse matrix structure.");
                    else
                        Require(stage.Stage == 0 && array.SourceBufferName.StartsWith("UnityInstancing_", StringComparison.Ordinal)
                            && array.Members.Where(member => MemberRead(array, member)).All(member => member.NumericType == UnityShaderNumericType.Float32 && member.MatrixRows == 0
                                && member.ArrayCount == 0 && member.ComponentCount >= 1 && member.ComponentCount <= 4
                                && !member.Semantic.StartsWith("unity_", StringComparison.Ordinal)),
                            "Owned original-SPI property banks require scalar/vector authored fields; other native producers remain unavailable.");
                }
                return owner;
            }).ToArray();
            Require(stages[0].Arrays.Count == 1 && stages[0].Arrays[0].SourceBufferName == "UnityInstancing_PerDraw0"
                && stages[1].Arrays.Select(array => array.SourceBufferName).Distinct(StringComparer.Ordinal).Count() == stages[1].Arrays.Count,
                "Owned original-SPI instances require one object bank and unambiguous fragment property banks.");
            var proof = new OriginalSpiInstancedCameraPreviewProof(programs.ToArray(), stages);
            Require(proof.ContainsOwnedDraw(1) && proof.ContainsOwnedDraw(2), "Owned original-SPI index capacity cannot supply two complete eye pairs per object.");
            return proof;
        }
        private static bool SameMeasuredArrays(OriginalInstanceSourceData actual, OriginalInstanceSourceProfile measured)
        {
            var a = actual.InstanceStage; var b = measured.Plan;
            bool Member(RuntimeBufferParameter x, RuntimeBufferParameter y) => x.Semantic == y.Semantic && x.ByteOffset == y.ByteOffset
                && x.ComponentCount == y.ComponentCount && x.MatrixRows == y.MatrixRows && x.ArrayCount == y.ArrayCount && x.NumericType == y.NumericType;
            bool Binding(OriginalInstanceArrayBinding x, OriginalInstanceArrayBinding y) => x.Register == y.Register && x.Profile == y.Profile
                && x.ElementStrideBytes == y.ElementStrideBytes && x.DeclaredRows == y.DeclaredRows && x.ByteSize == y.ByteSize
                && x.UsesStaticIndices == y.UsesStaticIndices && x.ReadableMasks.SequenceEqual(y.ReadableMasks)
                && x.Metadata != null && y.Metadata != null && x.Metadata.DeclaredMasks.SequenceEqual(y.Metadata.DeclaredMasks)
                && x.Metadata.Fields.Count == y.Metadata.Fields.Count && x.Metadata.Fields.Zip(y.Metadata.Fields, (left, right) =>
                    left.ByteOffset == right.ByteOffset && left.ComponentCount == right.ComponentCount && left.MatrixRows == right.MatrixRows).All(value => value);
            bool SameArray(OriginalInstanceSourceArray x, OriginalInstanceSourceArray y) => x.SourceBufferName == y.SourceBufferName
                && x.StructureName == y.StructureName && Binding(x.Layout, y.Layout)
                && x.Members.Count == y.Members.Count && x.Members.Zip(y.Members, Member).All(value => value);
            return a != null && b != null && a.Stage == b.Stage && a.Mode == b.Mode && a.BaseBufferRegister == b.BaseBufferRegister
                && a.TransfersInstanceId == b.TransfersInstanceId && a.RequiresGenuineVertexInstanceId == b.RequiresGenuineVertexInstanceId
                && a.ConstantCarrierValue == b.ConstantCarrierValue && a.UsesStaticInstanceArrays == b.UsesStaticInstanceArrays
                && a.UsesIdentityOnlyVertex == b.UsesIdentityOnlyVertex && a.AllowsInstanceIndependentFragmentLoops == b.AllowsInstanceIndependentFragmentLoops
                && a.Arrays.Count == b.Arrays.Count && a.Arrays.Zip(b.Arrays, Binding).All(value => value)
                && actual.Arrays.Count == measured.Arrays.Count && actual.Arrays.Zip(measured.Arrays, SameArray).All(value => value);
        }

    }
}
