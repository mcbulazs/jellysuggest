using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.JellySuggest.Configuration;

public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Show the suggestion row under the search box.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// TMDB API key (v3) or read access token (v4). Optional: without it, titles you
    /// don't own can only be found by their original title.
    /// </summary>
    public string TmdbApiKey { get; set; } = string.Empty;

    /// <summary>Languages to fetch titles in, ISO 639-1, comma separated. The first one is the main label.</summary>
    public string TitleLanguages { get; set; } = "en,hu";

    /// <summary>How many of the most popular titles get translated titles.</summary>
    public int TranslateTop { get; set; } = 30000;

    /// <summary>Titles below this TMDB popularity are left out (keeps the list to things people search for).</summary>
    public double MinPopularity { get; set; } = 0.5;

    /// <summary>TMDB API requests per second while fetching translated titles.</summary>
    public int TmdbRequestsPerSecond { get; set; } = 30;

    /// <summary>How many suggestions to show.</summary>
    public int MaxSuggestions { get; set; } = 10;

    /// <summary>Minimum letters typed before suggestions appear.</summary>
    public int MinQueryLength { get; set; } = 2;
}
