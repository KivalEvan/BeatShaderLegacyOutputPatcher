using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion.Unity
{
    // Cold proof for the ordinary dual-view particle pass. It neither loads a
    // Shader nor grants a renderer or Material permission to use it.
    internal static partial class StockTransparentParticlePreparation
    {
        internal const string PassTag = "SRPDEFAULTUNLIT";
        private const string Stereo = "STEREO_INSTANCING_ON";
        internal const string Marker = "ASSET_PIPELINE_COMPATIBILITY";

        internal sealed class Prepared
        {
            internal readonly AssetTypeValueField Tree;
            internal readonly (int Vertex, int Fragment) Mono, Stereo;
            internal Prepared(AssetTypeValueField tree, (int, int) mono, (int, int) stereo)
            { Tree = tree; Mono = mono; Stereo = stereo; }
        }

        internal static Prepared Prepare(OriginalSpiStaticCameraArtifact artifact, IReadOnlyDictionary<string, bool> features,
            CancellationToken cancellation = default)
        {
            if (artifact == null || features == null) throw new ArgumentNullException();
            cancellation.ThrowIfCancellationRequested();
            Require(artifact.ExecutionPassCount == 1 && artifact.Proof.SourcePassCount == 1
                && artifact.OmittedPasses.Count == 0 && string.IsNullOrEmpty(artifact.AuthoredFallback),
                "Ordinary stock particles require one complete authored pass with no fallback or omitted auxiliary.");
            Require(features.All(feature => !feature.Value || !IsEngineSelector(feature.Key)),
                "Ordinary stock particles cannot use a caller-forced camera or instance selector.");

            var tree = artifact.CopyPrivateTree();
            Require(PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(false)) == artifact.Proof.PrivateShaderSha256,
                "Ordinary stock particle preparation requires its exact proved private source.");
            var schema = ShaderSerializationSchema.Read(tree);
            Require(!schema.IsPlayer, "Expected flat original stock particle records.");
            var parsed = Field(tree, "m_ParsedForm");
            var sub = Items(parsed, "m_SubShaders").Single();
            Require(Items(Field(sub, "m_Tags"), "tags").Any(tag => Text(tag, "first").Equals("Queue", StringComparison.OrdinalIgnoreCase)
                && Text(tag, "second").Equals("Transparent", StringComparison.OrdinalIgnoreCase)),
                "The stock particle pass does not declare the ordinary transparent queue.");
            var properties = Items(Field(parsed, "m_PropInfo"), "m_Props").ToDictionary(row => Text(row, "m_Name"), row => Number(row, "m_Type"), StringComparer.Ordinal);
            var pass = Items(sub, "m_Passes").Single();
            var mode = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Single(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase));
            var names = Items(pass, "m_NameIndices").ToDictionary(row => Number(row, "second"), row => Text(row, "first"));
            string Name(long index) => names[index];
            var layout = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, converted: true);
            var programs = layout.TargetPrograms;

            var vertex = Select("progVertex");
            var pixel = Select("progFragment");
            var marked = (Vertex: Index(vertex.Marked), Fragment: Index(pixel.Marked));
            var mono = (Vertex: Index(vertex.Mono), Fragment: Index(pixel.Mono));
            artifact.Proof.ExecutionProof.ValidateSelection(new[] { marked.Vertex, marked.Fragment });
            VerifyPair(vertex.Mono, pixel.Mono, false);
            VerifyPair(vertex.Marked, pixel.Marked, true);
            byte[] originalVertex = programs[mono.Vertex], originalPixel = programs[mono.Fragment];
            ParticleStockStereoProjection.Apply(pass, programs, new[] { marked }, cancellation);
            Field(mode, "first").AsString = "LIGHTMODE";
            Field(mode, "second").AsString = PassTag;
            ShaderMetadataAccess.WritePrograms(layout, programs);
            var verified = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, converted: true).TargetPrograms;
            Require(verified.Count == programs.Count && verified.Zip(programs,(a,b)=>a.SequenceEqual(b)).All(equal=>equal)
                && verified[mono.Vertex].SequenceEqual(originalVertex) && verified[mono.Fragment].SequenceEqual(originalPixel),
                "Ordinary stock projection changed its retained programs during serialization.");
            return new Prepared(tree, mono, marked);

            (AssetTypeValueField Marked, AssetTypeValueField Mono) Select(string stage)
            {
                cancellation.ThrowIfCancellationRequested();
                var rows = layout.TargetRecords(pass, stage).Select(row => (Row: row, Keys: Keys(row))).ToArray();
                var markedRows = rows.Where(row => row.Keys.Contains(Marker) && row.Keys.Contains(Stereo)
                    && !row.Keys.Any(key => key != Marker && key != Stereo && IsEngineSelector(key))).ToArray();
                var domain = new HashSet<string>(markedRows.SelectMany(row => row.Keys).Where(key => !IsEngineSelector(key)), StringComparer.Ordinal);
                var selected = markedRows.Where(row => domain.All(key => row.Keys.Contains(key)==
                    (features.TryGetValue(key,out bool enabled)&&enabled))).ToArray();
                Require(selected.Length==1,"The stored particle selectors do not choose exactly one stock stereo stage.");
                var selectedRow = selected[0];
                var expected = new HashSet<string>(selectedRow.Keys.Where(key => key != Marker && key != Stereo), StringComparer.Ordinal);
                var monos = rows.Where(row => Index(row.Row) < artifact.Report.OriginalProgramCount
                    && !row.Keys.Any(IsEngineSelector) && expected.SetEquals(row.Keys)
                    && Number(row.Row,"m_GpuProgramType")==Number(selectedRow.Row,"m_GpuProgramType")
                    && Number(row.Row,"m_ShaderHardwareTier")==Number(selectedRow.Row,"m_ShaderHardwareTier")).ToArray();
                Require(monos.Length==1,"The stock stereo stage has no unique authored mono partner with the same selectors and tier.");
                return (selectedRow.Row, monos[0].Row);
            }

            void VerifyPair(AssetTypeValueField vs, AssetTypeValueField ps, bool stereo)
            {
                var rows = new[] { vs, ps };
                var programsInPair = new byte[2][];
                var plans = new OriginalSpiPipelineStagePlan[2];
                for (int i=0;i<rows.Length;i++)
                {
                    var row=rows[i];
                    var program=ShaderMetadataAccess.ParseProgram(programs[Index(row)]);
                    UnityBindings.Validate(program,row,Name);
                    var proof=OriginalSpiPipelineSourceLayout.Read(row,Name,1-i,stereo,false,false,program.Dxbc);
                    Require(!proof.Plan.BaseBuffer.HasValue && !proof.Plan.StructuredBufferRegister.HasValue
                        && proof.Textures.All(texture=>texture.UnityDimension==2
                            && properties.TryGetValue(texture.BindingName,out long type)&&type==4)
                        && proof.Buffers.All(buffer=>AllowedGroup(buffer.Layout,stereo,i==0)),
                        "The particle reads an input outside the proved native stock color role.");
                    Require(i!=0||proof.Buffers.Any(buffer=>buffer.Layout.SourceBufferName==(stereo?"UnityStereoGlobals":"UnityPerFrame")),
                        "The particle vertex is missing its exact native camera matrix.");
                    programsInPair[i]=program.Dxbc;
                    plans[i]=proof.Plan;
                }
                Require(D3D11OriginalSpiPipelineSource.ValidateLink(programsInPair,plans,out var linked).Success,
                    "The ordinary particle pair failed executable linkage.");
                Require(linked[0].OriginalInputs.All(input => input.ConsumedMask == 0 || (input.SystemValue == 8 && stereo)
                    || AllowsFacingBillboardInput(input)), "The particle vertex reads outside the stock Facing Billboard input layout.");
            }

            bool AllowedGroup(RuntimeNativeBufferPlan group, bool stereo, bool vertexStage)
            {
                var fields=group.Members.Select(member=>member.Parameter).ToArray();
                if(fields.Length==0||fields.Any(field=>field.NumericType!=UnityShaderNumericType.Float32))return false;
                if(group.SourceBufferName=="UnityPerDraw")
                    return vertexStage&&group.ByteSize==176&&OnlyMatrix(fields,"unity_ObjectToWorld",0,0);
                if(group.SourceBufferName=="UnityPerFrame")
                    return vertexStage&&!stereo&&group.ByteSize==368&&OnlyMatrix(fields,"unity_MatrixVP",272,0);
                if(group.SourceBufferName=="UnityStereoGlobals")
                    return vertexStage&&stereo&&group.ByteSize==1088&&OnlyMatrix(fields,"unity_StereoMatrixVP",384,2);
                if(group.SourceBufferName!="$Globals")return false;
                return fields.All(field=>field.MatrixRows==0&&field.ArrayCount==0&&(
                    properties.TryGetValue(field.Semantic,out long type)
                        &&((type==0||type==1)&&field.ComponentCount==4||(type==2||type==3)&&field.ComponentCount==1)
                    ||field.ComponentCount==4&&field.Semantic.EndsWith("_ST",StringComparison.Ordinal)
                        &&properties.TryGetValue(field.Semantic.Substring(0,field.Semantic.Length-3),out type)&&type==4));
            }

            IEnumerable<string> Keys(AssetTypeValueField row) => row.Children
                .Where(child=>child.FieldName=="m_KeywordIndices"||child.FieldName=="m_GlobalKeywordIndices"||child.FieldName=="m_LocalKeywordIndices")
                .SelectMany(child=>ShaderFields.Array(child).Children.Select(key=>Name(Number(key))));
        }

        private static bool OnlyMatrix(RuntimeBufferParameter[] fields,string semantic,int offset,int count) =>
            fields.Length==1&&fields[0].Semantic==semantic&&fields[0].ByteOffset==offset&&fields[0].MatrixRows==4
            &&fields[0].ComponentCount==4&&fields[0].ArrayCount==count;
        private static bool AllowsFacingBillboardInput(StageInput input)
        {
            if (input.SystemValue != 0 || input.ComponentType != 3 || input.SemanticIndex != 0) return false;
            int mask = input.Semantic.ToUpperInvariant() switch
            {
                "POSITION" => 15, "NORMAL" => 7, "COLOR" => 15, "TEXCOORD" => 3, _ => 0
            };
            return (input.ConsumedMask & ~mask) == 0;
        }
        private static int Index(AssetTypeValueField row) => checked((int)Number(row,"m_BlobIndex"));
        internal static bool IsEngineSelector(string keyword) => keyword==Stereo||keyword==Marker||keyword=="UNITY_SINGLE_PASS_STEREO"
            ||keyword=="STEREO_MULTIVIEW_ON"||keyword=="STEREO_CUBEMAP_RENDER_ON"||keyword=="INSTANCING_ON"
            ||keyword=="PROCEDURAL_INSTANCING_ON"||keyword=="DOTS_INSTANCING_ON";
        private static void Require(bool pass,string reason)
        { if(!pass)throw new NotSupportedException(reason); }
    }
}
