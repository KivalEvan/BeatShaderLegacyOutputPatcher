using System;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    // This receipt projects only already proved execution trees. Original reports
    // and source payloads do not become current-input execution authority.
    internal sealed class PreparedRetainedCurrentUrpForwardShader
    {
        internal readonly PreviewCurrentUrpForwardArtifact Head;
        internal readonly PreparedMonoCameraArtifact Mono;
        internal readonly long HeadPathId, MonoPathId;
        internal readonly string HeadName, MonoName, HeadSha256, MonoSha256;
        internal ShaderConversionReport Report => Head.Report;
        internal readonly RuntimeBufferPlan[] HeadCameraPlans, MonoCameraPlans;
        internal readonly string[] CameraGlobalWriteNames;
        private PreparedRetainedCurrentUrpForwardShader(PreviewCurrentUrpForwardArtifact head, PreparedMonoCameraArtifact mono,
            OriginalPrivateShaderProjection spi, OriginalPrivateShaderProjection flat)
        {
            Head = head; Mono = mono; HeadPathId = spi.PrivateId; MonoPathId = flat.PrivateId;
            HeadName = Get(spi.PrivateTree, "m_Name").AsString; MonoName = Get(flat.PrivateTree, "m_Name").AsString;
            HeadSha256 = spi.PrivateSha256; MonoSha256 = flat.PrivateSha256;
            // Lighting/probe uploads are private Material bindings. The shared camera producer
            // owns only these proved aliases, including aliases needed by a later mono view.
            HeadCameraPlans = head.UsesStructuralCameraTime
                ? new[] { new RuntimeBufferPlan("UnityPerCamera", SupportContract.Camera128, 128,
                    new[] { new RuntimeBufferParameter("_Time", 0, 4, 0, 0, UnityShaderNumericType.Float32) }) }
                : Array.Empty<RuntimeBufferPlan>();
            MonoCameraPlans = HeadCameraPlans.Concat(mono.Proof.Banks).ToArray();
            CameraGlobalWriteNames = MonoCameraPlans.Select(plan => plan.BindingName).Distinct(StringComparer.Ordinal).ToArray();
        }
        internal static PreparedRetainedCurrentUrpForwardShader Create(PreparationArchive bytes, PreviewCurrentUrpForwardArtifact head,
            PreparedMonoCameraArtifact mono, out PreparationArchive output, OriginalPrivateShaderProjection.ArchiveWorkspace workspace,
            CancellationToken cancellationToken)
        {
            if (head == null || mono == null || !head.UsesUnshadowedCurrentInputs
                || !ReferenceEquals(mono.SourceRole, head) || !ReferenceEquals(mono.Report, head.Report))
                throw new NotSupportedException("Retained current color requires its exact unshadowed head and typed mono source lineage.");
            var monoTree = mono.Proof.CopyPrivateTree();
            var batch = new OriginalPrivateShaderProjection.ArchiveBatch(bytes, workspace);
            try
            {
                var member = batch.Read(bytes).Single(value => value.Name == head.Report.SerializedFile);
                RequireTrees(member.Bytes, member.Name, head, mono, monoTree);
                var stagedHead = Project(bytes, head, head.PrivateTree, null, batch);
                Commit();
                var stagedMono = Project(bytes, head, monoTree, null, batch);
                Commit();
                var retained = new PreparedRetainedCurrentUrpForwardShader(head, mono, stagedHead, stagedMono);
                output = batch.Publish(cancellationToken, workspace);
                ConversionMeasurements.Add("preparation.retained-current-pair-batch.archive-writes");
                return retained;
            }
            catch (Exception failure) when (failure is NotSupportedException || failure is InvalidDataException)
            {
                workspace?.Clear();
                // Preserve the ordered per-role checks and their diagnostics if the batch fails.
            }
            finally { batch.Clear(); }

            cancellationToken.ThrowIfCancellationRequested();
            RequireTree(bytes, head.Report, head.PrivateShaderPathId, head.PrivateTree);
            RequireTree(bytes, head.Report, mono.MonoShaderPathId, monoTree);
            var spi = Project(bytes, head, head.PrivateTree, workspace);
            var flat = Project(spi.Archive, head, monoTree, workspace);
            output = flat.Archive;
            return new PreparedRetainedCurrentUrpForwardShader(head, mono, spi, flat);

            void Commit()
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!batch.TryCommit()) throw new InvalidDataException("Retained current projection exceeds the archive batch budget.");
            }
        }
        private static OriginalPrivateShaderProjection Project(PreparationArchive bytes, PreviewCurrentUrpForwardArtifact head,
            AssetTypeValueField basis, OriginalPrivateShaderProjection.ArchiveWorkspace workspace,
            OriginalPrivateShaderProjection.ArchiveBatch batch = null)
            => OriginalPrivateShaderProjection.Create(bytes, head.Report, (source, version, bigEndian) => {
                Require(head.Proof.MatchesSourcePayload(source.WriteToByteArray(false)),
                    "Retained current projection changed the authenticated original Shader.");
                var form = Get(basis, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
                // Preserve the authenticated tree's serialized dependency references.
                // Named dependency routing could select another execution Shader.
                Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 1
                    && string.IsNullOrEmpty(Get(form, "m_FallbackName").AsString)
                    && Items(form, "m_Dependencies").Count == 0,
                    "Retained current execution requires its sole complete private pass without fallback or named dependency routing.");
                var result = basis.Clone(); var projectedForm = Get(result, "m_ParsedForm");
                string name = "Hidden/ShaderConversion/RetainedCurrent/" + PreviewCameraCaptureArtifact.Hash(basis.WriteToByteArray(bigEndian));
                Get(result, "m_Name").AsString = name; Get(projectedForm, "m_Name").AsString = name;
                var pass = Items(Items(projectedForm, "m_SubShaders")[0], "m_Passes")[0];
                var tags = Items(Get(Get(pass, "m_State"), "m_Tags"), "tags");
                var mode = tags.Single(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase));
                Require(Get(mode, "second").AsString == PreviewCurrentUrpForwardArtifact.CameraTag,
                    "Retained current source has another scheduling role.");
                Get(mode, "second").AsString = PreparedRetainedStockCameraShader.ColorPassTag;
                var restored = result.Clone(); Get(restored, "m_Name").AsString = Get(basis, "m_Name").AsString;
                Get(Get(restored, "m_ParsedForm"), "m_Name").AsString = Get(form, "m_Name").AsString;
                var restoredPass = Items(Items(Get(restored, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[0];
                Get(Items(Get(Get(restoredPass, "m_State"), "m_Tags"), "tags")
                    .Single(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)), "second")
                    .AsString = PreviewCurrentUrpForwardArtifact.CameraTag;
                Require(restored.WriteToByteArray(bigEndian).SequenceEqual(basis.WriteToByteArray(bigEndian)),
                    "Retained current projection changed data beyond private names and sole LightMode.");
                return result;
            }, workspace, batch);

        private static void RequireTrees(byte[] bytes, string member, PreviewCurrentUrpForwardArtifact head,
            PreparedMonoCameraArtifact mono, AssetTypeValueField monoTree)
        {
            var manager = new AssetsManager();
            try
            {
                var assets = manager.LoadAssetsFile(new MemoryStream(bytes, false), member, false);
                RequireTree(manager, assets, head.PrivateShaderPathId, head.PrivateTree);
                RequireTree(manager, assets, mono.MonoShaderPathId, monoTree);
            }
            finally { manager.UnloadAll(); }
        }

        private static void RequireTree(PreparationArchive bytes, ShaderConversionReport report, long id, AssetTypeValueField expected)
        {
            var manager = new AssetsManager();
            try
            {
                var bundle = bytes.OpenBundle(manager, "retained-current-lineage");
                int member = Enumerable.Range(0, bundle.file.BlockAndDirInfo.DirectoryInfos.Count)
                    .Single(index => bundle.file.GetFileName(index) == report.SerializedFile);
                var assets = manager.LoadAssetsFileFromBundle(bundle, member, false);
                RequireTree(manager, assets, id, expected);
            }
            finally { manager.UnloadAll(); }
        }

        private static void RequireTree(AssetsManager manager, AssetsFileInstance assets, long id, AssetTypeValueField expected)
        {
            var tree = manager.GetBaseField(assets, assets.file.GetAssetsOfType(AssetClassID.Shader).Single(info => info.PathId == id));
            bool bigEndian = assets.file.Header.Endianness;
            Require(tree.WriteToByteArray(bigEndian).AsSpan().SequenceEqual(expected.WriteToByteArray(bigEndian)),
                "The final archive changed an exact typed current execution tree.");
        }
    }
}
