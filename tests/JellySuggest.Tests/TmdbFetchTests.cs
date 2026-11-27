using System.Net;
using System.Text;
using Jellyfin.Plugin.JellySuggest.Tmdb;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace JellySuggest.Tests;

/// <summary>The translated-title fetcher against a fake TMDB API.</summary>
public class TmdbFetchTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jstest-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private sealed class FakeTmdb : HttpMessageHandler
    {
        public int Calls;
        public HttpStatusCode Status = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            var path = request.RequestUri!.AbsolutePath; // /3/movie/98
            if (Status != HttpStatusCode.OK)
            {
                return Task.FromResult(new HttpResponseMessage(Status));
            }

            if (path.EndsWith("/404", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            if (path.EndsWith("/500", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }

            var json = """{"title":"Gladiator","release_date":"2000-05-01","translations":{"translations":[{"iso_3166_1":"HU","iso_639_1":"hu","data":{"title":"Gladiátor"}}]}}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    private static List<ExportEntry> Entries(params long[] ids) => ids.Select(i => new ExportEntry("movie", i, "Original " + i, 10)).ToList();

    [Fact]
    public async Task FetchesCachesAndSkipsKnownTitles()
    {
        var fake = new FakeTmdb();
        var http = new HttpClient(fake);
        var titles = new TmdbTitles(_dir) { ApiBaseUrl = "http://tmdb.test/3" };
        await titles.FetchMissingAsync(http, "key", new[] { "en", "hu" }, Entries(98, 404, 500), TimeSpan.FromDays(1), 40, null, NullLogger.Instance, CancellationToken.None);

        Assert.True(titles.TryGet("m98", out var info));
        Assert.Equal("Gladiator", info.Titles["en"]);
        Assert.Equal("Gladiátor", info.Titles["hu"]);
        Assert.Equal(2000, info.Year);
        Assert.True(titles.TryGet("m404", out var gone)); // remembered as missing
        Assert.Empty(gone.Titles);
        Assert.False(titles.TryGet("m500", out _));      // failed: retried next time

        // A second run loads the saved cache and only retries the failed one.
        var again = new TmdbTitles(_dir) { ApiBaseUrl = "http://tmdb.test/3" };
        await again.LoadAsync(CancellationToken.None);
        var before = fake.Calls;
        await again.FetchMissingAsync(http, "key", new[] { "en", "hu" }, Entries(98, 404, 500), TimeSpan.FromDays(1), 40, null, NullLogger.Instance, CancellationToken.None);
        Assert.Equal(1, fake.Calls - before);

        // Changing the languages refetches; titles no longer wanted are dropped.
        before = fake.Calls;
        await again.FetchMissingAsync(http, "key", new[] { "en", "hu", "de" }, Entries(98), TimeSpan.FromDays(1), 40, null, NullLogger.Instance, CancellationToken.None);
        Assert.Equal(1, fake.Calls - before);
        Assert.False(again.TryGet("m404", out _));
    }

    [Fact]
    public async Task RejectedKeyStopsWithAClearMessage()
    {
        var fake = new FakeTmdb { Status = HttpStatusCode.Unauthorized };
        var titles = new TmdbTitles(_dir) { ApiBaseUrl = "http://tmdb.test/3" };
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            titles.FetchMissingAsync(new HttpClient(fake), "bad", new[] { "en" }, Entries(Enumerable.Range(1, 200).Select(i => (long)i).ToArray()), TimeSpan.FromDays(1), 40, null, NullLogger.Instance, CancellationToken.None));
        Assert.Contains("401", ex.Message);
        Assert.True(fake.Calls < 200); // stopped early
    }
}
