using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public sealed partial class CurrentNonProxyCaptureProgramClosure
    {
        /// <summary>Migrates the exact static-MONO added camera family to private current-SH aliases and proved disabled proxy-volume reads.</summary>
        /// <remarks>Original programs and requirements remain unchanged. The existing runtime must independently prove classic nonproxy renderer state and actual current SH delivery.</remarks>
        public static CurrentNonProxyCaptureProgramClosure CreateStaticMono(AssetTypeValueField converted,
            AssetTypeValueField capture, ShaderConversionReport report, string version, bool bigEndian,
            StaticMonoCaptureReflectionProof reflection = null)
        {
            if (converted == null || capture == null || report == null) throw new ArgumentNullException();
            if (!report.RuntimeRequirements.Any(requirement => requirement.Kind == "StaticMonoOriginalBuffer"
                && requirement.BindingName == "UnityLighting")) return null;
            try
            {
                Require(!bigEndian, "Static current probes require the existing little-endian D3D11 source boundary.");
                var source = reflection?.Source ?? StaticMonoCaptureSourceAttestation.Create(converted, report, version, 1);
                source.Validate(report, Hash(converted.WriteToByteArray(false)), 1);
                var schema = ShaderSerializationSchema.Read(converted);
                Require(!schema.IsPlayer, "Static current probes need complete editor-schema occurrence metadata.");
                var originalPrograms = ShaderProgramLayout.Read(converted, schema.EntrySize, version, true).TargetPrograms.ToArray();
                var sourcePass = Items(Items(Field(converted, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[1];
                Require(Number(sourcePass, "m_ProgramMask") == 6
                    && new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }
                        .Where(stage => sourcePass.Children.Any(field => field.FieldName == stage))
                        .All(stage => Items(Field(sourcePass, stage), "m_SubPrograms").Count == 0),
                    "Static current probes need the complete sole vertex/fragment continuation.");
                var targetSubs = Items(Field(capture, "m_ParsedForm"), "m_SubShaders");
                var targetPasses = targetSubs.Count == 1 ? Items(targetSubs[0], "m_Passes") : null;
                Require(targetPasses != null && targetPasses.Count == 1 && Number(targetPasses[0], "m_Type") == 0,
                    "Static current probes need the authenticated sole capture-free continuation.");
                RequirePreserved(sourcePass.WriteToByteArray(false).SequenceEqual(targetPasses[0].WriteToByteArray(false)),
                    "Static current probes changed the complete source continuation before migration.");
                var target = capture.Clone(); var pass = Items(Items(Field(target, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[0];
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                string Name(long index) => names[index];
                long Index(string name)
                {
                    var found = names.Where(pair => pair.Value == name).ToArray();
                    Require(found.Length <= 1, "Static current SH alias name is ambiguous.");
                    if (found.Length == 1) return found[0].Key;
                    long index = names.Keys.Max() + 1;
                    Require(index <= int.MaxValue, "Static current SH alias name index overflows.");
                    names.Add(index, name); AppendPair(Array(Field(pass, "m_NameIndices")), name, (int)index); return index;
                }
                var programs = ShaderProgramLayout.Read(target, schema.EntrySize, version, true).TargetPrograms.ToArray();
                RequirePreserved(programs.Length == originalPrograms.Length && programs.Zip(originalPrograms,
                    (left, right) => left.SequenceEqual(right)).All(same => same), "Static current probes changed the pre-migration program table.");
                var output = programs.Select(bytes => (byte[])bytes.Clone()).ToArray();
                var sourceLighting = report.RuntimeRequirements.Where(requirement => requirement.Kind == "StaticMonoOriginalBuffer"
                    && requirement.BindingName == "UnityLighting" && requirement.SubShaderIndex == 0 && requirement.PassIndex == 1).ToArray();
                var sourceVolume = report.RuntimeRequirements.Where(requirement => requirement.Kind == "StaticMonoOriginalBuffer"
                    && requirement.BindingName == "UnityProbeVolume" && requirement.SubShaderIndex == 0 && requirement.PassIndex == 1).ToArray();
                var sourceTexture = report.RuntimeRequirements.Where(requirement => requirement.Kind == "StaticMonoOriginalResource"
                    && requirement.BindingName == "unity_ProbeVolumeSH" && requirement.SubShaderIndex == 0 && requirement.PassIndex == 1).ToArray();
                Require(sourceVolume.Length != 0 && sourceVolume.All(value => value.NativeBuffer != null),
                    "Static current probes need complete original volume-bank source descriptors.");
                foreach (var value in sourceVolume) RequireVolumeLayout(value.NativeBuffer);
                Require(sourceVolume.All(value => SameNativeLayout(value.NativeBuffer, sourceVolume[0].NativeBuffer)),
                    "Static current probe source volume layouts differ across occurrences.");
                var aliases = new Dictionary<string, RuntimeBufferPlan>(StringComparer.Ordinal);
                var sourceBanks = new Dictionary<string, RuntimeNativeBufferPlan>(StringComparer.Ordinal);
                var candidates = new List<CurrentNonProxyCaptureCandidate>();
                var patches = new List<CurrentNonProxyCaptureProgramOccurrence>();
                var renamed = new List<Tuple<string, int, long>>();
                int lightingCount = 0, volumeCount = 0;
                foreach (var occurrence in source.Occurrences)
                {
                    int stage = occurrence.Stage == "Vertex" ? 1 : 0;
                    string stageName = stage == 1 ? "progVertex" : "progFragment";
                    var records = Items(Field(pass, stageName), "m_SubPrograms");
                    var record = records[occurrence.AddedRecordIndex];
                    var original = Items(Field(sourcePass, stageName), "m_SubPrograms")[occurrence.OriginalRecordIndex];
                    Require(Number(original, "m_ShaderHardwareTier") == Number(record, "m_ShaderHardwareTier"),
                        "Static current probes changed the source hardware-tier selector.");
                    foreach (string bankName in new[] { "UnityLighting", "UnityProbeVolume" })
                    {
                        var sourceGroups = Items(original, "m_ConstantBuffers").Where(group => Name(Number(group, "m_NameIndex")) == bankName).ToArray();
                        var addedGroups = Items(record, "m_ConstantBuffers").Where(group => Name(Number(group, "m_NameIndex")) == bankName).ToArray();
                        var sourceBindings = Items(original, "m_ConstantBufferBindings").Where(binding => Name(Number(binding, "m_NameIndex")) == bankName).ToArray();
                        var addedBindings = Items(record, "m_ConstantBufferBindings").Where(binding => Name(Number(binding, "m_NameIndex")) == bankName).ToArray();
                        RequirePreserved(sourceGroups.Length <= 1 && sourceGroups.Length == addedGroups.Length
                            && sourceBindings.Length == sourceGroups.Length && addedBindings.Length == addedGroups.Length
                            && sourceGroups.Zip(addedGroups, (left, right) => left.WriteToByteArray(false).SequenceEqual(right.WriteToByteArray(false))).All(same => same)
                            && sourceBindings.Zip(addedBindings, (left, right) => left.WriteToByteArray(false).SequenceEqual(right.WriteToByteArray(false))).All(same => same),
                            "Static current probes changed a complete original lighting/volume declaration or binding before migration.");
                    }
                    RequirePreserved(Number(record, "m_BlobIndex") == occurrence.AddedProgramIndex
                        && Hash(record.WriteToByteArray(false)) == occurrence.AddedRecordSha256,
                        "Static current probe candidate lost its exact attested source record.");
                    var program = UnityProgram.Parse(programs[occurrence.AddedProgramIndex]); string before = Hash(program.Dxbc);
                    var layout = OriginalSpiPipelineSourceLayout.Read(record, Name, stage, true, false, false, program.Dxbc);
                    var lighting = layout.Buffers.Where(bank => bank.Layout.SourceBufferName == "UnityLighting").ToArray();
                    var volumes = layout.Buffers.Where(bank => bank.Layout.SourceBufferName == "UnityProbeVolume").ToArray();
                    var textures = layout.Textures.Where(texture => texture.BindingName == "unity_ProbeVolumeSH").ToArray();
                    Require(lighting.Length <= 1 && volumes.Length <= 1 && textures.Length <= 1,
                        "Static current probe source bank/resource ownership is ambiguous.");
                    string aliasName = null;
                    if (lighting.Length == 1)
                    {
                        var bank = lighting[0];
                        Require(sourceLighting.Any(value => SameNativeLayout(bank.Layout, value.NativeBuffer)),
                            "Static current SH fields differ from the complete original typed source descriptors.");
                        aliasName = "_ShaderConversion_CaptureSH_" + bank.Layout.LayoutId;
                        Require(!names.Values.Contains(aliasName) || aliases.ContainsKey(aliasName),
                            "Static current SH cannot replace a source-owned private alias spelling.");
                        var supplied = new RuntimeBufferPlan("UnityLighting", aliasName, bank.Layout.ByteSize,
                            bank.Layout.Members.Select(member => member.Parameter).ToArray(), RuntimeBufferLifetime.Draw);
                        RequireShLayout(bank.Layout, supplied);
                        var masks = new int[supplied.ByteSize / 16];
                        foreach (var parameter in supplied.Parameters) masks[parameter.ByteOffset / 16] = 15;
                        DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(program.Dxbc, stage, bank.Register, masks, layout.Plan.Textures);
                        aliases[aliasName] = supplied; sourceBanks[bank.Layout.LayoutId] = bank.Layout; lightingCount++;
                    }
                    bool disabled = volumes.Length != 0 || textures.Length != 0;
                    if (disabled)
                    {
                        Require(stage == 0 && lighting.Length == 1 && volumes.Length == 1 && textures.Length == 1
                            && textures[0].UnityDimension == 3 && SameNativeLayout(volumes[0].Layout, sourceVolume[0].NativeBuffer),
                            "Static disabled proxy volume needs its exact paired fragment SH/bank/Texture3D family.");
                        RequireVolumeLayout(volumes[0].Layout);
                        program.Dxbc = DxbcCurrentNonProxyVolume.Adapt(program.Dxbc, layout.Plan, volumes[0].Register, textures[0].Register, out var proof);
                        patches.Add(new CurrentNonProxyCaptureProgramOccurrence(occurrence.AddedProgramIndex, occurrence.AddedRecordIndex, true,
                            before, Hash(program.Dxbc), volumes[0].Register, textures[0].Register, proof.EnableInstruction, proof.EnableSourceOperand));
                        volumeCount++;
                    }
                    if (aliasName != null)
                    {
                        var group = Items(record, "m_ConstantBuffers").Single(bank => Name(Number(bank, "m_NameIndex")) == "UnityLighting");
                        long oldName = Number(group, "m_NameIndex");
                        var binding = Items(record, "m_ConstantBufferBindings").Single(value => Number(value, "m_NameIndex") == oldName);
                        program.Bindings = UnityBindings.Rewrite(program, record, Name,
                            new[] { new BufferBindingEdit { SourceName = "UnityLighting", TargetName = aliasName, TargetSize = lighting[0].Layout.ByteSize } }, new HashSet<string>());
                        SetNumber(Field(group, "m_NameIndex"), Index(aliasName)); SetNumber(Field(binding, "m_NameIndex"), Index(aliasName));
                        RequirePreserved(UnityBindings.Rewrite(program, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(program.Bindings),
                            "Static current SH alias metadata/envelope binding does not round-trip.");
                        renamed.Add(Tuple.Create(stageName, occurrence.AddedRecordIndex, oldName));
                    }
                    output[occurrence.AddedProgramIndex] = program.Encode();
                    candidates.Add(new CurrentNonProxyCaptureCandidate(occurrence, before, Hash(program.Dxbc), aliasName, disabled,
                        Hash(record.WriteToByteArray(false))));
                }
                Require(lightingCount == sourceLighting.Length && volumeCount == sourceVolume.Length && volumeCount == sourceTexture.Length
                    && aliases.Count != 0 && patches.Count != 0 && candidates.Count == source.Occurrences.Count,
                    "Static current probes do not cover every original lighting/volume/resource occurrence.");
                RequirePreserved(output.Take(report.OriginalProgramCount).Zip(programs, (left, right) => left.SequenceEqual(right)).All(same => same),
                    "Static current probe migration changed an original program.");
                ShaderProgramLayout.Read(target, schema.EntrySize, version, true).Write(output);
                var restored = target.Clone(); var restoredPass = Items(Items(Field(restored, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[0];
                foreach (var edit in renamed)
                {
                    var record = Items(Field(restoredPass, edit.Item1), "m_SubPrograms")[edit.Item2];
                    var group = Items(record, "m_ConstantBuffers").Single(bank => names[Number(bank, "m_NameIndex")].StartsWith("_ShaderConversion_CaptureSH_", StringComparison.Ordinal));
                    var binding = Items(record, "m_ConstantBufferBindings").Single(value => Number(value, "m_NameIndex") == Number(group, "m_NameIndex"));
                    SetNumber(Field(group, "m_NameIndex"), edit.Item3); SetNumber(Field(binding, "m_NameIndex"), edit.Item3);
                }
                ReplaceArray(Array(Field(restoredPass, "m_NameIndices")), Items(targetPasses[0], "m_NameIndices").Select(pair => pair.Clone()).ToList());
                ShaderProgramLayout.Read(restored, schema.EntrySize, version, true).Write(programs);
                var normalized = capture.Clone(); ShaderProgramLayout.Read(normalized, schema.EntrySize, version, true).Write(programs);
                RequirePreserved(restored.WriteToByteArray(false).SequenceEqual(normalized.WriteToByteArray(false)),
                    "Static current probes changed metadata outside their exact SH bank aliases/name entries and program table.");
                source.Validate(report, Hash(converted.WriteToByteArray(false)), 1);
                return new CurrentNonProxyCaptureProgramClosure(target, report, Hash(capture.WriteToByteArray(false)), Hash(target.WriteToByteArray(false)),
                    aliases.Values, patches, source.Occurrences.Count, sourceVolume[0].NativeBuffer,
                    new RuntimeNativeTexturePlan("unity_ProbeVolumeSH", 3, "Retained original Texture3D declaration; exact disabled-proxy branch proof supplies no live volume contents."),
                    source.SourceShaderSha256, false, candidates, sourceBanks.Values);
            }
            catch (UnsupportedProgramException error) { throw new NotSupportedException(error.Message, error); }
            catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            catch (ShaderValidationException error) { throw new System.IO.InvalidDataException(error.Message, error); }
        }

        private static bool SameNativeLayout(RuntimeNativeBufferPlan actual, RuntimeNativeBufferPlan source)
            => actual != null && source != null && actual.SourceBufferName == source.SourceBufferName
                && actual.ByteSize == source.ByteSize && actual.Members.Count == source.Members.Count
                && actual.Members.All(member => source.Members.Count(other =>
                    member.IsMaterialProperty == other.IsMaterialProperty && Same(member.Parameter, other.Parameter)) == 1);
    }
}
