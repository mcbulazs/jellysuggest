using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellySuggest.Tmdb;

/// <summary>Titles of one movie or series in the configured languages, plus its year.</summary>
public sealed class TitleInfo
{
    /// <summary>ISO 639-1 language → title.</summary>
    public Dictionary<string, string> Titles { get; set; } = new();

    public int Year { get; set; }

    /// <summary>The languages asked for when this was fetched, e.g. "en,hu"; a change refetches.</summary>
    public string Languages { get; set; } = string.Empty;

    /// <summary>When it was fetched (unix seconds). Also set for titles TMDB no longer has, so they aren't retried every night.</summary>
    public long Fetched { get; set; }
}

/// <summary>
/// Fetches translated titles (e.g. English and Hungarian) from the TMDB API and keeps
/// them in a cache file, so only new titles are fetched after the first run.
/// </summary>
public sealed class TmdbTitles
{
    private static readonly Dictionary<string, string[]> PreferredCountry = new()
    {
        ["en"] = new[] { "US", "GB" },
        ["hu"] = new[] { "HU" },
        ["de"] = new[] { "DE" },
        ["fr"] = new[] { "FR" },
        ["es"] = new[] { "ES" },
        ["pt"] = new[] { "PT", "BR" },
    };

    private readonly string _cachePath;
    private readonly ConcurrentDictionary<string, TitleInfo> _cache = new();
    private readonly SemaphoreSlim _saveLock = new(1, 1);

    public TmdbTitles(string dataDir)
    {
        _cachePath = Path.Combine(dataDir, "tmdb-titles.json.gz");
    }

    public string ApiBaseUrl { get; set; } = "https://api.themoviedb.org/3";

    public int Count => _cache.Count;

    public bool TryGet(string key, out TitleInfo info) => _cache.TryGetValue(key, out info!);

    public async Task LoadAsync(CancellationToken ct)
    {
        if (!File.Exists(_cachePath))
        {
            return;
        }

        try
        {
            await using var f = File.OpenRead(_cachePath);
            await using var gz = new GZipStream(f, CompressionMode.Decompress);
            var data = await JsonSerializer.DeserializeAsync<Dictionary<string, TitleInfo>>(gz, cancellationToken: ct).ConfigureAwait(false);
            foreach (var (k, v) in data ?? new())
            {
                _cache[k] = v;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            // A damaged cache only means refetching; start over.
            _cache.Clear();
        }
    }

    /// <summary>Writes the cache atomically. Saves never overlap.</summary>
    public async Task SaveAsync(CancellationToken ct)
    {
        await _saveLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
            var tmp = _cachePath + ".tmp";
            await using (var f = File.Create(tmp))
            await using (var gz = new GZipStream(f, CompressionLevel.Fastest))
            {
                await JsonSerializer.SerializeAsync(gz, new Dictionary<string, TitleInfo>(_cache), cancellationToken: ct).ConfigureAwait(false);
            }

            File.Move(tmp, _cachePath, overwrite: true);
        }
        finally
        {
            _saveLock.Release();
        }
    }

