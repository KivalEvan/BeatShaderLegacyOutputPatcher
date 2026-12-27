using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using D = ShaderConversion.Core.DxbcFormat;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // The compiled source contains one external word in an otherwise authored
    // Props group. Its declaration establishes an ABI, not a value producer.
    internal sealed class LegacyOriginalPropsValueProfile
    {
        internal const string BufferName = "Props";
        internal const string Semantic = "_OffsetMesswiththi";
        internal int ByteOffset => 36;
        internal int ReadableMask => 2;
        internal int[] PropsReadableMasks => new[] { 7, 15, 15, 15, 3, 3, 7, 7, 3, 3, 1 };
        private bool validated;
        private const string RequiredValue = "UNFULFILLED exact original Unity 2019.3.15f1 authored-shader external Float32 _OffsetMesswiththi at Props byte36, cb2 row2.y, in the complete unchanged 176-byte mixed material/external group. This custom uniform is not a Unity builtin. Preserve its exact original numeric word, exceptional values, original material/global/renderer assignment and precedence, draw/update timing and lifetime. Retain the original MAD of this word with the exact 0x3eaaaaab literals into the original texture coordinates. Keep all authored fields/defaults/ranges/flags/overrides and every original unread field/padding word. Do not bind a replacement group, fabricate a default, copy another property, clamp or reconstruct an offset. The original external value/assignment/update producer remains required and unfulfilled; no provider, script behavior, renderer service or runtime admission is supplied.";

        private sealed class FieldContract
        {
            internal readonly string Name;
            internal readonly int Offset, Width;
            internal FieldContract(string name, int offset, int width = 1)
            { Name = name; Offset = offset; Width = width; }
        }

        private static readonly FieldContract[] PropsFields = {
            new FieldContract("_Color",0,4), new FieldContract("_Glow",16), new FieldContract("_UseSecondDisplace",20),
            new FieldContract("_RgbScale",24), new FieldContract("_Rgb",28), new FieldContract("_ColorIntensity",32),
            new FieldContract(Semantic,36), new FieldContract("_RGBspeed",40), new FieldContract("_RotateRainbow",44),
            new FieldContract("_UseHueShift",48), new FieldContract("_Hue",52), new FieldContract("_X",56),
            new FieldContract("_FadeMaskIntensity",60), new FieldContract("_Texture1Speed",64,4),
            new FieldContract("_Texture2Speed_copy",80,4), new FieldContract("_Texture2intensity",96),
            new FieldContract("_Texture1intensity",100), new FieldContract("_Customcolorreactive",104),
            new FieldContract("_Huecolor",112,4), new FieldContract("_Amount",128), new FieldContract("_Hardness",132),
            new FieldContract("_FadeMaskspeed",144,4), new FieldContract("_Flip",160)
        };
        private static readonly string[] PropertyNames = {
            "_Color", "_CustomColors", "_Glow", "_ColorIntensity", "_Rgb", "_RotateRainbow", "_RgbScale", "_RGBspeed",
            "_MainTexture", "_Texture1", "_Texture1Speed", "_Texture1intensity", "_UseSecondDisplace", "_Texture",
            "_Texture2Speed_copy", "_Texture2intensity", "_UseHueShift", "_X", "_Flip", "_Amount", "_Hardness", "_Hue",
            "_Customcolorreactive", "_Huecolor", "_FadeMask", "_FadeMaskIntensity", "_FadeMaskspeed", "_Cutoff"
        };
        private static readonly int[] PropertyTypes = { 0,2,2,2,2,2,2,2,4,4,1,3,2,4,1,3,2,2,2,2,3,3,2,0,4,3,1,3 };
        private static readonly string[] Textures = { "_Texture1", "_Texture", "_MainTexture", "_FadeMask" };

        internal RuntimeNativeBufferMember Member
            => new RuntimeNativeBufferMember(new RuntimeBufferParameter(Semantic,36,1),false,Value(new RuntimeBufferParameter(Semantic,36,1)));

        internal string Value(RuntimeBufferParameter field)
        {
            Require(validated,"Original Props external value lacks its compiled read proof");
            Require(field != null && field.Semantic == Semantic && field.ByteOffset == 36 && field.ComponentCount == 1
                && field.MatrixRows == 0 && field.ArrayCount == 0 && field.NumericType == UnityShaderNumericType.Float32,
                "Original Props external value descriptor differs");
            return RequiredValue;
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
        {
            Require(validated,"Original Props external value has not been qualified");
            return new ShaderRuntimeRequirement("OriginalAuthoredPropsValue",Semantic,RequiredValue
                + " Preserve every original program/index, selector, property tree, resource/sampler, dependency/fallback pointer, pass state and source capability flag. The stored instancing flag is retained; these static programs do not prove object instancing. Native time, viewer/shadow draw selection, source-eye/destination agreement, targets, source inputs and delivery remain independent unfulfilled obligations.",subshader,pass);
        }

        internal static bool IsPresent(AssetTypeValueField pristinePass, string version, Func<long,string> name)
            => version == "2019.3.15f1" && Items(Field(pristinePass,"progFragment"),"m_SubPrograms")
                .Any(r => Items(r,"m_ConstantBuffers").Any(b => name(Number(b,"m_NameIndex")) == BufferName
                    && Items(b,"m_VectorParams").Any(f => name(Number(f,"m_NameIndex")) == Semantic)));

        internal static LegacyOriginalPropsValueProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo,
            bool cubemap, string version, AssetTypeValueField pristinePass, Func<long,string> name,
            Dictionary<string,AssetTypeValueField> properties)
        {
            if (stage != 0 || !IsPresent(pristinePass,version,name)) return null;
            Require(!cubemap,"Original Props external value cannot use a viewer cubemap draw");
            RequireCohort(pristinePass,name,properties);
            int selector = Selector(record,0,name);
            Require(((selector & 1) != 0) == stereo,"Original Props source stereo differs");
            RequireRecord(record,0,stereo,name);
            return new LegacyOriginalPropsValueProfile();
        }

        // Invoke on the untouched complete source pass before any stage is
        // appended. The descriptor never replaces the original group or math.
        internal static void ValidateOriginalPassIfPresent(AssetTypeValueField pristinePass, string version,
            Func<long,string> name, Dictionary<string,AssetTypeValueField> properties, Func<long,byte[]> originalDxbc)
        {
            if (!IsPresent(pristinePass,version,name)) return;
            RequireCohort(pristinePass,name,properties);
            var fragments = Items(Field(pristinePass,"progFragment"),"m_SubPrograms");
            foreach (var vertex in Items(Field(pristinePass,"progVertex"),"m_SubPrograms"))
            {
                int selector = Selector(vertex,1,name);
                bool stereo = (selector & 1) != 0;
                var fragment = fragments.Single(f => Selector(f,0,name) == (selector & 7));
                byte[] vs = originalDxbc(Number(vertex,"m_BlobIndex")), ps = originalDxbc(Number(fragment,"m_BlobIndex"));
                ValidateVertex(vs,stereo);
                var profile = new LegacyOriginalPropsValueProfile(); profile.ValidateProgram(ps,2);
                var link = D3D11ProgramRetargeter.ValidateOriginalParticleLink(vs,RequireRecord(vertex,1,stereo,name),
                    ps,RequireRecord(fragment,0,stereo,name));
                RequireProgram(link.RejectionKind,"Original Props source producer/link: " + string.Join("; ",link.Diagnostics));
            }
        }

        private static void RequireCohort(AssetTypeValueField pass, Func<long,string> name,
            Dictionary<string,AssetTypeValueField> properties)
        {
            Require(Number(pass,"m_Type") == 0 && Number(pass,"m_ProgramMask") == 6
                && Field(pass,"m_HasInstancingVariant").AsBool && !Field(pass,"m_HasProceduralInstancingVariant").AsBool
                && Text(pass,"m_UseName") == "" && Text(pass,"m_TextureName") == ""
                && new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.All(s => Items(Field(pass,s),"m_SubPrograms").Count == 0),
                "Unqualified original Props pass/stage/capability cohort");
            var modes = Items(Field(Field(pass,"m_State"),"m_Tags"),"tags").Where(t => Text(t,"first").Equals("LightMode",StringComparison.OrdinalIgnoreCase))
                .Select(t => Text(t,"second")).ToArray();
            Require(modes.Length == 1 && modes[0].Equals("ForwardBase",StringComparison.OrdinalIgnoreCase),"Original Props requires its measured ForwardBase pass");
            Require(!properties.ContainsKey(Semantic) && properties.Count == PropertyNames.Length
                && PropertyNames.Select((n,i) => properties.TryGetValue(n,out var p) && Number(p,"m_Type") == PropertyTypes[i]).All(v => v),
                "Unqualified original Props complete property ownership/type family");
            Require(Textures.All(n => Number(Field(properties[n],"m_DefTexture"),"m_TexDim") == 2)
                && new[] { "_Texture1_ST", "_Texture_ST", "_FadeMask_ST" }.All(n => !properties.ContainsKey(n)),
                "Original Props requires its exact authored ordinary textures/transforms");
            var vertices = Items(Field(pass,"progVertex"),"m_SubPrograms"); var fragments = Items(Field(pass,"progFragment"),"m_SubPrograms");
            Require(vertices.Count == 16 && fragments.Count == 8 && vertices.Select(r => Selector(r,1,name)).SequenceEqual(Enumerable.Range(0,16))
                && fragments.Select(r => Selector(r,0,name)).SequenceEqual(Enumerable.Range(0,8)),"Unqualified original Props complete paired selector order");
            var indices = vertices.Concat(fragments).Select(r => Number(r,"m_BlobIndex")).ToArray();
            RequireValid(indices.Distinct().Count() == indices.Length && indices.Select((v,i) => v == indices[0]+i).All(v => v),
                "Original Props source program indices must remain distinct and consecutive");
            foreach (var vertex in vertices) RequireRecord(vertex,1,(Selector(vertex,1,name)&1)!=0,name);
            foreach (var fragment in fragments) RequireRecord(fragment,0,(Selector(fragment,0,name)&1)!=0,name);
        }

        private static int Selector(AssetTypeValueField record, int stage, Func<long,string> name)
        {
            var keys = Items(record,"m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            bool stereo = keys.Contains("UNITY_SINGLE_PASS_STEREO"), probe = keys.Contains("LIGHTPROBE_SH"),
                shadow = keys.Contains("SHADOWS_SCREEN"), vertex = keys.Contains("VERTEXLIGHT_ON");
            Require(keys.SequenceEqual(new[] { "DIRECTIONAL" }.Concat(probe ? new[] { "LIGHTPROBE_SH" } : new string[0])
                    .Concat(shadow ? new[] { "SHADOWS_SCREEN" } : new string[0]).Concat(stereo ? new[] { "UNITY_SINGLE_PASS_STEREO" } : new string[0])
                    .Concat(vertex ? new[] { "VERTEXLIGHT_ON" } : new string[0])) && (stage == 1 || !vertex)
                && Items(record,"m_LocalKeywordIndices").Count == 0 && Number(record,"m_GpuProgramType") == (stage == 1 ? 15 : 17)
                && Number(record,"m_ShaderRequirements") == 227 && Number(record,"m_ShaderHardwareTier") == 3
                && new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" }.All(k => Items(record,k).Count == 0),
                "Unqualified original Props selector/target/loose-resource family");
            var channels = Field(record,"m_Channels");
            Require(Number(channels,"m_SourceMap") == (stage == 1 ? 49 : 0) && Items(channels,"m_Channels")
                .Select(c => Number(c,"source")+":"+Number(c,"target")).SequenceEqual(stage == 1 ? new[] { "0:0", "4:5", "5:6" } : new string[0]),
                "Unqualified original Props source channel contract");
            return (stereo?1:0)|(probe?2:0)|(shadow?4:0)|(vertex?8:0);
        }

        private static ProgramRetargetingPlan RequireRecord(AssetTypeValueField record, int stage, bool stereo, Func<long,string> name)
        {
            string[] names = stage == 0 ? new[] { "$Globals", "UnityPerCamera", BufferName }
                : stereo ? new[] { "UnityPerDraw", "UnityStereoGlobals", "UnityStereoEyeIndex" } : new[] { "UnityPerDraw", "UnityPerFrame" };
            int[] sizes = stage == 0 ? new[] { 80, stereo?128:144, 176 } : stereo ? new[] { 176,1088,16 } : new[] { 176,368 };
            var groups = Items(record,"m_ConstantBuffers"); var bindings = Items(record,"m_ConstantBufferBindings");
            Require(groups.Select(g => name(Number(g,"m_NameIndex"))).SequenceEqual(names) && bindings.Count == names.Length,
                "Unqualified original Props complete source buffer order/bindings");
            var slots = new List<ConstantBufferSlot>();
            for (int i=0;i<names.Length;i++)
            {
                var group = groups[i]; var vectors = Items(group,"m_VectorParams"); var matrices = Items(group,"m_MatrixParams");
                var bound = bindings.Where(b => Number(b,"m_NameIndex") == Number(group,"m_NameIndex")).ToArray();
                Require(Number(group,"m_Size") == sizes[i] && Items(group,"m_StructParams").Count == 0 && bound.Length == 1 && Number(bound[0],"m_Index") == i,
                    "Unqualified original Props complete source group/slot: " + names[i]);
                FieldContract[] fields = stage == 0 ? i == 0 ? new[] { new FieldContract("_Texture1_ST",32,4),new FieldContract("_Texture_ST",48,4),new FieldContract("_FadeMask_ST",64,4) }
                    : i == 1 ? new[] { new FieldContract("_Time",0,4) } : PropsFields
                    : i == 0 ? new[] { new FieldContract("unity_ObjectToWorld",0,4) }
                    : i == 1 ? new[] { new FieldContract(stereo?"unity_StereoMatrixVP":"unity_MatrixVP",stereo?384:272,4) }
                    : new[] { new FieldContract("unity_StereoEyeIndex",0) };
                bool matrix = stage == 1 && i < 2;
                var actual = matrix ? matrices : vectors;
                Require((matrix?vectors:matrices).Count == 0 && actual.Select(f => name(Number(f,"m_NameIndex"))).SequenceEqual(fields.Select(f => f.Name)),
                    "Unqualified original Props complete source field ownership: " + names[i]);
                foreach (var field in fields)
                {
                    var f = actual.Single(v => name(Number(v,"m_NameIndex")) == field.Name);
                    Require(Number(f,"m_Index") == field.Offset && Number(f,"m_Type") == (stage == 1 && i == 2 ? 1 : 0)
                        && Number(f,"m_ArraySize") == (stage == 1 && i == 1 && stereo ? 2 : 0)
                        && Number(f,matrix?"m_RowCount":"m_Dim") == field.Width,"Unqualified original Props source field tuple: " + field.Name);
                }
                var masks = new int[sizes[i]/16];
                if (stage == 0)
                {
                    if (i == 0) masks[2]=masks[3]=masks[4]=15;
                    else if (i == 1) masks[0]=2;
                    else masks=new LegacyOriginalPropsValueProfile().PropsReadableMasks;
                }
                else if (i == 0) for (int row=0;row<4;row++) masks[row]=15;
                else if (i == 1) for (int row=stereo?24:17;row<(stereo?32:21);row++) masks[row]=15;
                else masks[0]=1;
                slots.Add(new ConstantBufferSlot(i,sizes[i]/16,masks));
            }
            var textures = Items(record,"m_TextureParams");
            Require(textures.Count == (stage == 0?4:0),"Unqualified original Props source resource count");
            for (int i=0;i<textures.Count;i++)
                Require(name(Number(textures[i],"m_NameIndex")) == Textures[i] && Number(textures[i],"m_Index") == i
                    && Number(textures[i],"m_SamplerIndex") == i && Number(textures[i],"m_Dim") == 2 && !Field(textures[i],"m_MultiSampled").AsBool,
                    "Unqualified original Props ordinary texture/sampler tuple");
            return new ProgramRetargetingPlan(stage,slots,textures.Select((t,i) => new TextureSlot(i,3)),Enumerable.Range(0,textures.Count),
                stage == 1 && stereo ? new[] { new BufferScalarLocation(2,0,0) } : new BufferScalarLocation[0],
                stage == 1 && stereo ? (int?)1 : null,stage == 1 && stereo ? new[] { new StereoRowMapping(24,8,32) } : new StereoRowMapping[0],false,stereo);
        }

        internal void ValidateProgram(byte[] originalDxbc, int propsSlot)
        {
            validated=false;
            RequireValid(originalDxbc != null,"Missing original Props source program");
            var validation=D3D11ProgramValidator.Validate(originalDxbc);
            RequireProgram(validation.RejectionKind,"Original Props source program: " + string.Join("; ",validation.Diagnostics));
            Require(propsSlot == 2,"Original Props requires its measured cb2 binding");
            var sections=D.ParseContainer(originalDxbc); var shader=D.DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            int[] opcodes={89,89,89,90,90,90,90,88,88,88,88,98,98,101,104,56,50,0,50,0,26,50,50,50,26,50,50,0,50,0,0,50,50,50,56,50,0,50,50,0,50,56,50,50,69,50,50,50,50,69,50,50,0,69,56,50,50,69,50,56,62};
            Require(shader.Version == 0x40u && shader.Instructions.Select(i => i.Opcode).SequenceEqual(opcodes),"Unqualified original Props complete fragment sequence");
            var declarations=shader.Instructions.Where(i => i.Opcode == D.DclCb).ToArray();
            Require(declarations.Length == 3 && Enumerable.Range(0,3).All(i => declarations[i].Words.SequenceEqual(new[] {0x4000059u,0x208e46u,(uint)i,new uint[]{5,1,11}[i]})),
                "Original Props requires its complete unchanged static source groups");
            var reads=new[] { new int[5],new int[1],new int[11] }; int externalReads=0;
            foreach (var instruction in shader.Instructions.Where(i => !D.IsDeclaration(i.Opcode)))
            foreach (var operand in instruction.Operands.SelectMany(o => o.Walk()).Where(o => o.Kind == D.Cb))
            {
                Require(operand.Indices.Length == 2 && operand.Indices.All(i => i.Relative == null),"Original Props requires static original source reads");
                int slot=checked((int)operand.Indices[0].Immediate),row=checked((int)operand.Indices[1].Immediate);
                Require(slot>=0 && slot<reads.Length && row>=0 && row<reads[slot].Length,"Original Props read leaves its complete group");
                int mask=ReadMask(instruction,operand); reads[slot][row]|=mask;
                if (slot != 2 || row != 2 || (mask&2)==0) continue;
                Require(instruction.Words.SequenceEqual(new[] {0xd000032u,0x1000c2u,1u,0x208556u,2u,2u,0x4002u,0u,0u,0x3eaaaaabu,0x3eaaaaabu,0x101406u,1u}),
                    "Original Props external word requires its exact unchanged UV MAD");
                externalReads++;
            }
            Require(externalReads == 1 && reads[0].SequenceEqual(new[] {0,0,15,15,15}) && reads[1].SequenceEqual(new[] {2})
                && reads[2].SequenceEqual(PropsReadableMasks),"Original Props complete source component-read closure differs");
            validated=true;
        }

        private static void ValidateVertex(byte[] originalDxbc, bool stereo)
        {
            RequireValid(originalDxbc != null,"Missing original Props vertex program");
            var validation=D3D11ProgramValidator.Validate(originalDxbc);
            RequireProgram(validation.RejectionKind,"Original Props vertex program: " + string.Join("; ",validation.Diagnostics));
            var shader=D.DecodeShader(DxbcProgramModel.ShaderSection(D.ParseContainer(originalDxbc)).Data);
            int[] opcodes=stereo ? new[] {89,89,89,95,95,95,103,101,101,104,56,50,50,0,41,56,50,50,50,54,54,62}
                : new[] {89,89,95,95,95,103,101,101,104,56,50,50,0,56,50,50,50,54,54,62};
            Require(shader.Version == 0x10040u && shader.Instructions.Select(i => i.Opcode).SequenceEqual(opcodes),
                "Unqualified original Props complete vertex sequence");
        }

        private static int ReadMask(D.Instruction instruction,D.Operand operand)
        {
            if (operand.Selection == 2) return 1 << operand.Components;
            Require(operand.Selection == 1,"Original Props requires its declared source swizzles");
            int active=instruction.Operands[0].Components,result=0;
            for (int lane=0;lane<4;lane++) if ((active&(1<<lane))!=0) result|=1<<(operand.Components>>(lane*2)&3);
            return result;
        }
    }
}
