using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    // One managed creation pass. No graph reports or receipts survive in the immutable load snapshot.
    internal sealed class OriginalGraphLoadQualificationValidation
    {
        private readonly Dictionary<(string, long), OriginalGraphShaderRecord> shaders;
        private readonly OriginalGraphPointerOccurrence[] pointers;
        private int inspectedShaders, nextPointer;

        internal OriginalGraphLoadQualificationValidation(IReadOnlyList<OriginalGraphShaderRecord> shaders,
            IReadOnlyList<OriginalGraphPointerOccurrence> pointers)
        {
            var records = shaders.ToArray(); this.pointers = pointers.ToArray();
            Require(records.All(s => s != null && !string.IsNullOrEmpty(s.MemberId) && s.PathId != 0) &&
                records.Select(s => (s.MemberId, s.PathId)).Distinct().Count() == records.Length &&
                records.Any(s => s.Disposition == OriginalGraphShaderDisposition.Required) && this.pointers.All(p => p != null),
                "Incomplete or duplicate graph Shader/pointer receipts.");
            this.shaders = records.ToDictionary(s => (s.MemberId, s.PathId));
        }

        internal void InspectObject(OriginalConversionMemberRecord member, OriginalObjectPreservationRecord obj)
        {
            if (obj.ClassId != 48) return;
            Require(shaders.TryGetValue((member.MemberId, obj.PathId), out var shader) && shader.MemberName == member.OutputName &&
                shader.SourceUnityVersion == member.Preparation.UnityVersion && shader.OriginalMemberSha256 == member.SourceSha256 &&
                shader.OriginalPayloadSha256 == obj.BeforeSha256 && shader.OutputPayloadSha256 == obj.AfterSha256,
                "Graph Shader identity or output payload differs from its complete member/object receipt.");
            inspectedShaders++;
            if (shader.Disposition == OriginalGraphShaderDisposition.Required)
            {
                var report = shader.Report;
                Require(report != null && report.ShaderPathId == obj.PathId && report.SerializedFile == member.OutputName &&
                    report.OriginalProgramCount > 0 && report.OutputProgramCount > report.OriginalProgramCount &&
                    report.VertexConversions != null && report.StageConversions != null && report.RuntimeRequirements != null &&
                    report.RuntimeBufferPlans != null, "A required graph Shader lacks its complete original conversion report.");
            }
            else
            {
                Require((shader.Disposition == OriginalGraphShaderDisposition.RetainedOutsideSelectedClosure ||
                    shader.Disposition == OriginalGraphShaderDisposition.FontExcluded) && shader.Report == null &&
                    obj.RawExact && obj.BeforeSha256 == obj.AfterSha256, "An excluded or retained graph Shader was changed or claims conversion.");
            }
        }

        internal void InspectPointer(string memberId, long owner, int ownerClass, string field, string type, int fileId, long pathId)
        {
            if (pathId == 0) return;
            Require(nextPointer < pointers.Length, "Final object has a pointer absent from the graph receipts.");
            var p = pointers[nextPointer++];
            Require(p.SourceMemberId == memberId && p.OwnerPathId == owner && p.OwnerClassId == ownerClass &&
                p.Field == field && p.LiteralTargetType == type && p.FileId == fileId && p.PathId == pathId,
                "Final pointer identity, signed ID, literal type or order differs from the graph receipt.");
        }

        internal void Complete(Dictionary<string, OriginalContentLoadPlan.Member> members, OriginalExternalBindingRecord[] externals)
        {
            Require(inspectedShaders == shaders.Count && nextPointer == pointers.Length, "Graph Shader/pointer receipt coverage is incomplete.");
            var bindings = externals.ToDictionary(e => (e.SourceMemberId, e.ExternalIndex));
            foreach (var p in pointers)
            {
                var owner = members[p.SourceMemberId];
                Require(p.FileId >= 0 && p.FileId <= owner.Dependencies.Length, "Graph pointer ordinal is outside its owning external table.");
                string target = p.FileId == 0 ? owner.Id : owner.Dependencies[p.FileId - 1];
                Require(p.TargetMemberId == target && members.TryGetValue(target, out var destination) && destination.Serialized &&
                    destination.Objects.TryGetValue(p.PathId, out int cls) && cls == p.TargetClassId,
                    "Graph pointer target member, signed identity or class differs from the final native dependency topology.");
                if (p.FileId != 0)
                    Require(bindings[(owner.Id, p.FileId)].Targets.Any(t => t.PathId == p.PathId && t.ClassId == p.TargetClassId),
                        "An external graph pointer is absent from its bound target receipts.");
            }
        }

        private static void Require(bool value, string reason) => OriginalContentArchive.Require(value, reason);
    }
}
