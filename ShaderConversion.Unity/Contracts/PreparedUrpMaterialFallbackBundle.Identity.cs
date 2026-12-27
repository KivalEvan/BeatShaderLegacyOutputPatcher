using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.OriginalDependencies;
using ShaderConversion.Unity.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    public sealed partial class PreparedUrpMaterialFallbackBundle
    {
        private static byte[] ReidentifyCompanion(byte[] input, CancellationToken token, out IReadOnlyDictionary<string, string> lineage)
        {
            // State-set identity is independent of any authored source/Material. The full input digest is retained
            // by the final companion SHA; private native serialized names use the standard CAB-128 spelling.
            string seed = Hash(input);
            var members = OriginalContentArchive.Read(input, 256 * 1024 * 1024, 4096);
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            var requestMembers = new List<OriginalPackageMember>();
            var manager = new AssetsManager();
            string version = null;
            try
            {
                for (int index = 0; index < members.Count; index++)
                {
                    token.ThrowIfCancellationRequested(); var member = members[index];
                    bool serialized = (member.Flags & 4) != 0;
                    if (serialized)
                    {
                        var file = manager.LoadAssetsFile(new MemoryStream(member.Bytes, false), member.Name, false).file;
                        if (file.Metadata.Externals.Count != 0)
                            throw new NotSupportedException("Fallback identity projection requires a closed local stock pack; external rebasing is not supplied.");
                        if (version == null) version = file.Metadata.UnityVersion;
                        else if (version != file.Metadata.UnityVersion) throw new NotSupportedException("Fallback identity pack has mixed serialized engine versions.");
                    }
                    string digest = Hash(Encoding.UTF8.GetBytes("ShaderConversion.URP.BaseColor.State.v1\0" + seed + "\0" + member.Name));
                    string outputName = (serialized ? "CAB-" : "resource-") + digest.Substring(0, 32);
                    map.Add(member.Name, outputName);
                    requestMembers.Add(new OriginalPackageMember("member-" + index, member.Name, outputName,
                        OriginalArchiveRole.Consumer, serialized ? OriginalMemberKind.Serialized : OriginalMemberKind.Opaque,
                        member.Flags, member.Bytes, new OriginalMemberProvenance("Verified stock URP state companion " + seed, Hash(member.Bytes))));
                }
            }
            finally { manager.UnloadAll(); }
            if (version == null || map.Values.Distinct(StringComparer.Ordinal).Count() != map.Count)
                throw new InvalidDataException("Fallback private member-identity mapping is empty or colliding.");
            // The established format-22 package projector checks every local PPtr and rejects any unbound
            // stream/external demand. With zero explicit bindings it must retain every member byte exactly.
            var package = OriginalDependencyPackageBuilder.Build(new OriginalDependencyPackageRequest(requestMembers,
                Array.Empty<OriginalExternalBinding>(), Array.Empty<OriginalStreamBinding>(),
                new OriginalArchiveConvention(8, "5.x.x", version, 67, "urp-fallback-shared", "content"),
                new OriginalArchiveConvention(8, "5.x.x", version, 67, "urp-fallback-private", "content")), cancellationToken: token);
            if (package.StorageEdits.Count != 0 || package.Externals.Count != 0 || package.Streams.Count != 0)
                throw new InvalidDataException("Fallback identity-only package unexpectedly edited storage or resource bindings.");
            var reopened = OriginalContentArchive.Read(package.ConsumerArchiveBytes, 256 * 1024 * 1024, 4096);
            if (reopened.Count != members.Count || reopened.Where((member, index) => member.Name != map[members[index].Name]
                || member.Flags != members[index].Flags || !member.Bytes.SequenceEqual(members[index].Bytes)).Any())
                throw new InvalidDataException("Fallback native identity projection changed a member payload, flags or ordering.");
            lineage = new ReadOnlyDictionary<string, string>(map);
            return package.ConsumerArchiveBytes;
        }
    }
}
