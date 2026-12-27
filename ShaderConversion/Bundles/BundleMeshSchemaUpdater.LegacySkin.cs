using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;

namespace ShaderConversion
{
    public static partial class BundleMeshSchemaUpdater
    {
        private static bool IsLegacyCompletionField(string path)
        {
            string root = path.Split('/').ElementAtOrDefault(2);
            return root == "m_BonesAABB" || root == "m_VariableBoneCountWeights" || root == "m_CookingOptions"
                || root == "m_MeshMetrics[0]" || root == "m_MeshMetrics[1]" || root == "m_StreamData" || root == "m_MeshLodInfo";
        }
        private static bool QualifyLegacySkinSchema(TypeTreeType source, TypeTreeType native)
        {
            if (source.IsStrippedType || source.ScriptTypeIndex != ushort.MaxValue || source.TypeDependencies?.Length > 0
                || source.IsRefType || source.TypeBlob.Nodes.Any(n => n.RefTypeHash != 0)) return false;
            var old = Nodes(source); var expected = Nodes(native);
            expected.RemoveAll(n => IsLegacyCompletionField(n.Path));
            foreach (var node in expected)
            {
                if (node.Path == "/Base") node.Version = 8;
                if (node.Path == "/Base/m_VertexData") node.Version = 2;
                if (node.Path == "/Base/m_Name" || node.Path.StartsWith("/Base/m_Name/", StringComparison.Ordinal)) node.Meta &= ~0x80000u;
            }
            var skin = new List<Node>();
            void Add(string suffix, string type, int size, byte level, uint meta = 1, TypeTreeNodeFlags flags = 0)
                => skin.Add(new Node { Path = "/Base/m_Skin" + suffix, Type = type, Bytes = size, Level = level, Version = 1, Meta = meta, Flags = flags });
            Add("", "vector", -1, 1, 32769); Add("/Array", "Array", -1, 2, 16385, (TypeTreeNodeFlags)1);
            Add("/Array/size", "int", 4, 3); Add("/Array/data", "BoneWeights4", 32, 3);
            for (int i = 0; i < 4; i++) Add("/Array/data/weight[" + i + "]", "float", 4, 4);
            for (int i = 0; i < 4; i++) Add("/Array/data/boneIndex[" + i + "]", "int", 4, 4);
            expected.InsertRange(expected.FindIndex(n => n.Path == "/Base/m_VertexData"), skin);
            return old.Count == expected.Count && old.Zip(expected, (a, b) => a.Same(b)).All(equal => equal);
        }
        private static TypeTreeType CompleteLegacySkinSchema(TypeTreeType source, AssetsFile file)
        {
            var result = new TypeTreeType();
            using (var reader = new AssetsFileReader(new MemoryStream(WriteType(source, file), false)))
                result.Read(reader, file.Header.Version, true, false);
            var native = Unity6MeshSchema.Read();
            var sourceNodes = result.TypeBlob.Nodes;
            var sourceNames = Nodes(result); var nativeNames = Nodes(native);
            int stringBase = result.TypeBlob.StringBufferBytes.Length;
            var output = new List<TypeTreeNode> { sourceNodes[0] };
            void AddSource(string name)
            {
                int first = sourceNames.FindIndex(n => n.Path == "/Base/" + name);
                Require(first > 0, "Legacy completion source field is absent.");
                int end = first + 1; while (end < sourceNodes.Count && sourceNodes[end].Level > 1) end++;
                output.AddRange(sourceNodes.GetRange(first, end - first));
            }
            for (int i = 1; i < nativeNames.Count; i++)
            {
                if (nativeNames[i].Level != 1) continue;
                string name = nativeNames[i].Path.Substring("/Base/".Length);
                if (name == "m_VertexData") AddSource("m_Skin");
                if (!IsLegacyCompletionField(nativeNames[i].Path)) { AddSource(name); continue; }
                int end = i + 1; while (end < nativeNames.Count && nativeNames[end].Level > 1) end++;
                for (int j = i; j < end; j++)
                {
                    var n = native.TypeBlob.Nodes[j];
                    output.Add(new TypeTreeNode { Version = n.Version, Level = n.Level, TypeFlags = n.TypeFlags,
                        TypeStrOffset = (n.TypeStrOffset & 0x80000000u) != 0 ? n.TypeStrOffset : checked(n.TypeStrOffset + (uint)stringBase),
                        NameStrOffset = (n.NameStrOffset & 0x80000000u) != 0 ? n.NameStrOffset : checked(n.NameStrOffset + (uint)stringBase),
                        ByteSize = n.ByteSize, MetaFlags = n.MetaFlags, RefTypeHash = n.RefTypeHash });
                }
            }
            for (int i = 0; i < output.Count; i++) output[i].Index = (uint)i;
            result.TypeBlob.Nodes = output;
            result.TypeBlob.StringBufferBytes = result.TypeBlob.StringBufferBytes.Concat(native.TypeBlob.StringBufferBytes).ToArray();
            return result;
        }
        private static byte[] CompleteLegacySkinData(MeshData input, TypeTreeType source, TypeTreeType target, long maximumGrowth,
            CancellationToken token, out int submeshes, out long shapeVertices)
        {
            var before = InspectData(input, source, token, out submeshes, out shapeVertices);
            int addedBytes = checked(52 + submeshes * 12);
            Require(addedBytes <= maximumGrowth, "Legacy Mesh defaults exceed the remaining expanded-byte budget.");
            var output = new byte[checked(input.Length + addedBytes)];
            using (var stream = new MemoryStream(output, true))
            using (var writer = new BinaryWriter(stream))
            {
                foreach (var field in Nodes(target).Where(n => n.Level == 1))
                {
                    string name = field.Path.Substring("/Base/".Length);
                    if (before.TryGetValue(name, out var span)) { input.WriteTo(writer, span.Start, span.Length); continue; }
                    switch (name)
                    {
                        case "m_BonesAABB": case "m_VariableBoneCountWeights": writer.Write(0); break;
                        case "m_CookingOptions": writer.Write(30); break;
                        case "m_MeshMetrics[0]": case "m_MeshMetrics[1]": writer.Write(1f); break;
                        case "m_StreamData": writer.Write(0UL); writer.Write(0u); writer.Write(0); break;
                        case "m_MeshLodInfo":
                            writer.Write(0f); writer.Write(0f); writer.Write(1); writer.Write(submeshes);
                            for (int i = 0; i < submeshes; i++) { writer.Write(1); writer.Write(0u); writer.Write(0u); }
                            break;
                        default: throw new InvalidDataException("Unproved legacy Mesh default: " + name);
                    }
                }
                Require(stream.Position == output.Length, "Legacy Mesh completion wrote an unexpected object size.");
            }
            var after = Inspect(output, target, token, out int finalSubmeshes, out long finalVertices);
            Require(finalSubmeshes == submeshes && finalVertices == shapeVertices, "Legacy Mesh completion changed geometry counts.");
            foreach (var field in before)
            {
                var old = field.Value; var current = after[field.Key];
                Require(input.Equal(old.Start, old.Length, output, current.Start, current.Length), "Legacy Mesh completion changed original field " + field.Key + ".");
            }
            return output;
        }
    }
}
