using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace AssetBundlePreview
{
    internal sealed class PreviewRequest
    {
        internal string Id;
        internal string BundlePath;
        internal string AssetAddress;
        internal string CameraPrefabAddress;
        internal string ChildName;
        internal float Distance;
        internal float Scale;
        internal bool CenterBounds;
        internal bool WholePrefab;
        internal bool SaberPair;
        internal bool ConvertShaders;
        internal bool MeasureConversion;
        internal bool NormalizeDiagnostics;
        internal bool AllowTagOnlyConsumerIdentity;
        internal PreviewKind Kind;
        internal int[] WallRendererPath;
        internal Vector3 RotationEuler;
        internal float[] NoteColor;
        internal int[][] ColorTargets;
        // Live discovery binds conversion to the inspected bytes, not a later file revision.
        internal string ExpectedSourceSha256;
        internal string ExpectedBundleSha256;
        internal string ExpectedArchiveEntry;

        internal static string ReadId(JObject json)
        {
            var token = json["id"];
            if (token?.Type != JTokenType.String || !Regex.IsMatch((string)token, @"\A[A-Za-z0-9_-]{1,64}\z"))
                throw new ArgumentException("id must be 1–64 ASCII letters, digits, underscores or hyphens. Use a new id for every request.");
            return (string)token;
        }

        internal static PreviewRequest Parse(JObject json, string gameDirectory)
        {
            var id = ReadId(json);
            var allowed = new[] { "id", "bundlePath", "assetAddress", "cameraPrefabAddress", "childName", "distance", "scale", "centerBounds", "wholePrefab", "saberPair", "convertShaders", "measureConversion", "diagnosticFormat", "allowTagOnlyConsumerIdentity", "rotationEuler", "noteColor", "colorTargets", "previewKind", "wallRendererPath" };
            var unknown = json.Properties().FirstOrDefault(property => !allowed.Contains(property.Name));
            if (unknown != null) throw new ArgumentException("Unknown request field: " + unknown.Name);
            var noteColor = Color(json["noteColor"]);
            var colorTargets = ParseColorTargets(json["colorTargets"], noteColor != null);
            var inputPath = Text(json, "bundlePath", null);
            var kind = PreviewKinds.Parse(json["previewKind"], inputPath);
            var wholePrefab = json["wholePrefab"] == null ? PreviewKinds.WholeHierarchy(kind) : Boolean(json, "wholePrefab");
            var wallRendererPath = ParseWallRendererPath(json["wallRendererPath"]);
            if (wallRendererPath != null && kind != PreviewKind.Wall)
                throw new ArgumentException("wallRendererPath is only supported by previewKind: wall.");
            var whacker = PreviewBundleSource.HasWhackerExtension(inputPath);
            var saberFile = string.Equals(Path.GetExtension(inputPath), ".saber", StringComparison.OrdinalIgnoreCase);
            if (kind != PreviewKind.Asset && (whacker || saberFile))
                throw new ArgumentException("Saber files cannot select a platform, avatar, or wall preview.");
            var saberPair = json["saberPair"] == null ? whacker || saberFile && !wholePrefab && json["childName"] == null : Boolean(json, "saberPair");
            if (kind != PreviewKind.Asset && (saberPair || json["childName"] != null || noteColor != null || colorTargets.Length != 0
                || wholePrefab != PreviewKinds.WholeHierarchy(kind)))
                throw new ArgumentException("Platform and avatar previews require the whole hierarchy; wall previews use only a material on a cube. Do not combine these kinds with child selection, saber pairs, note coloring, or a conflicting wholePrefab value.");
            if (whacker && !saberPair)
                throw new ArgumentException("Whacker preview requires saberPair: true (the default), selecting LeftSaber and RightSaber separately.");
            var scale = Positive(json, "scale", 1f);
            if (saberPair && (wholePrefab || json["childName"] != null || noteColor != null || colorTargets.Length != 0))
                throw new ArgumentException("saberPair selects LeftSaber and RightSaber separately; do not combine it with wholePrefab, childName, or note coloring.");
            if (saberPair && scale != 1f)
                throw new ArgumentException("saberPair must use scale 1. Saber preview placement transforms keep unit scale.");
            bool convert = Boolean(json, "convertShaders");
            string cameraPrefab = json["cameraPrefabAddress"] == null ? null : Text(json, "cameraPrefabAddress", null);
            if (cameraPrefab != null && (kind != PreviewKind.Asset || !wholePrefab || saberPair || !convert || json["assetAddress"] == null))
                throw new ArgumentException("cameraPrefabAddress requires an explicit assetAddress, wholePrefab and convertShaders in a single asset preview.");
            var path = inputPath;
            if (path.IndexOf("://", StringComparison.Ordinal) >= 0 || path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
                throw new ArgumentException("bundlePath must be a local file, not a URL or network share.");
            path = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(gameDirectory, path));
            if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
                throw new ArgumentException("bundlePath resolved to a network share; use a local file.");
            if (!File.Exists(path)) throw new FileNotFoundException("bundlePath does not exist or is not accessible to the game: " + path);
            return new PreviewRequest
            {
                Id = id, BundlePath = path,
                Kind = kind, WallRendererPath = wallRendererPath,
                AssetAddress = Text(json, "assetAddress", PreviewKinds.PrefabName(kind) ?? (whacker ? "_Whacker" : saberFile ? "_CustomSaber" : "assets/_customnote.prefab")),
                CameraPrefabAddress = cameraPrefab,
                ChildName = saberPair || kind != PreviewKind.Asset ? null : Text(json, "childName", "NoteLeft"),
                Distance = Positive(json, "distance", 2f), Scale = scale,
                CenterBounds = Boolean(json, "centerBounds"), WholePrefab = wholePrefab, SaberPair = saberPair,
                AllowTagOnlyConsumerIdentity = Boolean(json, "allowTagOnlyConsumerIdentity"),
                MeasureConversion = Boolean(json, "measureConversion"),
                NormalizeDiagnostics = PreviewDiagnosticEvidence.ReadOption(json),
                ConvertShaders = convert, RotationEuler = ParseRotationEuler(json["rotationEuler"]),
                NoteColor = noteColor, ColorTargets = colorTargets
            };
        }

        // Discovery caches metadata requests while the gallery retains its own snapshot.
        internal PreviewRequest Snapshot(bool allowTagOnlyConsumerIdentity)
        {
            var copy = (PreviewRequest)MemberwiseClone();
            copy.AllowTagOnlyConsumerIdentity = allowTagOnlyConsumerIdentity;
            copy.WallRendererPath = WallRendererPath == null ? null : (int[])WallRendererPath.Clone();
            copy.NoteColor = NoteColor == null ? null : (float[])NoteColor.Clone();
            copy.ColorTargets = ColorTargets?.Select(path => path == null ? null : (int[])path.Clone()).ToArray();
            return copy;
        }

        internal Transform[] SelectPrefabParts(GameObject prefab)
        {
            if (Kind != PreviewKind.Asset) return new[] { prefab.transform };
            if (WholePrefab) return new[] { prefab.transform };
            var children = Enumerable.Range(0, prefab.transform.childCount).Select(index => prefab.transform.GetChild(index)).ToArray();
            var names = SaberPair ? new[] { "LeftSaber", "RightSaber" } : new[] { ChildName };
            return names.Select(name =>
            {
                var matches = children.Where(child => child.name == name).ToArray();
                if (matches.Length != 1)
                    throw new InvalidDataException("Expected one direct prefab child named '" + name + "'. Children: " + string.Join(", ", children.Select(child => child.name)));
                return matches[0];
            }).ToArray();
        }

        private static int[] ParseWallRendererPath(JToken token)
        {
            if (token == null) return null;
            if (!(token is JArray path) || path.Count > 128)
                throw new ArgumentException("wallRendererPath must contain at most 128 child indices. [] selects the prefab root.");
            var result = new int[path.Count];
            for (var index = 0; index < result.Length; index++)
            {
                if (path[index].Type != JTokenType.Integer || (double)path[index] < 0 || (double)path[index] > 4095)
                    throw new ArgumentException("wallRendererPath indices must be integers from 0 through 4095.");
                result[index] = (int)path[index];
            }
            return result;
        }

        private static float[] Color(JToken token)
        {
            if (token == null) return null;
            if (token.Type != JTokenType.Array || ((JArray)token).Count != 4)
                throw new ArgumentException("noteColor must be an RGBA array of four finite, nonnegative float32 values.");

            var color = new float[4];
            for (var index = 0; index < color.Length; index++)
            {
                var component = token[index];
                if (component.Type != JTokenType.Integer && component.Type != JTokenType.Float)
                    throw new ArgumentException("noteColor must be an RGBA array of four finite, nonnegative float32 values.");
                var number = (double)component;
                if (double.IsNaN(number) || double.IsInfinity(number) || number < 0 || number > float.MaxValue)
                    throw new ArgumentException("noteColor must be an RGBA array of four finite, nonnegative float32 values.");
                var value = (float)number;
                if (float.IsInfinity(value))
                    throw new ArgumentException("noteColor must be an RGBA array of four finite, nonnegative float32 values.");
                color[index] = value;
            }
            return color;
        }

        private static Vector3 ParseRotationEuler(JToken token)
        {
            if (token == null) return Vector3.zero;
            if (token.Type != JTokenType.Array || ((JArray)token).Count != 3)
                throw new ArgumentException("rotationEuler must contain three finite angles in degrees, from -360 through 360.");
            var values = new float[3];
            for (var index = 0; index < values.Length; index++)
            {
                if (token[index].Type != JTokenType.Integer && token[index].Type != JTokenType.Float)
                    throw new ArgumentException("rotationEuler must contain three finite angles in degrees, from -360 through 360.");
                var number = (double)token[index];
                if (double.IsNaN(number) || double.IsInfinity(number) || number < -360 || number > 360)
                    throw new ArgumentException("rotationEuler must contain three finite angles in degrees, from -360 through 360.");
                values[index] = (float)number;
            }
            return new Vector3(values[0], values[1], values[2]);
        }

        private static int[][] ParseColorTargets(JToken token, bool noteColorPresent)
        {
            if (token == null)
            {
                if (noteColorPresent) throw new ArgumentException("colorTargets is required when noteColor is set.");
                return new int[0][];
            }
            if (token.Type != JTokenType.Array)
                throw new ArgumentException("colorTargets must be an array of child-index paths.");
            var targets = (JArray)token;
            if (!noteColorPresent && targets.Count != 0)
                throw new ArgumentException("colorTargets cannot contain paths unless noteColor is set.");
            if (targets.Count > 256) throw new ArgumentException("colorTargets cannot contain more than 256 paths.");

            var paths = new int[targets.Count][];
            var uniquePaths = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            for (var targetIndex = 0; targetIndex < targets.Count; targetIndex++)
            {
                var path = targets[targetIndex];
                if (path.Type != JTokenType.Array)
                    throw new ArgumentException("Each colorTargets entry must be an array of child indices; [] selects the cloned child root.");
                var indices = (JArray)path;
                if (indices.Count > 128) throw new ArgumentException("A colorTargets path cannot be deeper than 128 child indices.");
                var result = new int[indices.Count];
                for (var index = 0; index < indices.Count; index++)
                {
                    var value = indices[index];
                    if (value.Type != JTokenType.Integer)
                        throw new ArgumentException("colorTargets child indices must be integers from 0 through 4095.");
                    long childIndex;
                    try { childIndex = (long)value; }
                    catch (Exception exception) when (exception is OverflowException || exception is FormatException || exception is InvalidCastException)
                    {
                        throw new ArgumentException("colorTargets child indices must be integers from 0 through 4095.");
                    }
                    if (childIndex < 0 || childIndex > 4095)
                        throw new ArgumentException("colorTargets child indices must be integers from 0 through 4095.");
                    result[index] = (int)childIndex;
                }
                var key = string.Join(",", result);
                if (!uniquePaths.Add(key)) throw new ArgumentException("colorTargets paths must be unique.");
                paths[targetIndex] = result;
            }
            return paths;
        }

        private static string Text(JObject json, string name, string fallback)
        {
            var token = json[name];
            if (token == null && fallback != null) return fallback;
            if (token?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)token))
                throw new ArgumentException(name + " must be a nonempty string.");
            return (string)token;
        }

        private static bool Boolean(JObject json, string name)
        {
            var token = json[name];
            if (token == null) return false;
            if (token.Type != JTokenType.Boolean) throw new ArgumentException(name + " must be a boolean.");
            return (bool)token;
        }

        private static float Positive(JObject json, string name, float fallback)
        {
            var token = json[name];
            if (token == null) return fallback;
            if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)
                throw new ArgumentException(name + " must be a finite positive number.");
            var number = (double)token;
            if (double.IsNaN(number) || double.IsInfinity(number) || number <= 0 || number > float.MaxValue)
                throw new ArgumentException(name + " must be a finite positive number.");
            var value = (float)number;
            if (value <= 0) throw new ArgumentException(name + " is too small to represent as a positive float.");
            return value;
        }
    }
}
