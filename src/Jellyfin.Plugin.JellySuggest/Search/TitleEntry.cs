using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.JellySuggest.Search;

/// <summary>One movie or series that can be suggested.</summary>
public sealed class TitleEntry
{
    /// <summary>"m603" / "t1399" for TMDB titles, "j{itemId}" for library items TMDB doesn't know.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>"movie" or "tv".</summary>
    public string Kind { get; set; } = "movie";

    public int Year { get; set; }

    /// <summary>TMDB popularity; 0 when unknown.</summary>
    public double Popularity { get; set; }

    public bool InLibrary { get; set; }

    /// <summary>Every name the title can be found by (English, Hungarian, original, library name...).</summary>
    public List<string> Titles { get; set; } = new();

    /// <summary>The Jellyfin items for this title, to check whether a viewer can open it. Not saved.</summary>
    [JsonIgnore]
    public Guid[] LibraryItemIds { get; set; } = Array.Empty<Guid>();
}

/// <summary>One suggestion returned to the browser.</summary>
public sealed record Suggestion(string Label, string Kind, int Year, bool InLibrary);
