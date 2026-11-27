using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.JellySuggest.Configuration;
using Jellyfin.Plugin.JellySuggest.Tmdb;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellySuggest.Search;

/// <summary>
/// Owns the live <see cref="TitleIndex"/>: TMDB titles (refreshed daily and kept on
/// disk) merged with the Jellyfin library (re-read shortly after the library changes).
/// </summary>
public sealed class TitleCatalog : IDisposable
{
    private const string SnapshotFile = "titles.json.gz";
    private static readonly TimeSpan TranslationMaxAge = TimeSpan.FromDays(120);
    private static readonly TimeSpan LibraryDebounce = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan VisibilityCacheTime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ExportTimeout = TimeSpan.FromMinutes(10);

    private readonly ILibraryManager _library;
    private readonly IUserManager _users;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ILogger<TitleCatalog> _logger;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly object _buildLock = new();
    private readonly Timer _libraryTimer;
    private readonly CancellationTokenSource _stopping = new();
    private readonly ConcurrentDictionary<Guid, (DateTime Until, HashSet<Guid> Ids)> _visible = new();

    private volatile TitleIndex _index = TitleIndex.Empty;
    private volatile List<TitleEntry> _base = new();
    private string _libraryFingerprint = string.Empty;
    private bool _refreshedThisRun;

    public TitleCatalog(ILibraryManager library, IUserManager users, IHttpClientFactory httpFactory, ILogger<TitleCatalog> logger)
    {
        _library = library;
        _users = users;
        _httpFactory = httpFactory;
        _logger = logger;
        _libraryTimer = new Timer(_ => RebuildSafely(force: false, afterRefresh: false), null, Timeout.Infinite, Timeout.Infinite);
    }

    public TitleIndex Index => _index;

    public DateTime? LastTmdbRefreshUtc { get; private set; }

    public string? LastError { get; private set; }

    public bool Refreshing { get; private set; }

    public int TmdbTitleCount => _base.Count;

    public int TranslatedCount { get; private set; }

    private static string DataDir => Plugin.Instance?.DataDir ?? Path.Combine(Path.GetTempPath(), "jellysuggest");

