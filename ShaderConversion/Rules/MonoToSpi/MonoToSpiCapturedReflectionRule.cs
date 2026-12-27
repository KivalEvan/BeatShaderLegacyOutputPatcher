using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class MonoToSpiCapturedReflectionRule
    {
        private const string Spi="STEREO_INSTANCING_ON",Compatibility="ASSET_PIPELINE_COMPATIBILITY";
        private sealed class Source
        {
            internal AssetTypeValueField Form,Subshader,Pass;
            internal Dictionary<long,string> Names;
            internal ShaderProgramLayout Layout;
            internal UnityProgram[] Programs;
            internal MonoToSpiCapturedReflectionPlan[] Plans;
            internal int[] Partners;
        }
        internal static bool IsCandidate(AssetTypeValueField tree,string version)
            =>MonoToSpiCapturedReflectionProfile.IsCandidate(tree,version);
        internal static ShaderRewrite Patch(AssetTypeValueField tree,string version,bool addTags)
        {
            var source=ReadSource(tree,version);ShaderDependencyRequirements.RequireStandalone(tree,version);return Prepare(addTags,source);
        }
        internal static ShaderRewrite PrepareIntrinsic(AssetTypeValueField tree,string version,bool addTags)
            =>Prepare(addTags,ReadSource(tree,version));
        internal static ShaderRewrite PatchInUnadmittedGraph(AssetTypeValueField tree,string version,bool addTags,
            Experimental.OriginalDependencies.OriginalRequiredShaderGraphCoordinator.Context context)
        {
            var source=ReadSource(tree,version);context.Validate(tree,version);return Prepare(addTags,source);
        }
        private static Source ReadSource(AssetTypeValueField tree,string version)
        {
            ShaderInputValidation.ValidateKnownLayout(tree,version);MonoToSpiCapturedReflectionProfile.RequireOwner(tree,version);
            var form=Field(tree,"m_ParsedForm");var sub=Items(form,"m_SubShaders").Single();var pass=Items(sub,"m_Passes")[1];
            var layout=ShaderProgramLayout.Read(tree,12,version);Require(!layout.IsMixed,"Captured reflection requires its complete original D3D11 source");
            var programs=layout.TargetPrograms.Select(UnityProgram.Parse).ToArray();Require(programs.Length==24,"Captured reflection original program count differs");
            foreach(string stage in new[]{"progGeometry","progHull","progDomain","progRayTracing"})
                Require(!layout.TargetRecords(pass,stage).Any(),"Captured reflection unsupported executable stage: "+stage);
            var names=new Dictionary<long,string>();var entries=Items(pass,"m_NameIndices");
            foreach(var pair in entries)
            {
                long index=Number(pair,"second");string name=Text(pair,"first");RequireValid(index>=0&&index<=ushort.MaxValue&&!names.ContainsKey(index)&&!names.ContainsValue(name),"Captured reflection original name map differs");
                names.Add(index,name);
            }
            Require(entries.Select(e=>Text(e,"first")).SequenceEqual(names.Values.OrderBy(n=>n,StringComparer.Ordinal))
                &&!names.Values.Intersect(new[]{Spi,Compatibility,"UNITY_SINGLE_PASS_STEREO","STEREO_MULTIVIEW_ON","INSTANCING_ON","PROCEDURAL_INSTANCING_ON","DOTS_INSTANCING_ON"}).Any(),
                "Captured reflection requires canonical original MONO names without instance selectors");
            string Name(long index){RequireValid(names.TryGetValue(index,out var name),"Missing captured reflection source name index");return name;}
            var plans=new MonoToSpiCapturedReflectionPlan[24];var partners=Enumerable.Repeat(-1,24).ToArray();var covered=new HashSet<int>();
            foreach(bool vertex in new[]{true,false})
            {
                var selectors=MonoToSpiCapturedReflectionProfile.Selectors(vertex);var records=Items(Field(pass,vertex?"progVertex":"progFragment"),"m_SubPrograms");
                Require(records.Count==selectors.Length,"Captured reflection complete source selector count differs");
                for(int i=0;i<records.Count;i++)
                {
                    var record=records[i];int index=vertex?i:16+i;var selector=selectors[i];
                    Require(Number(record,"m_BlobIndex")==index&&Number(record,"m_GpuProgramType")== (vertex?15:17)
                        &&Number(record,"m_ShaderHardwareTier")==3&&Number(record,"m_ShaderRequirements")==227
                        &&Items(record,"m_GlobalKeywordIndices").Select(k=>Name(Number(k))).SequenceEqual(selector)&&Items(record,"m_LocalKeywordIndices").Count==0,
                        "Captured reflection original selector/model/tier/program index differs");
                    RequireValid(covered.Add(index),"Captured reflection duplicate original program reference");var envelope=programs[index];
                    RequireValid(envelope.Version==201806140&&envelope.ProgramType== (vertex?15:17)&&envelope.Keywords.SequenceEqual(selector)&&envelope.LocalKeywords.Length==0,
                        "Captured reflection original metadata/envelope selector differs");
                    RequirePreserved(envelope.Encode().SequenceEqual(layout.TargetPrograms[index]),"Captured reflection original envelope cannot round-trip");
                    RequirePreserved(UnityBindings.Rewrite(envelope,record,Name,new BufferBindingEdit[0],new HashSet<string>()).SequenceEqual(envelope.Bindings),
                        "Captured reflection original metadata/envelope bindings differ");
                    plans[index]=MonoToSpiCapturedReflectionProfile.Plan(record,vertex,selector.Contains("LIGHTPROBE_SH"),Name);
                }
            }
            var vertices=MonoToSpiCapturedReflectionProfile.Selectors(true);var fragments=MonoToSpiCapturedReflectionProfile.Selectors(false);
            for(int i=0;i<vertices.Length;i++)
            {
                int pair=16+System.Array.FindIndex(fragments,ps=>ps.SequenceEqual(vertices[i].Where(k=>k!="VERTEXLIGHT_ON")));
                RequireValid(pair>=16,"Captured reflection original selector has no fragment partner");partners[i]=pair;if(partners[pair]==-1)partners[pair]=i;
                var proof=D3D11MonoToSpiRetargeter.ValidateCapturedReflectionSource(programs[i].Dxbc,programs[pair].Dxbc,plans[i],plans[pair]);
                RequireProgram(proof.RejectionKind,"Captured reflection complete original pair: "+string.Join("; ",proof.Diagnostics));
            }
            RequirePreserved(covered.Count==24&&plans.All(p=>p!=null)&&partners.All(p=>p>=0),"Captured reflection original program/pair coverage differs");
            return new Source{Form=form,Subshader=sub,Pass=pass,Names=names,Layout=layout,Programs=programs,Plans=plans,Partners=partners};
        }
        private static ShaderRewrite Prepare(bool addTags,Source source)
        {
            var original=source.Layout.TargetPrograms;var output=new List<byte[]>(original);var results=new StageConversionResult[24];var reports=new List<StageConversionReport>();
            for(int i=0;i<24;i++)
            {
                int pair=source.Partners[i];results[i]=D3D11MonoToSpiRetargeter.ConvertCapturedReflection(source.Programs[i].Dxbc,source.Programs[pair].Dxbc,source.Plans[i],source.Plans[pair]);
                RequireProgram(results[i].RejectionKind,"Captured reflection SPI conversion: "+string.Join("; ",results[i].Diagnostics));
                Require(!results[i].Report.UsesFragmentDiscard&&!results[i].Report.WritesFragmentDepth&&results[i].Report.StereoInstancing
                    &&results[i].Report.EyeInputRegister>=0,"Captured reflection added SPI stage behavior differs");
            }
            for(int i=0;i<16;i++)RequirePreserved(results[i].Report.EyeOutputRegister==results[source.Partners[i]].Report.EyeInputRegister,"Captured reflection paired eye carriers differ");
            var pass=source.Pass;var names=source.Names;var nameArray=Array(Field(pass,"m_NameIndices"));
            string Name(long index){RequireValid(names.TryGetValue(index,out var name),"Missing captured reflection name index");return name;}
            long Index(string name)
            {
                var old=names.Where(p=>p.Value==name).ToArray();if(old.Length!=0)return old[0].Key;
                long index=checked(names.Keys.Max()+1);RequireLimit(index<=ushort.MaxValue,"Captured reflection name index overflow");names.Add(index,name);AppendPair(nameArray,name,(int)index);return index;
            }
            long spi=Index(Spi),marker=Index(Compatibility);
            foreach(bool vertex in new[]{true,false})
            {
                var array=Array(Field(Field(pass,vertex?"progVertex":"progFragment"),"m_SubPrograms"));var records=array.Children.ToList();
                foreach(var old in array.Children)
                {
                    int index=(int)Number(old,"m_BlobIndex");var record=old.Clone();var envelope=source.Programs[index].Clone();
                    if(vertex)
                    {
                        var edit=new BufferBindingEdit{SourceName="UnityPerFrame",TargetName="UnityStereoViewBuffer",TargetSize=1056};
                        edit.ParameterNames.Add("unity_MatrixVP","unity_StereoMatrixVP");edit.ParameterOffsets.Add("unity_MatrixVP",512);edit.ParameterArraySizes.Add("unity_MatrixVP",2);
                        envelope.Bindings=UnityBindings.Rewrite(envelope,old,Name,new[]{edit},new HashSet<string>());
                        envelope.Bindings=MonoToSpiStandardProfile.AddCameraBinding(envelope.Bindings);
                        MonoToSpiCapturedReflectionProfile.RewriteVertexMetadata(record,Index);
                    }
                    envelope.Dxbc=results[index].Program;envelope.Keywords=envelope.Keywords.Concat(new[]{Spi,Compatibility}).ToArray();AppendKeywords(record,new[]{spi,marker});
                    SetNumber(Field(record,"m_ShaderRequirements"),227|1L<<11|(vertex?1L<<21:0));
                    RequirePreserved(UnityBindings.Rewrite(envelope,record,Name,new BufferBindingEdit[0],new HashSet<string>()).SequenceEqual(envelope.Bindings),
                        "Captured reflection added metadata/envelope bindings differ");
                    SetNumber(Field(record,"m_BlobIndex"),output.Count);output.Add(envelope.Encode());records.Add(record);reports.Add(results[index].Report);
                }
                ReplaceArray(array,records);
            }
            ReplaceArray(nameArray,nameArray.Children.OrderBy(p=>Text(p,"first"),StringComparer.Ordinal).ToList());
            RequirePreserved(output.Count==48&&reports.Count==24&&output.Take(24).Select((b,i)=>b.SequenceEqual(original[i])).All(v=>v),"Captured reflection original program prefix differs");
            if(addTags)AppendPair(Array(Field(Field(source.Subshader,"m_Tags"),"tags")),"RenderPipeline","UniversalPipeline");source.Layout.Write(output);
            return new ShaderRewrite{OriginalPrograms=original,OutputPrograms=output,Report=new ShaderConversionReport(Text(source.Form,"m_Name"),24,48,new List<ConversionReport>().AsReadOnly(),
                reports.AsReadOnly(),new[]{MonoToSpiCapturedReflectionProfile.StereoBuffer()},MonoToSpiCapturedReflectionProfile.Requirements().ToList().AsReadOnly(),monoToSpi:null)};
        }
        private static void AppendKeywords(AssetTypeValueField record,long[] indices)
        {
            var array=Array(Field(record,"m_GlobalKeywordIndices"));Require(array.TemplateField.Children.Count==2&&array.TemplateField.Children[1].Type=="UInt16"
                &&!array.TemplateField.Children[1].IsArray,"Captured reflection keyword schema differs");var records=array.Children.ToList();
            foreach(long index in indices)records.Add(new AssetTypeValueField{TemplateField=array.TemplateField.Children[1],Value=new AssetTypeValue((ushort)index),Children=new List<AssetTypeValueField>()});
            ReplaceArray(array,records);
        }
    }
}
