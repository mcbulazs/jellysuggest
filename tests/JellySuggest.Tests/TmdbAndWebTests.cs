using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.JellySuggest.Tmdb;
using Jellyfin.Plugin.JellySuggest.Web;
using Xunit;

namespace JellySuggest.Tests;

public class TmdbAndWebTests
{
    [Fact]
    public async Task ExportParsingFiltersAndNormalises()
    {
        var lines = string.Join('\n',
            """{"adult":false,"id":98,"original_title":"Gladiator","popularity":30.5,"video":false}""",
            """{"adult":false,"id":2,"original_title":"Obscure","popularity":0.2,"video":false}""",
            """{"adult":true,"id":3,"original_title":"Adult","popularity":50,"video":false}""",
            """{"adult":false,"id":4,"original_title":"Making-of","popularity":9,"video":true}""",
            "not json",
            "");
        var movies = await TmdbExport.ParseAsync(new MemoryStream(Encoding.UTF8.GetBytes(lines)), "movie", 0.5, CancellationToken.None);
        var m = Assert.Single(movies);
        Assert.Equal("m98", m.Key);
        Assert.Equal("Gladiator", m.OriginalTitle);

        var tv = await TmdbExport.ParseAsync(new MemoryStream(Encoding.UTF8.GetBytes("""{"id":1399,"original_name":"Game of Thrones","popularity":80}""")), "tv", 0.5, CancellationToken.None);
        Assert.Equal("t1399", Assert.Single(tv).Key);
    }

    [Fact]
    public void TranslationsPickPreferredCountryAndFallBackToEnglishTitle()
    {
        var json = """
        {"title":"The Lord of the Rings: The Fellowship of the Ring","release_date":"2001-12-18",
         "translations":{"translations":[
           {"iso_3166_1":"HU","iso_639_1":"hu","data":{"title":"A Gyűrűk Ura: A Gyűrű Szövetsége"}},
           {"iso_3166_1":"GB","iso_639_1":"en","data":{"title":""}},
           {"iso_3166_1":"DE","iso_639_1":"de","data":{"title":"Der Herr der Ringe: Die Gefährten"}}]}}
        """;
        var d = JsonSerializer.Deserialize<TmdbTitles.Detail>(json)!;
        var info = TmdbTitles.ToInfo("movie", d, new[] { "en", "hu" });
        Assert.Equal(2001, info.Year);
        Assert.Equal("The Lord of the Rings: The Fellowship of the Ring", info.Titles["en"]);
        Assert.Equal("A Gyűrűk Ura: A Gyűrű Szövetsége", info.Titles["hu"]);
        Assert.False(info.Titles.ContainsKey("de"));
    }

    [Fact]
    public void SeriesUseNameAndFirstAirDate()
    {
        var json = """{"name":"Game of Thrones","first_air_date":"2011-04-17","translations":{"translations":[{"iso_3166_1":"HU","iso_639_1":"hu","data":{"name":"Trónok harca"}}]}}""";
        var info = TmdbTitles.ToInfo("tv", JsonSerializer.Deserialize<TmdbTitles.Detail>(json)!, new[] { "en", "hu" });
        Assert.Equal(2011, info.Year);
        Assert.Equal("Game of Thrones", info.Titles["en"]);
        Assert.Equal("Trónok harca", info.Titles["hu"]);
    }

    [Theory]
    [InlineData("/web/index.html", true)]
    [InlineData("/web/", true)]
    [InlineData("/web", true)]
    [InlineData("/jellyfin/web/index.html", true)]
    [InlineData("/web/main.bundle.js", false)]
    [InlineData("/Items", false)]
    public void IndexRequestDetection(string path, bool expected) =>
        Assert.Equal(expected, ScriptInjectionStartupFilter.IsIndexRequest(path));

    [Fact]
    public void ScriptIsInjectedOnceBeforeBodyEnd()
    {
        const string tag = "<script plugin=\"JellySuggest\" src=\"../JellySuggest/client.js?v=1\" defer></script>";
        var html = ScriptInjectionStartupFilter.Inject("<html><body><div></div></body></html>", tag);
        Assert.Equal("<html><body><div></div>" + tag + "\n</body></html>", html);
        Assert.Equal(html, ScriptInjectionStartupFilter.Inject(html, tag));
        Assert.Equal("<p>no body</p>", ScriptInjectionStartupFilter.Inject("<p>no body</p>", tag));
    }
}