    /// <summary>Settings with out-of-range values pulled back to something safe.</summary>
    internal static (double MinPopularity, int TranslateTop, int Rate, List<string> Languages, string ApiKey) Limits(PluginConfiguration c) =>
        (
            Math.Max(0.1, double.IsFinite(c.MinPopularity) ? c.MinPopularity : 0.5), // 0 would mean over a million titles
            Math.Clamp(c.TranslateTop, 0, 200_000),
            Math.Clamp(c.TmdbRequestsPerSecond, 1, 40), // TMDB allows about 50 per second
            (c.TitleLanguages ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(l => l.ToLowerInvariant()).Where(l => l.Length is >= 2 and <= 3).Distinct().DefaultIfEmpty("en").ToList(),
            (c.TmdbApiKey ?? string.Empty).Trim());

    /// <summary>Suggestions for a signed-in user, respecting which library titles they can open.</summary>
    public IReadOnlyList<Suggestion> Search(string query, int limit, ClaimsPrincipal user)
    {
        var visible = VisibleItems(user);
        return _index.Search(query, limit, e => e.LibraryItemIds.Any(visible.Contains));
    }

    /// <summary>
    /// Library items the user can open (cached for a few minutes). If the user can't be
    /// identified, the set is empty: library titles then count as not theirs.
    /// </summary>
    private HashSet<Guid> VisibleItems(ClaimsPrincipal principal)
    {
        var claim = principal.FindFirst("Jellyfin-UserId")?.Value;
        if (!Guid.TryParse(claim, out var userId))
        {
            return new HashSet<Guid>();
        }

        if (_visible.TryGetValue(userId, out var cached) && cached.Until > DateTime.UtcNow)
        {
            return cached.Ids;
        }

        var user = _users.GetUserById(userId);
        if (user is null)
        {
            return new HashSet<Guid>();
        }

        var ids = _library.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Series },
            Recursive = true,
            IsVirtualItem = false,
        }).Select(i => i.Id).ToHashSet();
        _visible[userId] = (DateTime.UtcNow + VisibilityCacheTime, ids);
        return ids;
    }

    /// <summary>Loads the saved title list, starts watching the library, and fetches from TMDB if the list is missing or stale.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        _library.ItemAdded += OnLibraryChanged;
        _library.ItemRemoved += OnLibraryChanged;
        _library.ItemUpdated += OnLibraryChanged;

        var snapshot = Path.Combine(DataDir, SnapshotFile);
        try
        {
            if (File.Exists(snapshot))
            {
                await using var f = File.OpenRead(snapshot);
                await using var gz = new GZipStream(f, CompressionMode.Decompress);
                var loaded = await JsonSerializer.DeserializeAsync<List<TitleEntry>>(gz, cancellationToken: ct).ConfigureAwait(false) ?? new();
                lock (_buildLock)
                {
                    if (!_refreshedThisRun) // a refresh that finished meanwhile is newer
                    {
                        _base = loaded;
                        TranslatedCount = loaded.Count(e => e.Year > 0); // only translated titles have a year
                        LastTmdbRefreshUtc = File.GetLastWriteTimeUtc(snapshot);
                    }
                }

                _logger.LogInformation("JellySuggest: loaded {Count} titles from disk", loaded.Count);
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "JellySuggest: the saved title list couldn't be read; it will be downloaded again");
        }

        RebuildSafely(force: true, afterRefresh: true);

        if (_base.Count == 0 || LastTmdbRefreshUtc < DateTime.UtcNow.AddHours(-36))
        {
            try
            {
                await RefreshAsync(null, ct, waitIfRunning: false).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // already logged; the daily task will try again
            }
        }
    }

    /// <summary>
    /// Downloads TMDB's title lists (and translated titles, with an API key), saves them
    /// and rebuilds the index. With <paramref name="waitIfRunning"/> a second caller waits
    /// for the running refresh to finish and then runs again; otherwise it returns at once.
    /// </summary>
    public async Task RefreshAsync(IProgress<double>? progress, CancellationToken ct, bool waitIfRunning = true)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stopping.Token);
        ct = linked.Token;
        if (waitIfRunning)
        {
            await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
        }
        else if (!await _refreshLock.WaitAsync(0, ct).ConfigureAwait(false))
        {
            return;
        }

        Refreshing = true;
        try
        {
            var limits = Limits(Plugin.Instance?.Configuration ?? new PluginConfiguration());
            var http = _httpFactory.CreateClient("JellySuggest");
            http.Timeout = Timeout.InfiniteTimeSpan; // bounded per download below, including the body

            _logger.LogInformation("JellySuggest: downloading TMDB title lists");
            List<ExportEntry> movies, shows;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(ExportTimeout);
                movies = await TmdbExport.DownloadAsync(http, "movie", limits.MinPopularity, DateTime.UtcNow, timeout.Token).ConfigureAwait(false);
                progress?.Report(5);
                shows = await TmdbExport.DownloadAsync(http, "tv", limits.MinPopularity, DateTime.UtcNow, timeout.Token).ConfigureAwait(false);
                progress?.Report(10);
            }

            var all = movies.Concat(shows).OrderByDescending(e => e.Popularity).ToList();
            _logger.LogInformation("JellySuggest: {Movies} movies and {Shows} series above popularity {Min}", movies.Count, shows.Count, limits.MinPopularity);

            var titles = new TmdbTitles(DataDir);
            await titles.LoadAsync(ct).ConfigureAwait(false);
            string? translationError = null;
            if (limits.ApiKey.Length > 0 && limits.TranslateTop > 0)
            {
                // Top titles per kind, so series (scored far higher by TMDB) don't crowd out movies.
                var top = movies.OrderByDescending(e => e.Popularity).Take(limits.TranslateTop * 2 / 3).Concat(shows.OrderByDescending(e => e.Popularity).Take(limits.TranslateTop / 3)).ToList();
                var sub = new Progress<double>(p => progress?.Report(10 + (p * 0.85)));
                try
                {
                    var api = _httpFactory.CreateClient("JellySuggest");
                    api.Timeout = TimeSpan.FromSeconds(20);
                    await titles.FetchMissingAsync(api, limits.ApiKey, limits.Languages, top, TranslationMaxAge, limits.Rate, sub, _logger, ct).ConfigureAwait(false);
                }
                catch (InvalidOperationException ex)
                {
                    translationError = ex.Message; // keep going with what we have
                    _logger.LogWarning("JellySuggest: {Message}", ex.Message);
                }
            }

            var entries = new List<TitleEntry>(all.Count);
            var translated = 0;
            foreach (var e in all)
            {
                var entry = new TitleEntry { Key = e.Key, Kind = e.Kind, Popularity = Math.Round(e.Popularity, 3) };
                if (titles.TryGet(e.Key, out var info))
                {
                    foreach (var lang in limits.Languages)
                    {
                        if (info.Titles.TryGetValue(lang, out var t))
                        {
                            entry.Titles.Add(t);
                        }
                    }

                    entry.Year = info.Year;
                    if (info.Titles.Count > 0)
                    {
                        translated++;
                    }
                }

                entry.Titles.Add(e.OriginalTitle);
                entries.Add(entry);
            }

            Directory.CreateDirectory(DataDir);
            var snapshot = Path.Combine(DataDir, SnapshotFile);
            var tmp = snapshot + ".tmp";
            await using (var f = File.Create(tmp))
            await using (var gz = new GZipStream(f, CompressionLevel.Fastest))
            {
                await JsonSerializer.SerializeAsync(gz, entries, cancellationToken: ct).ConfigureAwait(false);
            }

            File.Move(tmp, snapshot, overwrite: true);
            lock (_buildLock)
            {
                _base = entries;
                _refreshedThisRun = true;
                TranslatedCount = translated;
                LastTmdbRefreshUtc = DateTime.UtcNow;
                LastError = translationError;
            }

            RebuildSafely(force: true, afterRefresh: true);
            progress?.Report(100);
            _logger.LogInformation("JellySuggest: title list ready, {Count} titles ({Translated} with translated names)", entries.Count, translated);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LastError = ex.Message;
            _logger.LogError(ex, "JellySuggest: title refresh failed; keeping the previous list");
            throw;
        }
        finally
        {
            Refreshing = false;
            _refreshLock.Release();
        }
    }

    private void OnLibraryChanged(object? sender, ItemChangeEventArgs e)
    {
        if (e.Item is Movie or Series)
        {
            _libraryTimer.Change(LibraryDebounce, Timeout.InfiniteTimeSpan);
        }
    }

    private void RebuildSafely(bool force, bool afterRefresh)
    {
        try
        {
            Rebuild(force, afterRefresh);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "JellySuggest: rebuilding the title index failed");
        }
    }

    /// <summary>
    /// Merges the TMDB titles with the library and swaps in a new index. Without
    /// <paramref name="force"/>, nothing happens if the library's titles haven't changed
    /// (most library events are metadata or image refreshes).
    /// </summary>
    internal void Rebuild(bool force, bool afterRefresh)
    {
        lock (_buildLock)
        {
            var started = DateTime.UtcNow;
            var items = _library.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Series },
                Recursive = true,
                IsVirtualItem = false,
            });

            var fingerprint = Fingerprint(items);
            if (!force && fingerprint == _libraryFingerprint)
            {
                return;
            }

            _libraryFingerprint = fingerprint;
            _visible.Clear(); // library changed: re-check who can see what

            var owned = new Dictionary<string, List<BaseItem>>();
            var unmatched = new List<BaseItem>();
            foreach (var item in items)
            {
                var tmdb = item.GetProviderId(MetadataProvider.Tmdb);
                if (string.IsNullOrWhiteSpace(tmdb))
                {
                    unmatched.Add(item);
                    continue;
                }

                var key = (item is Series ? "t" : "m") + tmdb.Trim();
                if (!owned.TryGetValue(key, out var list))
                {
                    owned[key] = list = new List<BaseItem>();
                }

                list.Add(item);
            }

            var merged = new List<TitleEntry>(_base.Count + unmatched.Count);
            foreach (var b in _base)
            {
                if (!owned.Remove(b.Key, out var libItems))
                {
                    merged.Add(b);
                    continue;
                }

                // A title you own: findable by the library's names too, and ranked first.
                var copy = new TitleEntry
                {
                    Key = b.Key,
                    Kind = b.Kind,
                    Year = b.Year,
                    Popularity = b.Popularity,
                    InLibrary = true,
                    Titles = new List<string>(b.Titles),
                    LibraryItemIds = libItems.Select(i => i.Id).ToArray(),
                };
                foreach (var li in libItems)
                {
                    copy.Titles.Insert(0, li.Name);
                    if (!string.IsNullOrWhiteSpace(li.OriginalTitle))
                    {
                        copy.Titles.Add(li.OriginalTitle);
                    }
                }

                merged.Add(copy);
            }

            // Owned titles not in the TMDB list (below the popularity cut, or no TMDB id).
            foreach (var li in owned.Values.SelectMany(v => v).Concat(unmatched))
            {
                var e = new TitleEntry
                {
                    Key = "j" + li.Id.ToString("N"),
                    Kind = li is Series ? "tv" : "movie",
                    Year = li.ProductionYear ?? 0,
                    InLibrary = true,
                    Titles = { li.Name },
                    LibraryItemIds = new[] { li.Id },
                };
                if (!string.IsNullOrWhiteSpace(li.OriginalTitle))
                {
                    e.Titles.Add(li.OriginalTitle);
                }

                merged.Add(e);
            }

            _index = TitleIndex.Build(merged);

            if (afterRefresh)
            {
                // Loading or downloading the full list leaves ~100 MB of garbage; give it back
                // to the system. This is a short full pause, so it only happens at startup and
                // after the daily refresh, never on library changes.
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            }

            _logger.LogInformation(
                "JellySuggest: index built with {Titles} titles ({Library} from your library) in {Ms} ms",
                _index.EntryCount,
                items.Count,
                (int)(DateTime.UtcNow - started).TotalMilliseconds);
        }
    }

    private static string Fingerprint(IEnumerable<BaseItem> items)
    {
        var sb = new StringBuilder();
        foreach (var i in items.OrderBy(i => i.Id))
        {
            sb.Append(i.Id.ToString("N")).Append('|').Append(i.Name).Append('|').Append(i.OriginalTitle).Append('|')
                .Append(i.GetProviderId(MetadataProvider.Tmdb)).Append('\n');
        }

        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    public void Dispose()
    {
        _stopping.Cancel();
        _library.ItemAdded -= OnLibraryChanged;
        _library.ItemRemoved -= OnLibraryChanged;
        _library.ItemUpdated -= OnLibraryChanged;
        _libraryTimer.Dispose();
        _stopping.Dispose();
    }
}
