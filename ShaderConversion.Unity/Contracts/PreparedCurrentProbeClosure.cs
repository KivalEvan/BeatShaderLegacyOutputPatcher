using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;
using static ShaderConversion.Unity.PreviewMonoShaderContract;
using Buffer = ShaderConversion.Unity.PreviewMonoShaderContract.Buffer;
using Field = ShaderConversion.Unity.PreviewMonoShaderContract.Field;
using TextureInput = ShaderConversion.Unity.PreviewMonoShaderContract.TextureInput;

namespace ShaderConversion.Unity
{
    internal sealed class PreparedCurrentProbeClosure
    {
        internal readonly CurrentNonProxyCaptureCertificate Programs;
        internal readonly ShaderConversionReport Report;
        internal readonly string OriginalShaderSha256, PrivateShaderSha256;
        private PreparedCurrentProbeClosure(CurrentNonProxyCaptureCertificate programs, ShaderConversionReport report,
            string original, string privateHash)
        { Programs = programs; Report = report; OriginalShaderSha256 = original; PrivateShaderSha256 = privateHash; }

        internal static PreparedCurrentProbeClosure BindProjection(CurrentNonProxyCaptureProgramClosure programs,
            ShaderConversionReport report, OriginalPrivateShaderProjection projection)
        {
            if (programs == null) return null;
            if (projection == null || !programs.BelongsTo(report) || programs.BigEndian != projection.BigEndian
                || programs.ConvertedSourceShaderSha256 != projection.SourceSha256)
                throw new NotSupportedException("Current capture probe migration lost its exact converted source/projection ownership.");
            var expected = programs.CopyShaderTree();
            if (PreviewCameraCaptureArtifact.Hash(expected.WriteToByteArray(projection.BigEndian)) != programs.MigratedShaderSha256)
                throw new NotSupportedException("Current capture probe migration changed its independently closed private tree.");
            string name = Get(projection.PrivateTree, "m_Name").AsString;
            if (Get(Get(projection.PrivateTree, "m_ParsedForm"), "m_Name").AsString != name)
                throw new NotSupportedException("Current capture probe private Shader names disagree.");
            Get(expected, "m_Name").AsString = Get(Get(expected, "m_ParsedForm"), "m_Name").AsString = name;
            var pass = Items(Items(Get(expected, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes").Single();
            var tags = Get(Get(Get(pass, "m_State"), "m_Tags"), "tags");
            var array = tags.TemplateField.IsArray ? tags : Get(tags, "Array");
            var old = array.Children.Where(pair => Get(pair, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (old.Length > 1) throw new NotSupportedException("Current capture probe source has ambiguous LightMode ownership.");
            var tag = ValueBuilder.DefaultValueFieldFromArrayTemplate(array.TemplateField);
            Get(tag, "first").AsString = "LightMode"; Get(tag, "second").AsString = PreviewNativeStockTagHandoff.CameraPassTag(0);
            array.Children = array.Children.Where(pair => !old.Contains(pair)).Concat(new[] { tag }).ToList();
            array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(array.Children.Count));
            if (!projection.MatchesPrivate(expected.WriteToByteArray(projection.BigEndian)))
                throw new NotSupportedException("Current capture probe private tree changed outside its closed program migration, name and exact camera tag.");
            return new PreparedCurrentProbeClosure(programs.Certificate, report, programs.ConvertedSourceShaderSha256,
                projection.PrivateSha256);
        }

        internal PreparedCurrentProbeBinding Bind(PreviewMonoShaderContract contract) => new PreparedCurrentProbeBinding(this, contract);
        internal bool SuppliesShBank(Buffer bank)
        {
            var plan = Programs.ShBanks.SingleOrDefault(value => value.BindingName == bank.Name);
            if (plan == null) return false;
            RequireShBank(bank, plan); return true;
        }
        internal bool SuppliesIndirectSpecularBank(Buffer bank)
        {
            var proof = Programs.IndirectSpecular;
            if (proof == null) return false;
            if (!proof.BelongsTo(Report)) throw new NotSupportedException("Current indirect specular belongs to another complete report.");
            var plan = proof.Banks.SingleOrDefault(value => value.BindingName == bank.Name);
            if (plan == null) return false;
            RequireBank(bank, plan, "indirect specular"); return true;
        }
        internal bool SuppliesSourceShBank(Buffer bank)
        {
            bool named = false;
            foreach (var plan in Programs.SourceShBanks)
            {
                if (plan.SourceBufferName != bank.Name) continue;
                named = true;
                if (bank.Bytes != plan.ByteSize || bank.Fields.Length != plan.Members.Count) continue;
                bool matches = true;
                foreach (var field in bank.Fields)
                {
                    int count = 0;
                    foreach (var member in plan.Members)
                        if (!member.IsMaterialProperty && Same(field, member.Parameter)) count++;
                    if (count != 1) { matches = false; break; }
                }
                if (matches) return true;
            }
            if (!named) return false;
            throw new NotSupportedException("Current capture source SH bank differs from its exact private-alias source declaration.");
        }
        internal bool SkipsDisabledVolume(Buffer bank)
        {
            if (bank.Name != Programs.DisabledVolumeBank.SourceBufferName) return false;
            var plan = Programs.DisabledVolumeBank;
            if (bank.Bytes != plan.ByteSize || bank.Fields.Length != plan.Members.Count
                || !bank.Fields.All(field => plan.Members.Count(member => Same(field, member.Parameter)) == 1))
                throw new NotSupportedException("Current capture disabled-volume declaration changed.");
            return true;
        }
        internal bool SkipsDisabledVolume(TextureInput texture)
        {
            if (texture.Name != Programs.DisabledVolumeTexture.BindingName) return false;
            if (texture.Dimension != Programs.DisabledVolumeTexture.TextureDimension)
                throw new NotSupportedException("Current capture disabled-volume resource dimension changed.");
            return true;
        }
        internal void Validate(PreviewMonoShaderContract contract)
        {
            if (contract?.PreparedNamedCaptureSlot?.Validation.RequiresStructuralValidation == false) return;
            var owner = contract?.PreparedNamedCaptureMaterial;
            if (contract == null || !ReferenceEquals(contract.Report, Report) || owner == null
                || !ReferenceEquals(owner.Prepared.Shader.CurrentProbeClosure, this)
                || owner.Prepared.Shader.SourceShaderSha256 != OriginalShaderSha256
                || owner.Prepared.Shader.PrivateShaderSha256 != PrivateShaderSha256
                || contract.PassIndex != 0 || contract.PrimaryPassCount != 1 || !HasNullableStaticCaptureGroups(contract)
                || contract.Capture?.SourceCapturePass != 0 || contract.Capture.SourceOrdinaryPass != 1
                || contract.Capture.DerivativeOrdinaryPass != 0)
                throw new NotSupportedException("Current capture probes lost their exact original/private Shader, report or sole camera role.");
            owner.Validate();
            ValidateDeclarationsAndOverrides(contract, owner);
        }
        // Requires the exact prepared slot's fresh ValidateSource in this callback-free read prefix.
        internal void ValidateAfterSource(PreviewMonoShaderContract contract)
        {
            if (contract?.PreparedNamedCaptureSlot?.Validation.RequiresStructuralValidation == false) return;
            var owner = contract?.PreparedNamedCaptureMaterial;
            if (contract == null || !ReferenceEquals(contract.Report, Report) || owner == null
                || !ReferenceEquals(owner.Prepared.Shader.CurrentProbeClosure, this)
                || owner.Prepared.Shader.SourceShaderSha256 != OriginalShaderSha256
                || owner.Prepared.Shader.PrivateShaderSha256 != PrivateShaderSha256
                || contract.PassIndex != 0 || contract.PrimaryPassCount != 1
                || contract.Capture?.SourceCapturePass != 0 || contract.Capture.SourceOrdinaryPass != 1
                || contract.Capture.DerivativeOrdinaryPass != 0)
                throw new NotSupportedException("Current capture probes lost their exact original/private Shader, report or sole camera role.");
            ValidateDeclarationsAndOverrides(contract, owner);
        }
        private void ValidateDeclarationsAndOverrides(PreviewMonoShaderContract contract, LoadedNamedCaptureMaterial owner)
        {
            foreach (var bank in contract.Buffers)
            {
                SuppliesIndirectSpecularBank(bank);
                if (Programs.ShBanks.Any(plan => plan.BindingName == bank.Name)) SuppliesShBank(bank);
                else if (!SuppliesSourceShBank(bank) && bank.Fields.Any(field => PreviewCurrentSceneShInputs.IsCoefficient(field.Name)))
                    throw new NotSupportedException("Current capture selected an unclosed SH alias.");
                if (bank.Name == Programs.DisabledVolumeBank.SourceBufferName) SkipsDisabledVolume(bank);
            }
            foreach (var texture in contract.Textures.Where(value => value.Name == Programs.DisabledVolumeTexture.BindingName)) SkipsDisabledVolume(texture);
            foreach (string name in Programs.ShBanks.Select(plan => plan.BindingName)
                .Concat(Programs.SourceShBanks.Select(plan => plan.SourceBufferName))
                .Concat(Programs.IndirectSpecular?.Banks.SelectMany(plan => new[] { plan.BindingName, plan.SourceBufferName }) ?? Enumerable.Empty<string>())
                .Concat(new[] { Programs.DisabledVolumeBank.SourceBufferName }).Distinct(StringComparer.Ordinal))
                if (owner.HasSourceBufferOverride(contract, name))
                    throw new NotSupportedException("Current capture probes cannot replace an authored source bank override: " + name + ".");
        }
        internal static void RequireShBank(Buffer bank, RuntimeBufferPlan plan)
            => RequireBank(bank, plan, "SH");
        private static void RequireBank(Buffer bank, RuntimeBufferPlan plan, string input)
        {
            if (bank.Bytes != plan.ByteSize || bank.Fields.Length != plan.Parameters.Count
                || !bank.Fields.All(field => plan.Parameters.Count(parameter => Same(field, parameter)) == 1))
                throw new NotSupportedException("Current capture " + input + " alias differs from its exact complete compiled field layout.");
        }
        private static bool Same(Field field, RuntimeBufferParameter parameter) => field.Name == parameter.Semantic
            && field.Offset == parameter.ByteOffset && field.Type == (int)parameter.NumericType && field.Components == parameter.ComponentCount
            && field.Rows == parameter.MatrixRows && field.ArraySize == parameter.ArrayCount && field.Count == Math.Max(1, parameter.ArrayCount);
    }

    internal sealed class PreparedCurrentProbeBinding
    {
        private readonly PreparedCurrentProbeClosure closure;
        private readonly PreviewMonoShaderContract contract;
        private readonly IReadOnlyList<Buffer> banks, sourceBanks;
        internal readonly IReadOnlyList<Buffer> IndirectSpecularBanks;
        internal CurrentIndirectSpecularCertificate IndirectSpecular => closure.Programs.IndirectSpecular;
        private readonly Buffer[] disabledBanks;
        private readonly TextureInput[] disabledTextures;
        internal IReadOnlyList<Buffer> AllShBanks => banks;
        internal PreparedCurrentProbeBinding(PreparedCurrentProbeClosure closure, PreviewMonoShaderContract contract)
        {
            this.closure = closure; this.contract = contract; closure.Validate(contract);
            sourceBanks = Array.AsReadOnly(contract.Buffers.Where(closure.SuppliesSourceShBank).ToArray());
            IndirectSpecularBanks = Array.AsReadOnly(contract.Buffers.Where(bank => closure.SuppliesIndirectSpecularBank(bank)
                && bank.Fields.Any(field => !field.UnreadByProgram && !field.UnconsumedVarying)).ToArray());
            banks = Array.AsReadOnly(closure.Programs.ShBanks.Select(plan =>
            {
                var existing = contract.Buffers.SingleOrDefault(bank => bank.Name == plan.BindingName);
                if (existing != null) { PreparedCurrentProbeClosure.RequireShBank(existing, plan); return existing; }
                return new Buffer { Name = plan.BindingName, Bytes = plan.ByteSize, CommonBytes = plan.ByteSize,
                    RequiredKeywords = new HashSet<string>(StringComparer.Ordinal),
                    Fields = plan.Parameters.Select(parameter => new Field { Name = parameter.Semantic, Offset = parameter.ByteOffset,
                        Components = parameter.ComponentCount, Rows = parameter.MatrixRows, Type = (int)parameter.NumericType,
                        ArraySize = parameter.ArrayCount, Count = Math.Max(1, parameter.ArrayCount) }).ToArray() };
            }).ToArray());
            disabledBanks = contract.Buffers.Where(closure.SkipsDisabledVolume).ToArray();
            disabledTextures = contract.Textures.Where(closure.SkipsDisabledVolume).ToArray();
        }
        internal bool SuppliesSourceShBank(Buffer bank) => sourceBanks.Contains(bank)
            && (!contract.PreparedNamedCaptureSlot.Validation.RequiresStructuralValidation || closure.SuppliesSourceShBank(bank));
        internal bool SuppliesIndirectSpecularBank(Buffer bank) => IndirectSpecularBanks.Contains(bank)
            && (!contract.PreparedNamedCaptureSlot.Validation.RequiresStructuralValidation || closure.SuppliesIndirectSpecularBank(bank));
        internal bool SuppliesShField(string bankName, int bytes, Field field)
        {
            var bank = banks.SingleOrDefault(value => value.Name == bankName);
            if (bank == null || !bank.Fields.Contains(field)) return false;
            if (bank.Bytes != bytes) throw new NotSupportedException("Current capture SH alias extent changed.");
            PreparedCurrentProbeClosure.RequireShBank(bank, closure.Programs.ShBanks.Single(plan => plan.BindingName == bankName));
            return true;
        }
        internal bool SkipsDisabledVolume(Buffer bank) => disabledBanks.Contains(bank)
            && (!contract.PreparedNamedCaptureSlot.Validation.RequiresStructuralValidation || closure.SkipsDisabledVolume(bank));
        internal bool SkipsDisabledVolume(TextureInput texture) => disabledTextures.Contains(texture)
            && (!contract.PreparedNamedCaptureSlot.Validation.RequiresStructuralValidation || closure.SkipsDisabledVolume(texture));
        internal void Validate(PreviewMonoShaderContract current)
        {
            if (!contract.PreparedNamedCaptureSlot.Validation.RequiresStructuralValidation) return;
            if (!ReferenceEquals(current, contract)) throw new NotSupportedException("Current capture probe binding belongs to another exact contract.");
            closure.Validate(current);
            ValidateBanks(current);
        }
        // Requires this binding's exact slot source to have been validated in this callback-free read prefix.
        internal void ValidateAfterSource(PreviewMonoShaderContract current)
        {
            if (!contract.PreparedNamedCaptureSlot.Validation.RequiresStructuralValidation) return;
            if (!ReferenceEquals(current, contract)) throw new NotSupportedException("Current capture probe binding belongs to another exact contract.");
            closure.ValidateAfterSource(current);
            ValidateBanks(current);
        }
        private void ValidateBanks(PreviewMonoShaderContract current)
        {
            if (!sourceBanks.All(bank => current.Buffers.Contains(bank) && closure.SuppliesSourceShBank(bank)))
                throw new NotSupportedException("Current capture lost an exact original SH bank/private-alias source association.");
            foreach (var bank in banks) PreparedCurrentProbeClosure.RequireShBank(bank,
                closure.Programs.ShBanks.Single(plan => plan.BindingName == bank.Name));
            foreach (var bank in IndirectSpecularBanks)
                if (!current.Buffers.Contains(bank) || !closure.SuppliesIndirectSpecularBank(bank))
                    throw new NotSupportedException("Current capture lost an exact certified indirect-specular alias.");
            if (!disabledBanks.All(bank => current.Buffers.Contains(bank) && closure.SkipsDisabledVolume(bank))
                || !disabledTextures.All(texture => current.Textures.Contains(texture) && closure.SkipsDisabledVolume(texture)))
                throw new NotSupportedException("Current capture disabled-volume declaration ownership changed.");
        }
        internal void ValidateCopy(Material copy)
        {
            Validate(contract); ValidateCopySelection(copy);
        }
        // Requires this binding's exact slot source to have been validated in this callback-free read prefix.
        internal void ValidateCopyAfterSource(Material copy)
        {
            ValidateAfterSource(contract); ValidateCopySelection(copy);
        }
        private void ValidateCopySelection(Material copy)
        {
            if (!contract.PreparedNamedCaptureSlot.Validation.RequiresStructuralValidation) return;
            var owner = contract.PreparedNamedCaptureMaterial;
            if (!copy || copy.shader != owner.PrivateShader || copy.enableInstancing
                || !copy.IsKeywordEnabled(SupportContract.Keyword) || !copy.IsKeywordEnabled("STEREO_INSTANCING_ON")
                || new[] { "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON" }
                    .Any(keyword => copy.IsKeywordEnabled(keyword) || Shader.IsKeywordEnabled(keyword)))
                throw new NotSupportedException("Current capture probe closure requires its exact owned compatibility/non-object-instanced SPI selection.");
        }
    }
}
