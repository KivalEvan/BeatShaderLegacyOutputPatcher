using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion;
using ShaderConversion.Core;

internal static class SelectorFixtureChecks
{
    // Optional integration check: caller supplies trusted fixture metadata and a coherent built DLL set.
    internal static void Run(string candidate, string game, string manifestPath, string evidenceRoot)
    {
        const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        candidate = Path.GetFullPath(candidate);
        game = Path.GetFullPath(game);
        evidenceRoot = Path.GetFullPath(evidenceRoot);
        if (Directory.Exists(evidenceRoot) && Directory.EnumerateFileSystemEntries(evidenceRoot).Any())
            throw new InvalidDataException("Use a new empty output directory for fixture evidence.");
        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var description = manifest.RootElement;
        string manifestDirectory = Path.GetDirectoryName(Path.GetFullPath(manifestPath))!;
        string fixture = Path.GetFullPath(description.GetProperty("templateBundle").GetString()!, manifestDirectory);
        string rawPath = Path.GetFullPath(description.GetProperty("originalShader").GetString()!, manifestDirectory);
        string memberName = description.GetProperty("member").GetString()!;
        long shaderId = description.GetProperty("shaderPathId").GetInt64();
        string sourceVersion = description.GetProperty("sourceUnityVersion").GetString()!;
        Directory.CreateDirectory(evidenceRoot + "/combined");
        AssemblyLoadContext.Default.Resolving += (_, name) => File.Exists(Path.Combine(game, name.Name + ".dll")) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(game, name.Name + ".dll")) : null;
        var pure = typeof(BundleConverter).Assembly; var core = typeof(D3D11ProgramValidator).Assembly;
        var adapter = AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate + "/build-adapter/ShaderConversion.Unity.dll");
        Type rule = pure.GetType("ShaderConversion.MonoToSpiShaderRule", true)!;
        Type fields = pure.GetType("ShaderConversion.ShaderFields", true)!;
        Type contractType = adapter.GetType("ShaderConversion.Unity.PreviewMonoShaderContract", true)!;
        object Get(object value, string name) { var field = value.GetType().GetField(name, F); return field != null ? field.GetValue(value)! : value.GetType().GetProperty(name, F)!.GetValue(value)!; }
        object[] Seq(object value) => ((IEnumerable)value).Cast<object>().ToArray();
        object Call(Type type, string name, params object?[] args) { try { return type.GetMethods(F).Single(m => m.Name == name && m.GetParameters().Length == args.Length).Invoke(null, args)!; } catch (TargetInvocationException e) { throw e.InnerException!; } }
        object CallDefaults(Type type, string name, params object?[] args) { var method = type.GetMethods(F).Single(m => m.Name == name); var parameters = method.GetParameters(); var full = parameters.Select(p => p.DefaultValue).ToArray(); Array.Copy(args, full, args.Length); try { return method.Invoke(null, full)!; } catch (TargetInvocationException e) { throw e.InnerException!; } }
        string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        object Identity(Assembly a) => new { path = a.Location, mvid = a.ManifestModule.ModuleVersionId, sha256 = Hash(File.ReadAllBytes(a.Location)) };
        List<AssetTypeValueField> Items(AssetTypeValueField f, string n) => f[n]["Array"].Children;
        AssetTypeValueField Pass(AssetTypeValueField tree) => Items(Items(tree["m_ParsedForm"], "m_SubShaders")[0], "m_Passes")[0];
        void Number(AssetTypeValueField f, long n) => Call(fields, "SetNumber", f, n);
        void Replace(AssetTypeValueField f, List<AssetTypeValueField> rows) => Call(fields, "ReplaceArray", f, rows);
        foreach (var pair in new[] { (pure, "build-pure/ShaderConversion.dll"), (core, "build-pure/ShaderConversion.Core.dll"), (adapter, "build-adapter/ShaderConversion.Unity.dll") }) if (Hash(File.ReadAllBytes(pair.Item1.Location)) != Hash(File.ReadAllBytes(candidate + "/" + pair.Item2))) throw new Exception("Loaded candidate identity disagrees: " + pair.Item2);
        var manager = new AssetsManager();
        var negatives = new List<object>(); var selectionResults = new List<object>();
        object? summary = null;
        try
        {
            var bundle = manager.LoadBundleFile(new MemoryStream(File.ReadAllBytes(fixture), false), "selector-frozen-template", true);
            int member = Enumerable.Range(0, bundle.file.BlockAndDirInfo.DirectoryInfos.Count).Single(i => bundle.file.GetFileName(i) == memberName);
            var file = manager.LoadAssetsFileFromBundle(bundle, member, false); var row = file.file.GetAssetsOfType(AssetClassID.Shader).Single(i => i.PathId == shaderId);
            var template = manager.GetBaseField(file, row); byte[] raw = File.ReadAllBytes(rawPath);
            using var reader = new AssetsFileReader(new MemoryStream(raw, false)) { BigEndian = file.file.Header.Endianness }; var original = template.TemplateField.MakeValue(reader, 0);
            var sourceRecords = new[] { "progVertex", "progFragment" }.ToDictionary(s => s, s => Items(Pass(original)[s], "m_SubPrograms").Select(r => r.WriteToByteArray(false)).ToArray());
            var tree = original.Clone(); var rewrite = Call(rule, "PrepareIntrinsic", tree, sourceVersion, false);
            var report = (ShaderConversionReport)Get(rewrite, "Report"); var before = (List<byte[]>)Get(rewrite, "OriginalPrograms"); var output = (List<byte[]>)Get(rewrite, "OutputPrograms");
            report.GetType().GetProperty("SerializedFile")!.SetValue(report, memberName); report.GetType().GetProperty("ShaderPathId")!.SetValue(report, shaderId);
            bool originalProgramsPreserved = output.Take(before.Count).Select((p, i) => p.SequenceEqual(before[i])).All(x => x);
            bool sourceRecordsPreserved = sourceRecords.All(stage => Items(Pass(tree)[stage.Key], "m_SubPrograms").Take(stage.Value.Length).Select((r, i) => r.WriteToByteArray(false).SequenceEqual(stage.Value[i])).All(x => x));
            if (before.Count != 5 || output.Count != 10 || !originalProgramsPreserved || !sourceRecordsPreserved) throw new Exception("Source occurrence preservation failed");
            File.WriteAllBytes(evidenceRoot + "/combined/fixture.typed.shader", tree.WriteToByteArray(false));
            File.WriteAllText(evidenceRoot + "/combined/melodi.report.json", JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            var pass = Pass(tree); var cohorts = Call(contractType, "ReadMaterialFeatureCohorts", pass, false, false);
            var features = (string[])Get(cohorts, "Features"); var states = Seq(Get(cohorts, "States"));
            if (features.Length != 2 || states.Length != 4) throw new Exception("Expected actual full two-axis four-state fragment-local domain");
            var names = Items(pass, "m_NameIndices").ToDictionary(p => p["second"].AsInt, p => p["first"].AsString);
            string[] Keys(AssetTypeValueField record) => Items(record, "m_GlobalKeywordIndices").Concat(Items(record, "m_LocalKeywordIndices")).Select(i => names[i.AsInt]).ToArray();
            var selected = new List<object>();
            foreach (var item in states)
            {
                var state = (IReadOnlyDictionary<string, bool>)item;
                var counts = new Dictionary<string, int>();
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    var records = Items(pass[stage], "m_SubPrograms").Where(r => Keys(r).Contains("ASSET_PIPELINE_COMPATIBILITY") && Keys(r).Contains("STEREO_INSTANCING_ON")).ToArray();
                    var domain = new HashSet<string>(records.SelectMany(Keys), StringComparer.Ordinal); var exact = records.Where(r => state.All(s => !domain.Contains(s.Key) || Keys(r).Contains(s.Key) == s.Value)).ToArray();
                    counts.Add(stage, exact.Length); if (exact.Length != 1) throw new Exception("Ambiguous actual selected stage domain");
                    selected.Add(new { states = state, stage, program = exact[0]["m_BlobIndex"].AsInt, localKeys = Items(exact[0], "m_LocalKeywordIndices").Select(i => names[i.AsInt]).ToArray() });
                }
                object? read = null; Exception? error = null;
                try { read = CallDefaults(contractType, "ReadTree", tree, report, false, (int?)0, state); Call(contractType, "RequireAssociatedCameraFieldProviders", read, tree["m_ParsedForm"], state); } catch (Exception e) { error = e; }
                selectionResults.Add(new { states = state, counts, readTreeSucceeded = error == null, errorType = error?.GetType().FullName, error = error?.Message });
            }
            bool completeRegeneration = false; string? regenerationError = null;
            try { Call(contractType, "ValidateAssociatedCameraPrograms", tree, report, false, sourceVersion); completeRegeneration = true; } catch (Exception e) { regenerationError = e.ToString(); }
            if (!completeRegeneration) throw new Exception("Full intrinsic association/regeneration proof failed: " + regenerationError);
            void SharedLocalAxis(AssetTypeValueField source, bool complete)
            {
                var layout = Call(pure.GetType("ShaderConversion.ShaderProgramLayout", true)!, "Read", source, 12, sourceVersion, false, false);
                var programs = Seq(Get(layout, "TargetPrograms")).Cast<byte[]>().ToList(); var plain = programs[0];
                var envelope = Call(pure.GetType("ShaderConversion.UnityProgram", true)!, "Parse", plain);
                var localIndex = Items(Items(Pass(source)["progFragment"], "m_SubPrograms")[1], "m_LocalKeywordIndices")[0];
                envelope.GetType().GetField("LocalKeywords", F)!.SetValue(envelope, new[] { names[localIndex.AsInt] });
                programs[0] = (byte[])envelope.GetType().GetMethod("Encode", F)!.Invoke(envelope, null)!;
                var vertices = Pass(source)["progVertex"]["m_SubPrograms"]["Array"];
                var index = Items(Items(Pass(source)["progFragment"], "m_SubPrograms")[1], "m_LocalKeywordIndices")[0].Clone();
                Replace(vertices.Children[0]["m_LocalKeywordIndices"]["Array"], new() { index });
                if (complete)
                {
                    var peer = vertices.Children[0].Clone(); Number(peer["m_BlobIndex"], programs.Count); Replace(peer["m_LocalKeywordIndices"]["Array"], new());
                    var rows = vertices.Children.ToList(); rows.Add(peer); Replace(vertices, rows); programs.Add(plain);
                }
                try { layout.GetType().GetMethod("Write", F)!.Invoke(layout, new object[] { programs }); } catch (TargetInvocationException e) { throw e.InnerException!; }
            }
            var sharedSource = original.Clone(); SharedLocalAxis(sharedSource, true);
            var sharedRewrite = Call(rule, "PrepareIntrinsic", sharedSource, sourceVersion, false);
            var sharedBefore = (List<byte[]>)Get(sharedRewrite, "OriginalPrograms"); var sharedAfter = (List<byte[]>)Get(sharedRewrite, "OutputPrograms");
            bool sharedPrefixPreserved = sharedAfter.Take(sharedBefore.Count).Select((p, i) => p.SequenceEqual(sharedBefore[i])).All(x => x);
            if (sharedBefore.Count != 6 || sharedAfter.Count != 12 || !sharedPrefixPreserved) throw new Exception("Complete shared local axis did not preserve all source programs");
            var sharedAxisPositive = new { originalProgramCount = sharedBefore.Count, outputProgramCount = sharedAfter.Count, sharedPrefixPreserved, sourceVertices = 2, sourceFragments = 4, executableDxbcChanged = false };
            void Negative(string name, Action<AssetTypeValueField> mutate, string expected)
            {
                var source = original.Clone(); mutate(source); byte[] mutated = source.WriteToByteArray(false); Exception? failure = null;
                try { Call(rule, "PrepareIntrinsic", source, sourceVersion, false); } catch (Exception e) { failure = e; }
                bool restored = mutated.SequenceEqual(source.WriteToByteArray(false));
                negatives.Add(new { name, expected, errorType = failure?.GetType().FullName, error = failure?.Message, restored });
                if (failure == null || !failure.Message.Contains(expected) || !restored
                 || failure.GetType().Name != (name == "local-selector-envelope-mismatch" || name == "missing-original-variant-record" ? "ShaderValidationException" : "UnsupportedShaderException")) throw new Exception("Unexpected negative: " + name + " " + failure);
            }
            Negative("shared-local-axis-missing-producer", s => SharedLocalAxis(s, false), "Incomplete original static MONO selector graph");
            Negative("missing-producer-tier", s => Number(Items(Pass(s)["progVertex"], "m_SubPrograms")[0]["m_ShaderHardwareTier"], Items(Pass(s)["progVertex"], "m_SubPrograms")[0]["m_ShaderHardwareTier"].AsInt == 1 ? 2 : 1), "Incomplete original static MONO selector graph");
            Negative("missing-producer-requirements", s => Number(Items(Pass(s)["progFragment"], "m_SubPrograms")[0]["m_ShaderRequirements"], Items(Pass(s)["progFragment"], "m_SubPrograms")[0]["m_ShaderRequirements"].AsLong ^ 1), "Incomplete original static MONO selector graph");
            Negative("duplicate-full-fragment-selector", s => { var a = Pass(s)["progFragment"]["m_SubPrograms"]["Array"]; var rows = a.Children.ToList(); rows.Add(rows[0].Clone()); Replace(a, rows); }, "Ambiguous original static MONO vertex/fragment link");
            Negative("duplicate-projected-vertex-producer", s => { var a = Pass(s)["progVertex"]["m_SubPrograms"]["Array"]; var rows = a.Children.ToList(); rows.Add(rows[0].Clone()); Replace(a, rows); }, "Incomplete original static MONO selector graph");
            Negative("projection-outside-forwardbase", s => Items(Pass(s)["m_State"]["m_Tags"], "tags").Single(t => t["first"].AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))["second"].AsString = "ForwardAdd", "Fragment-only local selector projection requires an original ForwardBase role");
            Negative("local-selector-envelope-mismatch", s => { var key = Items(Items(Pass(s)["progFragment"], "m_SubPrograms")[1], "m_LocalKeywordIndices")[0]; Number(key, names.Single(pair => features.Contains(pair.Value) && pair.Key != key.AsInt).Key); }, "Program metadata/envelope mismatch");
            Negative("missing-original-variant-record", s => { var a = Pass(s)["progFragment"]["m_SubPrograms"]["Array"]; var rows = a.Children.ToList(); rows.RemoveAt(3); Replace(a, rows); }, "Unreferenced or invalid original program indices");
            row.SetNewData(tree); bundle.file.BlockAndDirInfo.DirectoryInfos[member].SetNewData(file.file);
            byte[] artifact = (byte[])Call(pure.GetType("ShaderConversion.BundleScriptStripper", true)!, "WriteConvertedBundle", bundle.file, (int?)(256 * 1024 * 1024), (int?)(256 * 1024 * 1024), CancellationToken.None);
            File.WriteAllBytes(evidenceRoot + "/combined/fixture.typed.bundle", artifact);
            object?[] familyArgs = { artifact, report, null }; bool familySucceeded = (bool)Call(contractType, "TryReadAssociatedCameraMaterialFeatureFamily", familyArgs);
            if (!familySucceeded) throw new Exception("Exact associated camera family did not qualify");
            var family = familyArgs[2]!; var keywordScopes = Call(contractType, "ReadAssociatedCameraKeywordScopes", pass, false, features);
            summary = new { sharedAxisPositive, artifactSha256 = Hash(artifact), artifactBytes = artifact.Length, familySucceeded, familyFeatures = Get(family, "FeatureKeywords"), keywordScopes, originalShaderSha256 = Hash(raw), originalProgramsPreserved, sourceRecordsPreserved, originalProgramCount = before.Count, outputProgramCount = output.Count, hasInstancingCapabilityBefore = Pass(original)["m_HasInstancingVariant"].AsBool, hasInstancingCapabilityAfter = pass["m_HasInstancingVariant"].AsBool, reportStageAssociations = report.StageConversions.Select(r => new { r.Stage, r.OriginalProgramIndex, r.OriginalProgramSha256, r.OutputProgramSha256 }), features, states, selected, completeRegeneration, regenerationError };
        }
        finally { manager.UnloadAll(); }
        var result = new { nativeExecution = false, pure = Identity(pure), core = Identity(core), adapter = Identity(adapter), fixture, fixtureSha256 = Hash(File.ReadAllBytes(fixture)), sourceVersion, summary, selectionResults, negatives };
        File.WriteAllText(evidenceRoot + "/proof.json", JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
        if (selectionResults.Any(item => !(bool)Get(item, "readTreeSucceeded"))) throw new Exception("A selected feature state failed reader/provider qualification.");
        Console.WriteLine("Selector fixture: original/generated preservation, four feature states, shared-axis positive, eight rejection/rollback controls and stored-owner family passed. Evidence: " + evidenceRoot);
    }
}
