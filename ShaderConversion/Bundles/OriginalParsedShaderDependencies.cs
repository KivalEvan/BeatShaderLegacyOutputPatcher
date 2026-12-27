using System.Collections.Generic;
using AssetsTools.NET;
using ShaderConversion.Experimental.OriginalDependencies;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Original opaque dependency declarations and independently qualified original Shader roots.</summary>
    /// <remarks>All selected stored programs converted offline. A rootless declaration retains no proved target association. No declaration is associated with a root by index or name.
    /// Native dependency association, ownership, selection and execution remain mandatory unfulfilled requirements.</remarks>
    public sealed class OriginalParsedShaderDependencies
    {
        private const int MaximumDependencyDeclarationCount = 4096;

        internal OriginalParsedShaderDependencies(string archive, string member, string version, long owner, string payload,
            IReadOnlyList<OriginalParsedShaderDependencyRoot> roots, IReadOnlyList<OriginalParsedShaderDependency> declarations)
        { SourceSha256 = archive; SerializedFile = member; SourceUnityVersion = version; OwnerPathId = owner; OriginalOwnerPayloadSha256 = payload; Roots = roots; Declarations = declarations; }
        /// <summary>SHA-256 of the supplied original evaluation archive, not its converted output.</summary>
        public string SourceSha256 { get; }
        /// <summary>Exact serialized member containing the original owner.</summary>
        public string SerializedFile { get; }
        /// <summary>Exact original serialized Unity version.</summary>
        public string SourceUnityVersion { get; }
        /// <summary>Signed original owner path ID.</summary>
        public long OwnerPathId { get; }
        /// <summary>SHA-256 of the complete original owner payload.</summary>
        public string OriginalOwnerPayloadSha256 { get; }
        /// <summary>Original ordered PPtrs and their independently verified targets; independent of declaration order.</summary>
        public IReadOnlyList<OriginalParsedShaderDependencyRoot> Roots { get; }
        /// <summary>Original ordered opaque label pairs, including repetitions.</summary>
        public IReadOnlyList<OriginalParsedShaderDependency> Declarations { get; }
        /// <summary>Always false. Offline conversion does not certify native dependency behavior.</summary>
        public bool RuntimeAdmissionAllowed => false;

        internal static void Validate(AssetTypeValueField tree, string version, IReadOnlyList<OriginalGraphPointerOccurrence> roots, bool preserveUnresolvedRootless = false)
        {
            var declarations = Items(Field(tree, "m_ParsedForm"), "m_Dependencies");
            if (declarations.Count == 0) return;
            if (preserveUnresolvedRootless && roots.Count == 0)
            {
                // Labels are retained as opaque data, so their representation is
                // qualified by the complete embedded schema, not an Editor patch.
                // This grants no association with a missing root or native service.
                Require(!ShaderSerializationSchema.Read(tree).IsPlayer,
                    "Rootless parsed dependency preservation requires recognized nonplayer Shader storage");
            }
            else Require(version == "2018.1.6f1" && roots.Count != 0,
                "Parsed dependency labels require a qualified original 2018.1.6f1 Shader closure or explicit rootless preservation");
            RequireLimit(declarations.Count <= MaximumDependencyDeclarationCount, "Original parsed dependency declarations exceed the 4096-entry limit");
            foreach (var declaration in declarations)
                RequireValid(Text(declaration, "from").Length != 0 && Text(declaration, "to").Length != 0,
                    "Original parsed dependency declaration contains an empty label");
        }
    }

    /// <summary>An original PPtr occurrence and independently converted target; never associated with a declaration by name.</summary>
    public sealed class OriginalParsedShaderDependencyRoot
    {
        internal OriginalParsedShaderDependencyRoot(int file, long path, string targetMember, string originalPayload, string convertedPayload)
        { FileId = file; PathId = path; TargetMemberId = targetMember; OriginalTargetPayloadSha256 = originalPayload; ConvertedTargetPayloadSha256 = convertedPayload; }
        /// <summary>Original file ID, zero for local or a preserved index in the owner's external table.</summary>
        public int FileId { get; }
        /// <summary>Original signed path ID in the independently verified target member.</summary>
        public long PathId { get; }
        /// <summary>Target identity within the explicit original dependency package; not a host object address.</summary>
        public string TargetMemberId { get; }
        /// <summary>SHA-256 of the complete original target Shader payload.</summary>
        public string OriginalTargetPayloadSha256 { get; }
        /// <summary>SHA-256 of the complete independently converted target Shader payload.</summary>
        public string ConvertedTargetPayloadSha256 { get; }
    }

    /// <summary>An unchanged original dependency declaration; its strings are labels, not object identities.</summary>
    public sealed class OriginalParsedShaderDependency
    {
        internal OriginalParsedShaderDependency(string from, string to) { From = from; To = to; }
        /// <summary>Original dependency label used by the authored declaration.</summary>
        public string From { get; }
        /// <summary>Original target label. Spelling does not establish which serialized PPtr it denotes.</summary>
        public string To { get; }
    }
}
