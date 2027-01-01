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
        private static void WriteCameraPrograms(AssetTypeValueField shader, ShaderSerializationSchema schema,
            string version, ShaderProgramLayout layout, List<byte[]> programs)
        {
            layout.Write(programs);
            var reread = ShaderProgramLayout.Read(shader, schema.EntrySize, version, true).TargetPrograms;
            RequirePreserved(programs.Count == reread.Count, "Fullscreen program table length changed");
            for (int i = 0; i < programs.Count; ++i)
                RequirePreserved(programs[i].AsSpan().SequenceEqual(reread[i]), "Fullscreen program replay mismatch");
        }

        private sealed partial class SceneColorPlan
        {
            internal bool SceneCamera;
            private SortedSet<long> cameraCandidates;

            // Only a program's typed camera reads can qualify it. A material address, source
            // texture name or absence of a serialized renderer says nothing about later use.
            internal void BindSceneCamera(AssetsManager manager, AssetsFileInstance assets, MemberSnapshot member,
                StereoBlitResult result, Action<AssetFileInfo, AssetTypeValueField> commit, CancellationToken token)
            {
                if (cameraCandidates == null) return;
                foreach (long id in cameraCandidates)
                {
                    token.ThrowIfCancellationRequested();
                    var info = assets.file.GetAssetInfo(id);
                    // Never replace a scene rewrite, capture owner, or explicit draw plan.
                    if (info.Replacer != null || records.ContainsKey(id)) continue;
                    var shader = manager.GetBaseField(assets, info);
                    if (!ShaderSerializationSchema.TryRead(shader, out var schema) || !schema.HasLocalKeywordArrays ||
                        schema.IsPlayer) continue;
                    var subs = Items(Field(shader, "m_ParsedForm"), "m_SubShaders");
                    if (subs.Count != 1) continue;
                    var passes = Items(subs[0], "m_Passes");
                    try
                    {
                        ShaderDependencyRequirements.RequireStandalone(shader, member.UnityVersion);
                        ShaderProgramLayout layout = null;
                        List<byte[]> programs = null;
                        for (int i = 0; i < passes.Count; ++i)
                        {
                            var pass = passes[i];
                            if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6 ||
                                !CaptureMode(pass).Equals("Always", StringComparison.OrdinalIgnoreCase) ||
                                !Items(pass, "m_NameIndices").Exists(static p => StereoBlitRule.IsSceneMatrix(Text(p, "first")))) continue;
                            layout ??= ShaderProgramLayout.Read(shader, schema.EntrySize, member.UnityVersion, true);
                            if (layout.IsMixed) break;
                            programs ??= new List<byte[]>(layout.TargetPrograms);
                            var copy = pass.Clone();
                            if (StereoBlitRule.TryBindSceneCamera(copy, programs, sceneOnly: true))
                                passes[i] = copy;
                        }
                        if (programs == null || programs.Count == layout.TargetPrograms.Count) continue;
                        WriteCameraPrograms(shader, schema, member.UnityVersion, layout, programs);
                    }
                    catch (UnsupportedShaderException) { continue; }
                    commit(info, shader);
                    result.RequiredInputs |= StereoRenderingInputs.SceneCamera;
                }
            }
        }
    }
}
