using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using ShaderConversion.Experimental.OriginalDependencies;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Exact stored same-member UsePass association to one replayed original-MONO depth ShadowCaster.</summary>
    /// <remarks>This source-only witness reads a caller-pinned converted archive. It does not alter Shader, Material,
    /// renderer or Mesh data. Native getters, effective Shader/pass selection, complete renderer slot ownership,
    /// actual input delivery and scheduling remain independent requirements. Shader labels resolve a serialized
    /// reference only after its exact original dependency PPtr identifies the target in the same stored member.</remarks>
    public sealed class OriginalRetainedMonoShadowUsePassProof
    {
        private readonly ShaderConversionReport ownerReport, targetReport;
        private OriginalRetainedMonoShadowUsePassProof(string archiveHash, ShaderConversionReport ownerReport,
            ShaderConversionReport targetReport, int ownerPass, int targetPass, string useName,
            byte[] owner, byte[] target, byte[] usePass, byte[] dependencies, byte[] properties,
            OriginalPipelineRetainedMonoShadowCasterProof source)
        {
            ArchiveSha256 = archiveHash; this.ownerReport = ownerReport; this.targetReport = targetReport;
            OwnerPassIndex = ownerPass; TargetPassIndex = targetPass; UseName = useName;
            OwnerShaderSha256 = Hash(owner); TargetShaderSha256 = Hash(target); UsePassSha256 = Hash(usePass);
            DependencyArraySha256 = Hash(dependencies); CompletePropertyInfoSha256 = Hash(properties); SourceProof = source;
        }

        /// <summary>SHA-256 of the exact supplied converted archive.</summary>
        public string ArchiveSha256 { get; }
        /// <summary>Exact serialized member containing the owner and its original dependency.</summary>
        public string SerializedFile => ownerReport.SerializedFile;
        /// <summary>Original owning Shader path ID.</summary>
        public long OwnerShaderPathId => ownerReport.ShaderPathId;
        /// <summary>Exact original target Shader path ID from the same-member dependency array.</summary>
        public long TargetShaderPathId => targetReport.ShaderPathId;
        /// <summary>Original owner UsePass index.</summary>
        public int OwnerPassIndex { get; }
        /// <summary>Uniquely associated original target pass index.</summary>
        public int TargetPassIndex { get; }
        /// <summary>Complete original serialized UsePass label.</summary>
        public string UseName { get; }
        /// <summary>Whole converted owner Shader bytes.</summary>
        public string OwnerShaderSha256 { get; }
        /// <summary>Whole converted target Shader bytes.</summary>
        public string TargetShaderSha256 { get; }
        /// <summary>Whole original programless UsePass entry.</summary>
        public string UsePassSha256 { get; }
        /// <summary>Complete ordered original dependency array, including repeated references.</summary>
        public string DependencyArraySha256 { get; }
        /// <summary>Identical complete property metadata of the owner and target; no matching-only property projection.</summary>
        public string CompletePropertyInfoSha256 { get; }
        /// <summary>Exact retained target stage records, selectors and typed native binding metadata.</summary>
        public OriginalPipelineRetainedMonoShadowCasterProof SourceProof { get; }
        /// <summary>Always false; stored UsePass resolution does not establish the native selected executable.</summary>
        public bool NativeAssociationVerified => false;
        /// <summary>Always false; this proof supplies no runtime draw or input producer.</summary>
        public bool RuntimeAdmissionAllowed => false;

        /// <summary>Replays both reports and resolves an original UsePass through its exact same-member dependency PPtr.</summary>
        /// <param name="convertedArchive">Unchanged converted UnityFS archive, at most 256 MiB compressed and expanded, with at most 4096 members.</param>
        /// <param name="expectedArchiveSha256">Exact archive hash from the caller's pinned artifact receipt.</param>
        /// <param name="ownerReport">Complete flat original-SPI report for the UsePass owning Shader.</param>
        /// <param name="ownerPassIndex">Explicit original UsePass index.</param>
        /// <param name="targetReport">Complete flat original-SPI report for its same-member target Shader.</param>
        /// <param name="featureStates">Complete variable non-stereo shadow selector state.</param>
        /// <returns>An immutable source-only association with retained target stage proof.</returns>
        /// <exception cref="ArgumentNullException">An argument is absent.</exception>
        /// <exception cref="NotSupportedException">The archive, report family, dependency, UsePass or property layout is unsupported.</exception>
        /// <exception cref="InvalidDataException">Archive identity, exact stored ownership or replayed metadata differs.</exception>
        /// <remarks>Call outside rendering. The caller must not mutate archive or report inputs during this call and
        /// must retain unchanged archive bytes and report objects while using the proof. No input snapshot is allocated.
        /// Same-member dependencies and identical owner/target property tables are eligibility limits of this bounded
        /// proof; rejection does not establish that the original Shader is unsupported by Unity. Full source dependency,
        /// subshader, pass, program and property arrays remain unchanged. No Shader-name exception is used.</remarks>
        public static OriginalRetainedMonoShadowUsePassProof Create(byte[] convertedArchive, string expectedArchiveSha256,
            ShaderConversionReport ownerReport, int ownerPassIndex, ShaderConversionReport targetReport,
            IReadOnlyDictionary<string, bool> featureStates)
        {
            if (convertedArchive == null || expectedArchiveSha256 == null || ownerReport == null || targetReport == null
                || featureStates == null) throw new ArgumentNullException();
            var manager = new AssetsManager();
            try
            {
                Require(convertedArchive.Length > 0 && convertedArchive.Length <= 256 * 1024 * 1024,
                    "Stored shadow UsePass requires a bounded converted archive");
                RequirePreserved(expectedArchiveSha256.Length == 64 && Hash(convertedArchive) == expectedArchiveSha256,
                    "Stored shadow UsePass archive differs from the pinned artifact");
                Require(!string.IsNullOrEmpty(ownerReport.SerializedFile) && ownerReport.SerializedFile == targetReport.SerializedFile
                    && ownerReport.ShaderPathId != targetReport.ShaderPathId,
                    "Stored shadow UsePass requires distinct exact Shader reports in one serialized member");
                var archive = new OriginalConversionArchiveReader(convertedArchive, 256 * 1024 * 1024, 4096, CancellationToken.None);
                var members = archive.Members.Where(member => member.Name == ownerReport.SerializedFile).ToArray();
                RequirePreserved(members.Length == 1, "Stored shadow UsePass serialized member is absent or ambiguous");
                var assets = manager.LoadAssetsFile(new MemoryStream(members[0].Bytes, false), members[0].Name, false);
                var shaders = assets.file.GetAssetsOfType(AssetClassID.Shader).ToDictionary(info => info.PathId);
                AssetTypeValueField Read(long id)
                {
                    RequirePreserved(shaders.TryGetValue(id, out var info), "Stored shadow UsePass dependency is not a Shader in its exact member");
                    return manager.GetBaseField(assets, info);
                }
                var owner = Read(ownerReport.ShaderPathId); var target = Read(targetReport.ShaderPathId);
                string version = assets.file.Metadata.UnityVersion;
                var originalOwner = OriginalFlatSpiRetainedMonoShadowReplay.RebuildAndVerify(owner, ownerReport, version);
                var originalTarget = OriginalFlatSpiRetainedMonoShadowReplay.RebuildAndVerify(target, targetReport, version);
                var ownerForm = Field(originalOwner, "m_ParsedForm"); var targetForm = Field(originalTarget, "m_ParsedForm");
                RequirePreserved(Text(ownerForm, "m_Name") == ownerReport.ShaderName && Text(targetForm, "m_Name") == targetReport.ShaderName,
                    "Stored shadow UsePass reports do not identify their exact stored Shader labels");
                var passes = Items(Items(ownerForm, "m_SubShaders").Single(), "m_Passes");
                Require(ownerPassIndex >= 0 && ownerPassIndex < passes.Count && Number(passes[ownerPassIndex], "m_Type") == 1
                    && Number(passes[ownerPassIndex], "m_ProgramMask") == 0
                    && OriginalProceduralSourceProfile.IsProgramless(passes[ownerPassIndex]),
                    "Stored shadow UsePass requires one original programless reference entry");
                var usePass = passes[ownerPassIndex]; string useName = Text(usePass, "m_UseName");
                int delimiter = useName.LastIndexOf('/');
                Require(delimiter > 0 && delimiter < useName.Length - 1, "Stored shadow UsePass label has no exact target/pass partition");
                string shaderName = useName.Substring(0, delimiter), passName = useName.Substring(delimiter + 1);
                Require(Items(ownerForm, "m_Dependencies").Count == 0, "Stored shadow UsePass has unsupported parsed dependency associations");
                var dependencies = Items(originalOwner, "m_Dependencies");
                Require(dependencies.Count > 0 && dependencies.Count <= 4096, "Stored shadow UsePass dependency array is absent or exceeds its bound");
                var matches = new HashSet<long>();
                foreach (var pointer in dependencies)
                {
                    long id = Number(pointer, "m_PathID");
                    Require(Number(pointer, "m_FileID") == 0 && id != 0, "Stored shadow UsePass requires original same-member Shader dependencies");
                    if (Text(Field(Read(id), "m_ParsedForm"), "m_Name") == shaderName) matches.Add(id);
                }
                RequirePreserved(matches.Count == 1 && matches.Contains(targetReport.ShaderPathId),
                    "Stored shadow UsePass label does not resolve uniquely to its exact original dependency PPtr");
                var targetPasses = Items(Items(targetForm, "m_SubShaders").Single(), "m_Passes");
                var targetIndices = Enumerable.Range(0, targetPasses.Count)
                    .Where(index => Number(targetPasses[index], "m_Type") == 0
                        && Text(Field(targetPasses[index], "m_State"), "m_Name") == passName).ToArray();
                RequirePreserved(targetIndices.Length == 1, "Stored shadow UsePass target pass is absent or ambiguous");
                byte[] properties = Field(ownerForm, "m_PropInfo").WriteToByteArray(false);
                RequirePreserved(properties.SequenceEqual(Field(targetForm, "m_PropInfo").WriteToByteArray(false)),
                    "Stored shadow UsePass owner/target complete typed property metadata differs");
                var source = OriginalPipelineRetainedMonoShadowCasterProof.SelectFlatSpiFromReplay(target, targetReport, version,
                    targetIndices[0], featureStates, originalTarget);
                return new OriginalRetainedMonoShadowUsePassProof(expectedArchiveSha256, ownerReport, targetReport,
                    ownerPassIndex, targetIndices[0], useName, owner.WriteToByteArray(false), target.WriteToByteArray(false),
                    usePass.WriteToByteArray(false), Field(originalOwner, "m_Dependencies").WriteToByteArray(false), properties, source);
            }
            catch (UnsupportedProgramException error) { throw new NotSupportedException(error.Message, error); }
            catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            catch (ShaderValidationException error) { throw new InvalidDataException(error.Message, error); }
            finally { manager.UnloadAll(); }
        }

        /// <summary>Checks the unchanged archive and exact report identities retained by Create.</summary>
        /// <param name="convertedArchive">The exact converted archive used for creation.</param>
        /// <param name="owner">The same owning Shader report object.</param>
        /// <param name="target">The same target Shader report object.</param>
        /// <exception cref="InvalidDataException">Archive bytes or report identities differ.</exception>
        public void Validate(byte[] convertedArchive, ShaderConversionReport owner, ShaderConversionReport target)
        {
            if (convertedArchive == null || !ReferenceEquals(ownerReport, owner) || !ReferenceEquals(targetReport, target)
                || Hash(convertedArchive) != ArchiveSha256)
                throw new InvalidDataException("Stored shadow UsePass proof belongs to another exact archive/report pair");
        }

        private static string Hash(byte[] bytes)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
    }
}