    /// <summary>
    /// Fetches titles for the entries that aren't cached yet, are older than
    /// <paramref name="maxAge"/> or were fetched for other languages, at most
    /// <paramref name="perSecond"/> requests a second. Titles no longer in
    /// <paramref name="entries"/> are dropped from the cache. A failed title is counted
    /// and retried next run; a rejected key stops the run (keeping what it got).
    /// </summary>
    public async Task FetchMissingAsync(HttpClient http, string apiKey, IReadOnlyList<string> languages, IReadOnlyCollection<ExportEntry> entries, TimeSpan maxAge, int perSecond, IProgress<double>? progress, ILogger logger, CancellationToken ct)
    {
        var langKey = string.Join(',', languages);
        var wanted = entries.Select(e => e.Key).ToHashSet();
        foreach (var key in _cache.Keys)
        {
            if (!wanted.Contains(key))
            {
                _cache.TryRemove(key, out _);
            }
        }

        var cutoff = DateTimeOffset.UtcNow.Add(-maxAge).ToUnixTimeSeconds();
        var todo = entries.Where(e => !_cache.TryGetValue(e.Key, out var i) || i.Fetched < cutoff || i.Languages != langKey).ToList();
        if (todo.Count == 0)
        {
            await SaveAsync(ct).ConfigureAwait(false); // the pruning above
            progress?.Report(100);
            return;
        }

        logger.LogInformation("JellySuggest: fetching translated titles for {Count} titles from TMDB", todo.Count);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var interval = TimeSpan.FromSeconds(1.0 / Math.Max(1, perSecond));
        var pace = new object();
        var nextSlot = DateTime.UtcNow;
        var done = 0;
        var failed = 0;
        string? fatal = null;
        var started = DateTime.UtcNow;

        async Task WaitForSlot(CancellationToken token)
        {
            // One shared schedule: each request gets the next free slot, so falling behind
            // never turns into a burst.
            DateTime slot;
            lock (pace)
            {
                var now = DateTime.UtcNow;
                slot = nextSlot > now ? nextSlot : now;
                nextSlot = slot + interval;
            }

            var wait = slot - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, token).ConfigureAwait(false);
            }
        }

        try
        {
            await Parallel.ForEachAsync(
                todo,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Min(16, Math.Max(1, perSecond)), CancellationToken = cts.Token },
                async (entry, token) =>
                {
                    try
                    {
                        var info = await FetchOneAsync(http, apiKey, languages, entry, WaitForSlot, token).ConfigureAwait(false);
                        info.Languages = langKey;
                        _cache[entry.Key] = info;
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        fatal ??= ex.Message;
                        await cts.CancelAsync().ConfigureAwait(false);
                        return;
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        Interlocked.Increment(ref failed); // retried next run
                    }

                    var n = Interlocked.Increment(ref done);
                    if (n % 500 == 0)
                    {
                        progress?.Report(100.0 * n / todo.Count);
                    }

                    if (n % 2000 == 0)
                    {
                        await SaveAsync(CancellationToken.None).ConfigureAwait(false);
                        logger.LogInformation("JellySuggest: TMDB titles {Done}/{Total} ({Failed} failed)", n, todo.Count, failed);
                    }
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (fatal is not null && !ct.IsCancellationRequested)
        {
            // stopped because the key was rejected; reported below
        }
        finally
        {
            // Keep what was fetched even when stopped or cancelled.
            await SaveAsync(CancellationToken.None).ConfigureAwait(false);
        }

        progress?.Report(100);
        if (fatal is not null)
        {
            throw new InvalidOperationException(fatal);
        }

        logger.LogInformation("JellySuggest: TMDB titles done, {Done} fetched, {Failed} failed, in {Elapsed}", done, failed, DateTime.UtcNow - started);
    }

    private async Task<TitleInfo> FetchOneAsync(HttpClient http, string apiKey, IReadOnlyList<string> languages, ExportEntry e, Func<CancellationToken, Task> waitForSlot, CancellationToken ct)
    {
        var url = $"{ApiBaseUrl}/{e.Kind}/{e.Id}?append_to_response=translations&language=en-US";
        for (var attempt = 0; ; attempt++)
        {
            await waitForSlot(ct).ConfigureAwait(false);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (apiKey.Length > 40)
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey); // v4 read access token
            }
            else
            {
                req.RequestUri = new Uri(url + "&api_key=" + Uri.EscapeDataString(apiKey)); // v3 API key
            }

            using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.TooManyRequests && attempt < 5)
            {
                var delay = resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(2);
                await Task.Delay(delay, ct).ConfigureAwait(false);
                continue;
            }

            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                return new TitleInfo { Fetched = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
            }

            if (resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                throw new UnauthorizedAccessException("TMDB rejected the API key (HTTP 401). Check it in the JellySuggest settings.");
            }

            resp.EnsureSuccessStatusCode();
            await using var body = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var detail = await JsonSerializer.DeserializeAsync<Detail>(body, cancellationToken: ct).ConfigureAwait(false)
                ?? throw new JsonException("empty TMDB response");
            return ToInfo(e.Kind, detail, languages);
        }
    }

    internal static TitleInfo ToInfo(string kind, Detail d, IReadOnlyList<string> languages)
    {
        var info = new TitleInfo { Fetched = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
        var date = kind == "tv" ? d.FirstAirDate : d.ReleaseDate;
        if (date is { Length: >= 4 } && int.TryParse(date.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var year))
        {
            info.Year = year;
        }

        foreach (var lang in languages)
        {
            string? best = null;
            var bestRank = int.MaxValue;
            foreach (var t in d.Translations?.Items ?? new())
            {
                if (!string.Equals(t.Language, lang, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var title = (kind == "tv" ? t.Data?.Name : t.Data?.Title)?.Trim();
                if (string.IsNullOrEmpty(title))
                {
                    continue;
                }

                var rank = Array.IndexOf(PreferredCountry.GetValueOrDefault(lang) ?? Array.Empty<string>(), t.Country);
                rank = rank < 0 ? 50 : rank;
                if (rank < bestRank)
                {
                    best = title;
                    bestRank = rank;
                }
            }

            if (best is null && lang == "en")
            {
                best = (kind == "tv" ? d.Name : d.Title)?.Trim(); // the en-US response is TMDB's English title
            }

            if (!string.IsNullOrEmpty(best))
            {
                info.Titles[lang] = best;
            }
        }

        return info;
    }

    internal sealed class Detail
    {
        [JsonPropertyName("title")] public string? Title { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("release_date")] public string? ReleaseDate { get; set; }
        [JsonPropertyName("first_air_date")] public string? FirstAirDate { get; set; }
        [JsonPropertyName("translations")] public TranslationList? Translations { get; set; }
    }

    internal sealed class TranslationList
    {
        [JsonPropertyName("translations")] public List<Translation> Items { get; set; } = new();
    }

    internal sealed class Translation
    {
        [JsonPropertyName("iso_3166_1")] public string? Country { get; set; }
        [JsonPropertyName("iso_639_1")] public string? Language { get; set; }
        [JsonPropertyName("data")] public TranslationData? Data { get; set; }
    }

    internal sealed class TranslationData
    {
        [JsonPropertyName("title")] public string? Title { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
    }
}
