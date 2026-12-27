using System.IO;
using Newtonsoft.Json.Linq;

namespace AssetBundlePreview
{
    internal sealed class PreviewStartupOptions
    {
        internal string Mode { get; private set; } = "folders";
        internal bool AutoAgreeInVr { get; private set; } = true;
        internal int PageSize { get; private set; } = FolderDiscovery.DefaultPageSize;
        internal string Layout { get; private set; } = "arc";

        internal static PreviewStartupOptions Parse(JObject json)
        {
            var options = new PreviewStartupOptions();
            foreach (var property in json.Properties())
                if (property.Name != "mode" && property.Name != "autoAgreeInVr" && property.Name != "pageSize" && property.Name != "layout")
                    throw new InvalidDataException("preview-mode.json accepts 'mode', optional boolean 'autoAgreeInVr', 'pageSize' and 'layout'.");
            if (json["mode"]?.Type != JTokenType.String)
                throw new InvalidDataException("preview-mode.json requires a string 'mode'.");
            options.Mode = (string)json["mode"];
            if (options.Mode != "folders" && options.Mode != "gallery" && options.Mode != "single")
                throw new InvalidDataException("Preview mode must be 'folders', 'gallery', or 'single'.");
            options.Layout = GalleryRequest.ReadLayout(json);
            if (json.TryGetValue("pageSize", out var pageSize))
            {
                if (pageSize.Type != JTokenType.Integer || ((double)pageSize != 16 && (double)pageSize != 32 && (double)pageSize != 64))
                    throw new InvalidDataException("preview-mode.json 'pageSize' must be 16, 32 or 64.");
                options.PageSize = (int)pageSize;
            }
            if (json.TryGetValue("autoAgreeInVr", out var autoAgree))
            {
                if (autoAgree.Type != JTokenType.Boolean)
                    throw new InvalidDataException("preview-mode.json 'autoAgreeInVr' must be a boolean.");
                options.AutoAgreeInVr = (bool)autoAgree;
            }
            return options;
        }
    }
}
