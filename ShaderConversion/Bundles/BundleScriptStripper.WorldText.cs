using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using AssetsTools.NET;

namespace ShaderConversion
{
    public static partial class BundleScriptStripper
    {
        /// <summary>Text and layout from one removed world-space TextMeshPro component. No script or font object is retained.</summary>
        public sealed class WorldText
        {
            internal WorldText() { }
            /// <summary>Root GameObject path ID in the single serialized member.</summary>
            public long Root { get; internal set; }
            /// <summary>Sibling indices relative to Root, in source hierarchy order.</summary>
            public IReadOnlyList<int> Path { get; internal set; }
            /// <summary>Original GameObject name for checking the projected path.</summary>
            public string Owner { get; internal set; }
            /// <summary>Plain text without markup.</summary>
            public string Text { get; internal set; }
            /// <summary>Optional TMP typography and color markup. Null for plain labels. Never selects a font, sprite or material.</summary>
            public string FormattedText { get; internal set; }
            /// <summary>Point size.</summary>
            public float Size { get; internal set; }
            /// <summary>Normal or bold style.</summary>
            public int Style { get; internal set; }
            /// <summary>Combined TMP alignment bits.</summary>
            public int Alignment { get; internal set; }
            /// <summary>Left, top, right and bottom margins.</summary>
            public (float, float, float, float) Margin { get; internal set; }
            /// <summary>Authored RGBA tint.</summary>
            public (float, float, float, float) Color { get; internal set; }
        }

        /// <summary>Also collect fixed-size world text before removing scripts. Bind only to the returned private projection.
        /// Custom fonts and script-driven changes are not reconstructed.</summary>
        public static Result StripForShaderProjection(byte[] bundleBytes, long maximumExpandedBytes, CancellationToken token,
            out IReadOnlyList<WorldText> worldText)
        {
            CheckInput(bundleBytes, maximumExpandedBytes);
            token.ThrowIfCancellationRequested();
            var rows = new List<WorldText>();
            var result = StripSnapshotCore((byte[])bundleBytes.Clone(), maximumExpandedBytes, token, null, true, rows);
            worldText = rows.AsReadOnly();
            return result;
        }

        // TMP decodes Unicode escapes before parsing tags. Only accept literal, bounded
        // presentation tags so the host never resolves additional resources from a label.
        private static readonly Regex TypographyTag = new Regex(
            @"\G<(?:/?[biu]|/(?:font-weight|color|size)|font-weight=(?:[1-9]00|""[1-9]00"")"
                + @"|size=(?:[1-9][0-9]?|[1-4][0-9]{2}|50[0-9]|51[0-2])"
                + @"|color=(?:#[0-9a-fA-F]{6}(?:[0-9a-fA-F]{2})?|black|blue|green|orange|purple|red|white|yellow))>",
            RegexOptions.CultureInvariant);

        private static bool TryReadTypography(string text, out string plain)
        {
            plain = null;
            if (text.IndexOf('\\') >= 0 || text.IndexOf('\0') >= 0) return false;
            var result = new StringBuilder(text.Length);
            int start = 0, count = 0, open;
            while ((open = text.IndexOf('<', start)) >= 0)
            {
                if (++count > 32) return false;
                var match = TypographyTag.Match(text, open);
                if (!match.Success) return false;
                result.Append(text, start, open - start);
                start = open + match.Length;
            }
            plain = result.Append(text, start, text.Length - start).ToString();
            return !string.IsNullOrWhiteSpace(plain);
        }

