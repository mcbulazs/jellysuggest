using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.JellySuggest.Tmdb;

/// <summary>One title from TMDB's daily ID export.</summary>
public sealed record ExportEntry(string Kind, long Id, string OriginalTitle, double Popularity)
{
    public string Key => Kind == "tv" ? $"t{Id}" : $"m{Id}";
}

/// <summary>Reads TMDB's free daily exports (every movie and series with its original title and popularity).</summary>
public static class TmdbExport
{
    public const string BaseUrl = "https://files.tmdb.org/p/exports";

    private sealed class Line
    {
        [JsonPropertyName("id")] public long Id { get; set; }
        [JsonPropertyName("original_title")] public string? OriginalTitle { get; set; }
        [JsonPropertyName("original_name")] public string? OriginalName { get; set; }
        [JsonPropertyName("popularity")] public double Popularity { get; set; }
        [JsonPropertyName("adult")] public bool Adult { get; set; }
        [JsonPropertyName("video")] public bool Video { get; set; }
    }

    /// <summary>
    /// Parses a decompressed export, keeping titles at or above <paramref name="minPopularity"/>.
    /// Adult titles and "video" entries (extras rather than real releases) are skipped.
    /// </summary>
    public static async Task<List<ExportEntry>> ParseAsync(Stream stream, string kind, double minPopularity, CancellationToken ct)
    {
        var result = new List<ExportEntry>();
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (line.Length == 0)
            {
                continue;
            }

            Line? l;
            try
            {
                l = JsonSerializer.Deserialize<Line>(line);
            }
            catch (JsonException)
            {
                continue; // one broken line shouldn't sink the import
            }

            if (l is null || l.Adult || l.Video || l.Popularity < minPopularity)
            {
                continue;
            }

            var title = kind == "tv" ? l.OriginalName : l.OriginalTitle;
            if (!string.IsNullOrWhiteSpace(title))
            {
                result.Add(new ExportEntry(kind, l.Id, title.Trim(), l.Popularity));
            }
        }

        return result;
    }

    /// <summary>
    /// Downloads the newest export of one kind. A day's file appears around 08:00 UTC,
    /// so this tries today first, then the three days before.
    /// </summary>
    public static async Task<List<ExportEntry>> DownloadAsync(HttpClient http, string kind, double minPopularity, DateTime nowUtc, CancellationToken ct)
    {
        var name = kind == "tv" ? "tv_series_ids" : "movie_ids";
        Exception? last = null;
        for (var back = 0; back < 4; back++)
        {
            var day = nowUtc.Date.AddDays(-back).ToString("MM_dd_yyyy", CultureInfo.InvariantCulture);
            var url = $"{BaseUrl}/{name}_{day}.json.gz";
            try
            {
                using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    last = new HttpRequestException($"{url}: HTTP {(int)resp.StatusCode}");
                    continue;
                }

                await using var body = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var gz = new GZipStream(body, CompressionMode.Decompress);
                return await ParseAsync(gz, kind, minPopularity, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException)
            {
                last = ex;
            }
        }

        throw new InvalidOperationException($"No TMDB {kind} export could be downloaded from the last 4 days.", last);
    }
}
