using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using AssetsTools.NET;

namespace ShaderConversion.Unity
{
    // The source channel codes are not current VertexAttribute values. This optional
    // certificate interprets one proved legacy direct-input shape; no input is waived.
    internal sealed class PreviewLegacyParticleChannels
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        private readonly string sourceVersion;
        private readonly object[] programs;
        private PreviewLegacyParticleChannels(string version, object[] programs) { sourceVersion = version; this.programs = programs; }

        internal int Canonical(int source) => source == 2 ? 3 : source == 3 ? 4 : source;
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["SourceUnityVersion"] = sourceVersion,
            ["RawSourceChannels"] = new[] { 0, 2, 3 }, ["CanonicalChannels"] = new[] { 0, 3, 4 },
            ["Semantics"] = new[] { "POSITION0", "COLOR0", "TEXCOORD0" }, ["VertexPrograms"] = programs,
            ["SourceChannelsAndProgramsRetained"] = true, ["InputOrStreamSupplied"] = false
        };

        internal static PreviewLegacyParticleChannels TryRead(AssetTypeValueField tree, ShaderConversionReport report,
            PreviewMonoShaderContract contract, string sourceVersion)
        {
            if (sourceVersion == null || !(sourceVersion.StartsWith("2017.3.", StringComparison.Ordinal)
                || sourceVersion.StartsWith("2017.4.", StringComparison.Ordinal)) || !contract.Channels.SequenceEqual(new[] { 0, 2, 3 })) return null;
            try { return Read(tree, report, contract, sourceVersion); }
            catch (InvalidDataException) { return null; }
        }

        private static PreviewLegacyParticleChannels Read(AssetTypeValueField tree, ShaderConversionReport report,
            PreviewMonoShaderContract contract, string sourceVersion)
        {
            if (!ShaderSerializationSchema.TryRead(tree, out var schema) || schema.EntrySize != 8 || schema.HasLocalKeywordArrays
                || schema.HasProceduralFlag || schema.IsPlayer) return null;
            var subshaders = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            if (subshaders.Count == 0) return null;
            var passes = Items(subshaders[0], "m_Passes");
            int sourcePass = contract.TypedCameraMaterialGroups?.Artifact.SourcePassIndex(contract.PassIndex) ?? contract.PassIndex;
            if (sourcePass < 0 || sourcePass >= passes.Count) return null;
            var pass = passes[sourcePass];
            if (Number(pass, "m_Type") != 0) return null;
            var names = new Dictionary<long, string>();
            foreach (var item in Items(pass, "m_NameIndices"))
            {
                long index = Number(item, "second");
                if (names.ContainsKey(index)) return null;
                names.Add(index, Get(item, "first").AsString);
            }
            var records = Items(Get(pass, "progVertex"), "m_SubPrograms");
            if (records.Count == 0 || report.OriginalProgramCount <= 0 || report.OutputProgramCount <= report.OriginalProgramCount) return null;
            var layout = ShaderMetadataAccess.ReadLayout(tree, 8, sourceVersion, true, false, failureContext: "Legacy particle channel signature proof failed.", includeReason: false);
            var blobs = layout.TargetPrograms.ToArray();
            if (blobs.Length != report.OutputProgramCount) return null;
            bool original = false, addedSpi = false; var evidence = new List<object>();
            foreach (var record in records)
            {
                int blob = Number(record, "m_BlobIndex");
                if (blob < 0 || blob >= blobs.Length || Number(record, "m_GpuProgramType") != 15 && Number(record, "m_GpuProgramType") != 16) return null;
                var channels = Get(record, "m_Channels");
                if (Number(channels, "m_SourceMap") != 13 || !Items(channels, "m_Channels").OrderBy(item => Number(item, "source"))
                    .Select(item => Number(item, "source") + ":" + Number(item, "target")).SequenceEqual(new[] { "0:0", "2:1", "3:4" })) return null;
                var keywords = new List<string>();
                foreach (var item in Items(record, "m_KeywordIndices"))
                {
                    if (!names.TryGetValue(item.AsInt, out var keyword)) return null;
                    keywords.Add(keyword);
                }
                var keys = keywords.ToArray();
                bool added = keys.Contains(SupportContract.Keyword);
                if (added != (blob >= report.OriginalProgramCount)) return null;
                original |= !added; addedSpi |= added && keys.Contains("STEREO_INSTANCING_ON");
                var program = ShaderMetadataAccess.ParseProgram(blobs[blob], failureContext: "Legacy particle channel signature proof failed.", includeReason: false);
                var dxbc = program.Dxbc;
                if (!Core.D3D11ProgramValidator.Validate(dxbc).Success) return null;
                var core = typeof(Core.D3D11ProgramValidator).Assembly;
                var sections = Sequence(Invoke(core, "ShaderConversion.Core.DxbcFormat", "ParseContainer", dxbc));
                var code = sections.Where(section => (string)Member(section, "Tag") == "SHDR" || (string)Member(section, "Tag") == "SHEX").ToArray();
                var signatures = sections.Where(section => (string)Member(section, "Tag") == "ISGN").ToArray();
                if (code.Length != 1 || signatures.Length != 1) return null;
                uint model = Convert.ToUInt32(Member(Invoke(core, "ShaderConversion.Core.DxbcFormat", "DecodeShader", Member(code[0], "Data")), "Version"));
                if (Convert.ToUInt32(program.ProgramType) != Number(record, "m_GpuProgramType")
                    || model != (Number(record, "m_GpuProgramType") == 15 ? 0x10040u : 0x10050u)) return null;
                var input = Sequence(Invoke(core, "ShaderConversion.Core.DxbcFormat", "DecodeSignature",
                    Member(signatures[0], "Data")));
                var attributes = input.Where(item => Convert.ToInt32(Member(item, "SystemValue")) == 0).ToArray();
                bool Has(string semantic, int mask) => attributes.Count(item => string.Equals((string)Member(item, "Name"), semantic, StringComparison.OrdinalIgnoreCase)
                    && Convert.ToInt32(Member(item, "SemanticIndex")) == 0 && Convert.ToInt32(Member(item, "ComponentType")) == 3
                    && Convert.ToInt32(Member(item, "Mask")) == mask) == 1;
                var systemInputs = input.Except(attributes).ToArray();
                if (attributes.Length != 3 || !Has("POSITION", 15) || !Has("COLOR", 15) || !Has("TEXCOORD", 3) || systemInputs.Length > 1
                    || systemInputs.Any(item => !added || !keys.Contains("STEREO_INSTANCING_ON") || Convert.ToInt32(Member(item, "SystemValue")) != 8
                        || !string.Equals((string)Member(item, "Name"), "SV_InstanceID", StringComparison.OrdinalIgnoreCase)
                        || Convert.ToInt32(Member(item, "ComponentType")) != 1 || Convert.ToInt32(Member(item, "Mask")) != 1)) return null;
                using (var sha = SHA256.Create()) evidence.Add(new Dictionary<string, object>
                {
                    ["BlobIndex"] = blob, ["HardwareTier"] = Number(record, "m_ShaderHardwareTier"), ["Keywords"] = keys,
                    ["DxbcSha256"] = string.Concat(sha.ComputeHash(dxbc).Select(value => value.ToString("x2")))
                });
            }
            return original && addedSpi ? new PreviewLegacyParticleChannels(sourceVersion, evidence.ToArray()) : null;
        }

        private static AssetTypeValueField Get(AssetTypeValueField value, string name) => PreviewMonoShaderContract.Get(value, name);
        private static List<AssetTypeValueField> Items(AssetTypeValueField value, string name) => PreviewMonoShaderContract.Items(value, name);
        private static int Number(AssetTypeValueField value, string name) => PreviewMonoShaderContract.Number(value, name);
        private static object Member(object value, string name) => value.GetType().GetField(name, Flags)?.GetValue(value)
            ?? value.GetType().GetProperty(name, Flags)?.GetValue(value);
        private static object[] Sequence(object value) => ((IEnumerable)value).Cast<object>().ToArray();
        private static object Invoke(Assembly assembly, string type, string method, params object[] args)
        {
            try { return assembly.GetType(type, true).GetMethod(method, Flags).Invoke(null, args); }
            catch (TargetInvocationException error) { throw new InvalidDataException("Legacy particle channel signature proof failed.", error.InnerException); }
        }
    }
}
