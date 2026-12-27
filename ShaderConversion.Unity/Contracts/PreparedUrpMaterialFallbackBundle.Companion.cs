using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.BundleIdentity;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using static ShaderConversion.Unity.UrpMaterialFallbackMetadata;

namespace ShaderConversion.Unity
{
    public sealed partial class PreparedUrpMaterialFallbackBundle
    {
        private sealed class PackFile
        { internal int Index; internal string Name; internal AssetsFileInstance Assets; }
        private static void BuildCompanion(byte[] stock, byte[] premultipliedPack, UrpMaterialFallbackState[] states, CancellationToken cancellationToken,
            out byte[] output, out List<PreparedUrpMaterialFallbackShader> shaders, out IReadOnlyList<ConvertedObjectAddress> addresses, out IReadOnlyDictionary<string, string> memberLineage, string animatedTint = null)
        {
            var members = OriginalContentArchive.Read(stock, 256 * 1024 * 1024, 4096);
            var manager = new AssetsManager(); shaders = new List<PreparedUrpMaterialFallbackShader>();
            var expected = new Dictionary<(string, long), byte[]>(); var classes = new Dictionary<(string, long), int>();
            try
            {
                var files = members.Select((member, index) => (member, index)).Where(row => (row.member.Flags & 4) != 0)
                    .Select(row => new PackFile { Index = row.index, Name = row.member.Name, Assets = manager.LoadAssetsFile(
                        new MemoryStream(row.member.Bytes, false), row.member.Name, false) }).ToArray();
                foreach (var file in files)
                foreach (var info in file.Assets.file.AssetInfos)
                { expected.Add((file.Name, info.PathId), ObjectBytes(file.Assets, info)); classes.Add((file.Name, info.PathId), info.GetTypeId(file.Assets.file)); }
                var containers = files.SelectMany(file => file.Assets.file.AssetInfos.Where(info => info.GetTypeId(file.Assets.file) == 142)
                    .Select(info => (file, info))).ToArray();
                Require(containers.Length == 1, "Verified fallback pack requires one exact AssetBundle metadata owner.");
                var owner = containers[0].file; var bundleTree = manager.GetBaseField(owner.Assets, containers[0].info);
                AssetTypeValueField premultipliedProgram = null;
                long premultipliedId = 0;
                var inventories = new Dictionary<long, FallbackShaderBindingInventory>();
                foreach (var state in states)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var descriptor = StockUrpNamedFallbackApproximation.ForKind(state.UsesOpaqueProgram
                        ? StockUrpNamedFallbackKind.SimpleLitOpaque : StockUrpNamedFallbackKind.UnlitTransparent);
                    string address = state.AlphaTest ? "fallback/base-color-cutout"
                        : state.ParticleColor ? "fallback/particle-color" : descriptor.AssetAddress;
                    var pairs = Items(Field(bundleTree, "m_Container")).Where(pair => Text(pair, "first") == address).ToArray();
                    Require(pairs.Length == 1, "Verified fallback Shader address is absent or ambiguous.");
                    var pointer = Field(Field(pairs[0], "second"), "asset");
                    Require(Integer(pointer, "m_FileID") == 0, "Verified fallback pack Shader is not local to its metadata owner.");
                    long sourceId = Field(pointer, "m_PathID").AsLong;
                    Require(classes.TryGetValue((owner.Name, sourceId), out var kind) && kind == 48, "Verified fallback address does not identify Shader class48.");
                    var info = owner.Assets.file.AssetInfos.Single(value => value.PathId == sourceId);
                    var original = manager.GetBaseField(owner.Assets, info); Roundtrip(owner.Assets, info, original);
                    Require(ShaderSerializationSchema.TryRead(original, out _), "Verified fallback Shader schema is unsupported.");
                    if (state.Surface == UrpMaterialFallbackSurface.PremultipliedAlpha)
                    {
                        if (premultipliedProgram == null)
                        {
                            premultipliedProgram = ReadPremultipliedProgram(premultipliedPack, owner.Assets, info, cancellationToken, out var importedPayload);
                            premultipliedId = long.MinValue;
                            while (expected.ContainsKey((owner.Name, premultipliedId))) premultipliedId = checked(premultipliedId + 1);
                            members[owner.Index].Bytes = OriginalSharedSerializedProjection.AppendVerifiedShader(members[owner.Index].Bytes,
                                sourceId, premultipliedId, importedPayload, OriginalContentLoadPlan.SnapshotLimits(null));
                            expected.Add((owner.Name, premultipliedId), importedPayload); classes.Add((owner.Name, premultipliedId), 48);
                        }
                        sourceId = premultipliedId;
                        original = premultipliedProgram;
                    }
                    if (!inventories.TryGetValue(sourceId, out var inventory))
                        inventories.Add(sourceId, inventory = FallbackShaderBindingInventory.Read(original, owner.Assets.file.Metadata.UnityVersion, owner.Assets.file.Header.Endianness));
                    var projected = original.Clone(); ProjectState(original, projected, state, owner.Assets.file.Header.Endianness);
                    if (animatedTint != null && animatedTint != "_Color")
                    {
                        // Use the existing program slot. The animation must still address its original property.
                        var form = Field(projected, "m_ParsedForm");
                        var pass = Items(Field(Items(Field(form, "m_SubShaders")).Single(), "m_Passes")).Single();
                        var names = Items(Field(pass, "m_NameIndices"));
                        Require(!names.Any(pair => Text(pair, "first") == animatedTint), "Animated color collides with a stock input.");
                        var tint = Properties(projected)["_Color"];
                        Field(tint, "m_Name").AsString = animatedTint;
                        Field(names.Single(pair => Text(pair, "first") == "_Color"), "first").AsString = animatedTint;
                        inventory = FallbackShaderBindingInventory.Read(projected, owner.Assets.file.Metadata.UnityVersion, owner.Assets.file.Header.Endianness);
                        Require(inventory.Complete && inventory.PropertyBlockNames.Contains(animatedTint), "Projected animated color is not bound: " + inventory.Failure);
                    }
                    var payload = projected.WriteToByteArray(owner.Assets.file.Header.Endianness);
                    long id = long.MinValue;
                    while (expected.ContainsKey((owner.Name, id))) id = checked(id + 1);
                    members[owner.Index].Bytes = OriginalSharedSerializedProjection.AppendVerifiedShader(members[owner.Index].Bytes,
                        sourceId, id, payload, OriginalContentLoadPlan.SnapshotLimits(null));
                    expected.Add((owner.Name, id), payload); classes.Add((owner.Name, id), 48);
                    shaders.Add(new PreparedUrpMaterialFallbackShader(state, owner.Name, sourceId, id, Hash(payload), bindings: inventory.ForDerivative(Hash(payload))));
                }
                output = OriginalPreviewArchiveWriter.Write(stock, members, 512 * 1024 * 1024, 256 * 1024 * 1024, 4096);
                manager.UnloadAll();
                var reopenedMembers = OriginalContentArchive.Read(output, 256 * 1024 * 1024, 4096);
                if (reopenedMembers.Count != members.Count || reopenedMembers.Where((member, index) => member.Name != members[index].Name
                    || member.Flags != members[index].Flags || !member.Bytes.SequenceEqual(members[index].Bytes)).Any())
                    throw new InvalidDataException("Fallback companion changed archive member identity or bytes while packing.");
                var actual = new HashSet<(string, long)>();
                foreach (var member in reopenedMembers.Where(value => (value.Flags & 4) != 0))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var assets = manager.LoadAssetsFile(new MemoryStream(member.Bytes, false), member.Name, false);
                    foreach (var info in assets.file.AssetInfos)
                    {
                        var key = (member.Name, info.PathId);
                        if (!actual.Add(key) || !expected.TryGetValue(key, out var payload) || classes[key] != info.GetTypeId(assets.file)
                            || !ObjectBytes(assets, info).SequenceEqual(payload))
                            throw new InvalidDataException("Fallback companion changed an original/derived object identity, class or payload.");
                    }
                }
                if (actual.Count != expected.Count) throw new InvalidDataException("Fallback companion lost an original/derived object.");
            }
            finally { manager.UnloadAll(); }
            output = ReidentifyCompanion(output, cancellationToken, out memberLineage);
            var mappedMembers = memberLineage;
            shaders = shaders.Select(shader => new PreparedUrpMaterialFallbackShader(shader.State, mappedMembers[shader.SerializedFile],
                shader.StockShaderPathId, shader.ShaderPathId, shader.SerializedPayloadSha256, shader.SerializedFile, shader.Bindings)).ToList();
            var catalog = ConvertedObjectAddressCatalog.Create(output, shaders.Select(shader => new ConvertedObjectAddressIdentity(
                shader.SerializedFile, shader.ShaderPathId, ConvertedAddressObjectClass.Shader)).ToArray(), cancellationToken: cancellationToken);
            output = catalog.CopyBytes(); addresses = catalog.Entries;
        }
        private static void ProjectState(AssetTypeValueField original, AssetTypeValueField projected, UrpMaterialFallbackState state, bool bigEndian)
        {
            foreach (var tree in new[] { original, projected })
            {
                var properties = Properties(tree);
                Require(properties.TryGetValue("_Color", out var tint) && Integer(tint, "m_Type") == 0
                    && properties.TryGetValue("_MainTex", out var texture) && Integer(texture, "m_Type") == 4
                    && Integer(Field(texture, "m_DefTexture"), "m_TexDim") == 2
                    && Text(Field(texture, "m_DefTexture"), "m_DefaultName") == "white",
                    "Verified fallback lacks its exact typed base-color/base-texture contract.");
            }
            var originalSubs = Items(Field(Field(original, "m_ParsedForm"), "m_SubShaders"));
            var projectedSubs = Items(Field(Field(projected, "m_ParsedForm"), "m_SubShaders"));
            Require(originalSubs.Count == 1 && projectedSubs.Count == 1, "Verified fallback has another subshader topology.");
            var originals = Items(Field(originalSubs[0], "m_Passes")); var passes = Items(Field(projectedSubs[0], "m_Passes"));
            string colorRole = state.UsesOpaqueProgram ? "UniversalForward" : "SRPDefaultUnlit";
            var expected = state.UsesOpaqueProgram
                ? new[] { "UniversalForward", "ShadowCaster", "DepthOnly" } : new[] { "SRPDefaultUnlit" };
            Require(passes.Count == expected.Length && passes.Select(LightMode).SequenceEqual(expected, StringComparer.OrdinalIgnoreCase)
                && passes.All(pass => Integer(pass, "m_Type") == 0), "Verified fallback pass scheduling differs from its compiled contract.");
            for (int index = 0; index < passes.Count; index++)
            {
                var target = Field(passes[index], "m_State"); var source = Field(originals[index], "m_State");
                Change(Field(target, "culling"), Field(source, "culling"), state.Cull);
                if (!LightMode(passes[index]).Equals(colorRole, StringComparison.OrdinalIgnoreCase)) continue;
                Change(Field(target, "zWrite"), Field(source, "zWrite"), state.DepthWrite);
                Change(Field(target, "zTest"), Field(source, "zTest"), state.DepthTest);
                Change(Field(Field(target, "stencilOp"), "comp"), Field(Field(source, "stencilOp"), "comp"), state.StencilTest);
                var blend = Field(target, "rtBlend0"); var oldBlend = Field(source, "rtBlend0");
                SetBlend("srcBlend", state.SourceBlend); SetBlend("destBlend", state.DestinationBlend);
                SetBlend("srcBlendAlpha", state.AlphaSourceBlend); SetBlend("destBlendAlpha", state.AlphaDestinationBlend);
                SetBlend("blendOp", 0); SetBlend("blendOpAlpha", 0); SetBlend("colMask", state.ColorMask);
                void SetBlend(string name, int value) => Change(Field(blend, name), Field(oldBlend, name), value);
            }
            // Recreate the original from the derived tree by restoring only the declared state leaves.
            // Equal full serialized trees prove all program storage, properties, keywords, tags and PPtrs unchanged.
            var replay = projected.Clone();
            var replayPasses = Items(Field(Items(Field(Field(replay, "m_ParsedForm"), "m_SubShaders"))[0], "m_Passes"));
            for (int index = 0; index < passes.Count; index++)
            {
                var source = Field(originals[index], "m_State"); var target = Field(replayPasses[index], "m_State");
                Restore(Field(target, "culling"), Field(source, "culling"));
                if (!LightMode(passes[index]).Equals(colorRole, StringComparison.OrdinalIgnoreCase)) continue;
                Restore(Field(target, "zWrite"), Field(source, "zWrite")); Restore(Field(target, "zTest"), Field(source, "zTest"));
                Restore(Field(Field(target, "stencilOp"), "comp"), Field(Field(source, "stencilOp"), "comp"));
                foreach (string name in new[] { "srcBlend", "destBlend", "srcBlendAlpha", "destBlendAlpha", "blendOp", "blendOpAlpha", "colMask" })
                    Restore(Field(Field(target, "rtBlend0"), name), Field(Field(source, "rtBlend0"), name));
            }
            if (!replay.WriteToByteArray(bigEndian).SequenceEqual(original.WriteToByteArray(bigEndian)))
                throw new InvalidDataException("Fallback derivative changed beyond its declared literal render-state leaves.");
        }
        private static void Change(AssetTypeValueField target, AssetTypeValueField source, int value)
        {
            string name = Text(source, "name");
            Require(name == "<noninit>" || name.Length == 0, "Verified stock state unexpectedly depends on a Material property.");
            Field(target, "val").AsFloat = value;
        }
        private static void Restore(AssetTypeValueField target, AssetTypeValueField source) => Field(target, "val").AsFloat = Field(source, "val").AsFloat;
    }
}