        private static void CollectWorldText(AssetsFile file, List<WorldText> rows, CancellationToken token)
        {
            var types = new HashSet<long>();
            var templates = new Dictionary<int, AssetTypeTemplateField>();
            AssetTypeValueField Read(AssetFileInfo info)
            {
                if (!templates.TryGetValue(info.TypeIdOrIndex, out var template))
                {
                    template = new AssetTypeTemplateField();
                    template.FromTypeTree(file.Metadata.TypeTreeTypes[info.TypeIdOrIndex]);
                    templates.Add(info.TypeIdOrIndex, template);
                }
                return template.MakeValue(file.Reader, file.Header.DataOffset + info.ByteOffset);
            }
            static long Local(AssetTypeValueField pointer) =>
                pointer["m_FileID"].AsInt == 0 ? pointer["m_PathID"].AsLong : 0;
            static bool Finite(AssetTypeValueField field) => !field.IsDummy
                && field.TemplateField.ValueType == AssetValueType.Float
                && !float.IsNaN(field.AsFloat) && !float.IsInfinity(field.AsFloat);
            foreach (var info in file.Metadata.AssetInfos)
            {
                token.ThrowIfCancellationRequested();
                if (info.GetTypeId(file) != MonoScriptClassId) continue;
                var script = Read(info);
                if (script["m_ClassName"].AsString == "TextMeshPro" && script["m_Namespace"].AsString == "TMPro"
                    && script["m_AssemblyName"].AsString == "Unity.TextMeshPro.dll") types.Add(info.PathId);
            }
            if (types.Count == 0) return;

            // A child may have the same name as its siblings. Use the actual Transform order.
            var parents = new Dictionary<long, (long parent, int index)>();
            var owners = new Dictionary<long, long>();
            foreach (var info in file.Metadata.AssetInfos)
            {
                token.ThrowIfCancellationRequested();
                int kind = info.GetTypeId(file);
                if (kind != 4 && kind != RectTransformClassId) continue;
                var tr = Read(info);
                owners.Add(info.PathId, Local(tr["m_GameObject"]));
                var children = tr["m_Children"]["Array"].Children;
                for (int i = 0; i < children.Count; i++)
                {
                    long child = Local(children[i]);
                    if (child == 0 || parents.ContainsKey(child)) return;
                    parents.Add(child, (info.PathId, i));
                }
            }
            var path = new List<int>();
            int characters = 0;
            foreach (var info in file.Metadata.AssetInfos)
            {
                token.ThrowIfCancellationRequested();
                if (info.GetTypeId(file) != MonoBehaviourClassId) continue;
                var value = Read(info);
                if (!types.Contains(Local(value["m_Script"])) || value["m_Enabled"].AsInt == 0
                    || value["m_text"].IsDummy || value["m_HorizontalAlignment"].IsDummy || value["m_VerticalAlignment"].IsDummy
                    || value["m_fontStyle"].IsDummy || !Finite(value["m_fontSize"])
                    || value["m_isOrthographic"].IsDummy || value["m_isOrthographic"].AsBool
                    || value["m_enableAutoSizing"].IsDummy || value["m_enableAutoSizing"].AsBool) continue;
                string text = value["m_text"].AsString;
                int style = value["m_fontStyle"].AsInt, horizontal = value["m_HorizontalAlignment"].AsInt, vertical = value["m_VerticalAlignment"].AsInt;
                float size = value["m_fontSize"].AsFloat;
                if (string.IsNullOrWhiteSpace(text) || text.Length > 2048 || !(size > 0 && size <= 512)
                    || (style != 0 && style != 1) || (horizontal != 1 && horizontal != 2 && horizontal != 4)
                    || (vertical != 256 && vertical != 512 && vertical != 1024)) continue;
                string plain = text;
                if (text.IndexOf('<') >= 0 && (value["m_isRichText"].IsDummy || !value["m_isRichText"].AsBool
                    || !TryReadTypography(text, out plain))) continue;
                long id = Local(value["m_GameObject"]);
                var owner = file.GetAssetInfo(id);
                if (owner == null || owner.GetTypeId(file) != 1) continue;
                var go = Read(owner);
                var components = ComponentArray(go).Children;
                if (components.Count == 0 || !components.Exists(p => Local(p["component"]) == info.PathId)) continue;
                long tr = Local(components[0]["component"]);
                if (!owners.TryGetValue(tr, out long goId) || goId != id) continue;
                path.Clear();
                while (parents.TryGetValue(tr, out var step))
                {
                    if (path.Count >= 128) { rows.Clear(); return; }
                    path.Add(step.index);
                    tr = step.parent;
                }
                if (!owners.TryGetValue(tr, out long root) || root == 0) continue;
                path.Reverse();
                var margin = value["m_margin"];
                var color = value["m_fontColor"];
                if (margin.IsDummy || color.IsDummy
                    || !Finite(margin["x"]) || !Finite(margin["y"]) || !Finite(margin["z"]) || !Finite(margin["w"])
                    || !Finite(color["r"]) || !Finite(color["g"]) || !Finite(color["b"]) || !Finite(color["a"])) continue;
                characters += text.Length;
                if (characters > 32768 || rows.Count >= 512) { rows.Clear(); return; }
                rows.Add(new WorldText { Root = root, Path = Array.AsReadOnly(path.ToArray()), Owner = go["m_Name"].AsString,
                    Text = plain, FormattedText = plain == text ? null : text, Size = size, Style = style, Alignment = horizontal | vertical,
                    Margin = (margin["x"].AsFloat, margin["y"].AsFloat, margin["z"].AsFloat, margin["w"].AsFloat),
                    Color = (color["r"].AsFloat, color["g"].AsFloat, color["b"].AsFloat, color["a"].AsFloat) });
            }
        }
    }
}
