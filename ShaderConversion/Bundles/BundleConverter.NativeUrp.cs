using System;
using System.Collections.Generic;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        // Tag membership is per shader. Keep scanning the ordinary name tables so
        // native shaders still disqualify conflicting private bindings in mixed files.
        private sealed class NativeUrpShaders
        {
            private readonly Dictionary<long, string> tagged = new();
            private readonly HashSet<string> names = new(StringComparer.Ordinal);
            private Dictionary<long, string> leaves;
            private bool duplicateName;

            internal IEnumerable<long> Tagged => tagged.Keys;

            internal bool Observe(long id, AssetTypeValueField shader, AssetTypeValueField form,
                List<AssetTypeValueField> subs, bool player)
            {
                if (subs.Count == 0) return false;
                string name = Text(form, "m_Name");
                if (!names.Add(name)) duplicateName = true;
                int universal = 0;
                foreach (var sub in subs)
                {
                    bool declared = false;
                    foreach (var pair in Items(Field(sub, "m_Tags"), "tags"))
                    {
                        string key = Text(pair, "first");
                        if (!string.Equals(key, "RenderPipeline", StringComparison.OrdinalIgnoreCase)) continue;
                        if (declared || key != "RenderPipeline" || Text(pair, "second") != "UniversalPipeline") return false;
                        declared = true;
                    }
                    if (declared) ++universal;
                    var passes = Items(sub, "m_Passes");
                    if (passes.Count == 0) return false;
                    // GrabPass and UsePass need the normal ownership checks.
                    foreach (var pass in passes)
                        if (Number(pass, "m_Type") != 0) return false;
                }
                string fallback = Text(form, "m_FallbackName");
                if (universal == subs.Count)
                {
                    tagged.Add(id, fallback);
                    return true;
                }
                if (player && universal == 0 && name.Length != 0 && fallback.Length == 0 &&
                    Items(form, "m_Dependencies").Count == 0 && Items(shader, "m_Dependencies").Count == 0)
                    (leaves ??= new()).Add(id, name);
                return false;
            }

            // URP can include a pipeline-neutral error fallback. It must be a local,
            // named terminal dependency, never a material, public asset or other user.
            internal bool Covers(AssetsFile file, MemberSnapshot member, int count, CancellationToken token)
            {
                if (tagged.Count == 0) return false;
                if (tagged.Count == count) return true;
                if (leaves == null || duplicateName || leaves.Count + tagged.Count != count) return false;

                var proven = new HashSet<long>();
                var templates = new Dictionary<int, AssetTypeTemplateField>();
                foreach (var info in file.AssetInfos)
                {
                    token.ThrowIfCancellationRequested();
                    if (!templates.TryGetValue(info.TypeIdOrIndex, out var template))
                    {
                        template = new AssetTypeTemplateField();
                        template.FromTypeTree(file.Metadata.TypeTreeTypes[info.TypeIdOrIndex]);
                        if (!MayReference(template, false)) template = null;
                        templates.Add(info.TypeIdOrIndex, template);
                    }
                    if (template == null) continue;
                    var owner = member.Objects[info.PathId];
                    bool other = false;
                    try
                    {
                        BundleScriptStripper.Scan(template, owner.Payload, member.Endianness,
                            file.Metadata.Externals.Count, token, (external, id, offset, field, type) =>
                            {
                                if (external != 0 || !leaves.TryGetValue(id, out var name)) return;
                                if (owner.Type == (int)AssetClassID.AssetBundle && IsArrayEntry(field, "/m_PreloadTable/Array/")) return;
                                if (type == "Shader" && tagged.TryGetValue(info.PathId, out var fallback) &&
                                    IsArrayEntry(field, "/m_Dependencies/Array/"))
                                {
                                    // Ancestors may preload the same transitive dependency.
                                    if (fallback == name) proven.Add(id);
                                    return;
                                }
                                other = true;
                            }, optionalSchema: true);
                    }
                    catch (NotSupportedException) { return false; }
                    if (other) return false;
                }
                return proven.Count == leaves.Count;
            }
        }
    }
}
