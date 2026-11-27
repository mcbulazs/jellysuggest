using Jellyfin.Plugin.JellySuggest.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.JellySuggest;

public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
        DataDir = Path.Combine(applicationPaths.DataPath, "jellysuggest");
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "JellySuggest";

    public override Guid Id => Guid.Parse("caade8aa-47d4-43dc-9818-0e6e7ebe7afd");

    public override string Description => "Netflix-style title suggestions under the search box, typo tolerant, from TMDB and your library.";

    /// <summary>Where the title list and translation cache are kept.</summary>
    public string DataDir { get; }

    /// <summary>The script tag added to Jellyfin's web page. The version busts browser caches after an update.</summary>
    public string ScriptTag => $"<script plugin=\"JellySuggest\" src=\"../JellySuggest/client.js?v={Version}\" defer></script>";

    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new PluginPageInfo
        {
            Name = Name,
            DisplayName = "JellySuggest",
            EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.html",
            EnableInMainMenu = true,
            MenuIcon = "search",
        };
    }
}
