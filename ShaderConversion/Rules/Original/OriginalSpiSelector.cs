using System;
using System.Collections.Generic;
using System.Text;

namespace ShaderConversion
{
    // Each pass builds its own keys from decoded records, including during independent replay.
    // Keep the original keyword arrays in authored order for the metadata and byte checks.
    internal abstract class OriginalSpiSelector
    {
        internal UnityProgram Program;
        internal int Index, Stage, Tier;
        internal string[] Global, Local;
        internal string FamilyKey { get; private set; }
        internal string LinkKey { get; private set; }

        internal static void PrepareKeys(IReadOnlyList<OriginalSpiSelector> pass)
        {
            var global = new HashSet<string>(StringComparer.Ordinal);
            var local = new HashSet<string>(StringComparer.Ordinal);
            var pixelGlobal = new HashSet<string>(StringComparer.Ordinal);
            var pixelLocal = new HashSet<string>(StringComparer.Ordinal);
            int width = 0;
            // Include retained SPS records in the keyword intersection, even on routes
            // where they are ineligible as partners.
            for (int i = 0; i < pass.Count; i++)
            {
                var entry = pass[i];
                (entry.Stage == 1 ? global : pixelGlobal).UnionWith(entry.Global);
                (entry.Stage == 1 ? local : pixelLocal).UnionWith(entry.Local);
                width = Math.Max(width, Math.Max(entry.Global.Length, entry.Local.Length));
            }
            global.IntersectWith(pixelGlobal);
            local.IntersectWith(pixelLocal);

            var sorted = new string[width];
            var family = new StringBuilder();
            var link = new StringBuilder();
            for (int i = 0; i < pass.Count; i++)
            {
                var entry = pass[i];
                uint type = entry.Program.ProgramType;
                family.Clear().Append(entry.Stage).Append(':').Append(type).Append(':').Append(entry.Tier).Append(':');
                link.Clear().Append(type == 15 || type == 17 ? 0x40 : 0x50).Append(':').Append(entry.Tier).Append(':');
                Append(entry.Global, global, true);
                family.Append('|');
                link.Append('|');
                Append(entry.Local, local, false);
                entry.FamilyKey = family.ToString();
                entry.LinkKey = link.ToString();
            }

            void Append(string[] words, HashSet<string> shared, bool isGlobal)
            {
                Array.Copy(words, sorted, words.Length);
                Array.Sort(sorted, 0, words.Length, StringComparer.Ordinal);
                for (int i = 0; i < words.Length; i++)
                {
                    string word = sorted[i];
                    if (!isGlobal || word != "STEREO_INSTANCING_ON")
                        family.Append(word.Length).Append(':').Append(word);
                    if (shared.Contains(word))
                        link.Append(word.Length).Append(':').Append(word);
                }
            }
        }
    }
}
