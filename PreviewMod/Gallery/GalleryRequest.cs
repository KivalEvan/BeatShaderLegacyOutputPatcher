using System;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace AssetBundlePreview
{
    internal sealed class GalleryRequest
    {
        internal const int MaximumItems = 64;
        internal string Id;
        internal string Layout = "arc";
        internal bool ContinueOnItemError, FitSaberPairCards, MeasureConversion, NormalizeDiagnostics;
        internal float Radius;
        internal float SpacingDegrees;
        internal float Size;
        internal int Columns;
        internal float RowSpacing;
        internal GalleryItem[] Items;

        internal static GalleryRequest Parse(JObject json, string gameDirectory)
        {
            CheckFields(json, new[] { "id", "layout", "continueOnItemError", "fitSaberPairCards", "measureConversion", "diagnosticFormat", "radius", "spacingDegrees", "size", "columns", "rowSpacing", "items" }, "gallery");
            var request = new GalleryRequest
            {
                Id = PreviewRequest.ReadId(json),
                NormalizeDiagnostics = PreviewDiagnosticEvidence.ReadOption(json),
                Layout = ReadLayout(json),
                Radius = Positive(json, "radius", 3.5f, 10f),
                SpacingDegrees = Positive(json, "spacingDegrees", 12.5f, 30f),
                Size = Positive(json, "size", 0.65f, 2f),
                RowSpacing = Positive(json, "rowSpacing", 1.1f, 4f)
            };
            var measureConversion = json["measureConversion"];
            if (measureConversion != null && measureConversion.Type != JTokenType.Boolean)
                throw new ArgumentException("measureConversion must be a boolean.");
            request.MeasureConversion = (bool?)measureConversion == true;
            var fitSaberPairCards = json["fitSaberPairCards"];
            if (fitSaberPairCards != null && fitSaberPairCards.Type != JTokenType.Boolean)
                throw new ArgumentException("fitSaberPairCards must be a boolean.");
            request.FitSaberPairCards = fitSaberPairCards != null && (bool)fitSaberPairCards;
            if (request.FitSaberPairCards && request.Layout != "compact")
                throw new ArgumentException("fitSaberPairCards requires layout: compact.");
            var items = json["items"] as JArray;
            if (items == null || items.Count < 1 || items.Count > MaximumItems)
                throw new ArgumentException("items must be an array of 1–64 gallery items.");
            if (json.TryGetValue("continueOnItemError", out var continueOnError))
            {
                if (continueOnError.Type != JTokenType.Boolean)
                    throw new ArgumentException("continueOnItemError must be a boolean.");
                request.ContinueOnItemError = (bool)continueOnError;
            }
            var columns = json["columns"];
            if (columns != null && (columns.Type != JTokenType.Integer || (double)columns < 1 || (double)columns > MaximumItems))
                throw new ArgumentException("columns must be an integer from 1 through 64.");
            request.Columns = columns == null ? items.Count : (int)columns;
            request.Items = new GalleryItem[items.Count];
            for (var index = 0; index < items.Count; index++)
            {
                var item = items[index] as JObject;
                if (item == null) throw new ArgumentException("items[" + index + "] must be an object.");
                CheckFields(item, new[] { "label", "status", "bundlePath", "assetAddress", "childName", "wholePrefab", "saberPair", "convertShaders", "measureConversion", "allowTagOnlyConsumerIdentity", "rotationEuler", "noteColor", "colorTargets", "scale", "previewKind", "wallRendererPath" }, "items[" + index + "]");
                var label = PlainText(item, "label");
                var status = PlainText(item, "status");
                if (status != "SPI candidate" && status != "Partial SPI candidate" && status != "Original: SPI unconverted" && status != "URP tags only: SPI unconverted")
                    throw new ArgumentException("items[" + index + "].status must be 'SPI candidate', 'Partial SPI candidate', 'Original: SPI unconverted' or 'URP tags only: SPI unconverted'.");
                // Gallery placement uses Radius directly, not the single-preview distance.
                var single = new JObject { ["id"] = "gallery-item-" + index, ["distance"] = Math.Max(0.25f, request.Radius) };
                foreach (var name in new[] { "bundlePath", "assetAddress", "childName", "wholePrefab", "saberPair", "convertShaders", "measureConversion", "allowTagOnlyConsumerIdentity", "rotationEuler", "noteColor", "colorTargets", "scale", "previewKind", "wallRendererPath" })
                    if (item[name] != null) single[name] = item[name].DeepClone();
                if (single["measureConversion"] == null && request.MeasureConversion) single["measureConversion"] = true;
                try { request.Items[index] = new GalleryItem { Label = label, Status = status, Preview = PreviewRequest.Parse(single, gameDirectory) }; }
                catch (Exception exception) { throw new ArgumentException("items[" + index + "] (" + label + "): " + exception.Message, exception); }
            }
            return request;
        }

        internal static string ReadLayout(JObject json)
        {
            var token = json["layout"];
            if (token == null) return "arc";
            if (token.Type != JTokenType.String || ((string)token != "arc" && (string)token != "surround" && (string)token != "compact"))
                throw new ArgumentException("layout must be 'arc', 'surround', or 'compact'.");
            return (string)token;
        }

        private static void CheckFields(JObject json, string[] allowed, string context)
        {
            var unknown = json.Properties().FirstOrDefault(property => !allowed.Contains(property.Name));
            if (unknown != null) throw new ArgumentException("Unknown " + context + " field: " + unknown.Name);
        }

        private static string PlainText(JObject json, string name)
        {
            var token = json[name];
            if (token?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)token))
                throw new ArgumentException(name + " must be nonempty plain text (at most 100 characters).");
            var text = (string)token;
            if (text.Length > 100 || text.Any(character => char.IsControl(character) || character == '<' || character == '>'))
                throw new ArgumentException(name + " must be plain text of at most 100 characters, without markup or control characters.");
            return text;
        }

        private static float Positive(JObject json, string name, float fallback, float maximum)
        {
            var token = json[name];
            if (token == null) return fallback;
            if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)
                throw new ArgumentException(name + " must be a finite positive number <= " + maximum + ".");
            var number = (double)token;
            if (double.IsNaN(number) || double.IsInfinity(number) || number <= 0 || number > maximum || (float)number <= 0)
                throw new ArgumentException(name + " must be a representable finite positive float <= " + maximum + ".");
            return (float)number;
        }
    }

    internal sealed class GalleryItem
    {
        internal string Label;
        internal string Status;
        internal PreviewRequest Preview;
        internal string DiscoveryError;
        internal bool DiscoveryPending;
        internal bool InventoryOnly;
        internal JObject Audit;
    }
}
