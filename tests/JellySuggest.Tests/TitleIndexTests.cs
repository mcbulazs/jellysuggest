using Jellyfin.Plugin.JellySuggest.Search;
using Xunit;

namespace JellySuggest.Tests;

public class TitleIndexTests
{
    private static TitleEntry E(string key, double pop, params string[] titles) =>
        new() { Key = key, Popularity = pop, Titles = titles.ToList() };

    // Popularity is ranked within the catalogue, so the test catalogue needs a realistic
    // tail: thousands of unremarkable titles between the hits and the obscure ones.
    private static IEnumerable<TitleEntry> Filler() =>
        Enumerable.Range(0, 5000).Select(i => E("m9" + i, 1 + ((i % 997) / 100.0), "Filler Title " + i));

    private static readonly TitleIndex Index = TitleIndex.Build(Filler().Concat(new[]
    {
        E("m98", 30, "Gladiator"),
        E("m558449", 25, "Gladiator II"),
        E("m1", 0.8, "GLAAD Media Awards"),
        E("m2", 0.6, "Glad"),
        E("m603", 40, "The Matrix", "Mátrix"),
        E("m120", 50, "The Lord of the Rings: The Fellowship of the Ring", "A Gyűrűk Ura: A Gyűrű Szövetsége"),
        E("t1399", 80, "Game of Thrones", "Trónok harca"),
        E("m10", 2, "The Gladiators"),
        E("m11", 1, "Glass Onion: A Knives Out Mystery"),
        // Popular titles that only match with a wrong first letter or as a loose prefix.
        E("t7", 300, "7de Laan"),
        E("m78", 60, "Blade Runner 2049"),
        E("t50", 45, "Matriarcas"),
    }));

    private static List<string> Labels(string q, int limit = 5) => Index.Search(q, limit).Select(s => s.Label).ToList();

    [Fact]
    public void TypoInShortWordStillFindsPopularTitle()
    {
        var labels = Labels("glaa");
        Assert.Equal("Gladiator", labels[0]);
        Assert.Equal("Gladiator II", labels[1]);
        Assert.Contains("GLAAD Media Awards", labels);
    }

    [Fact]
    public void PrefixRanksByPopularity()
    {
        var labels = Labels("glad");
        Assert.Equal(new[] { "Gladiator", "Gladiator II" }, labels.Take(2));
    }

    [Fact]
    public void ShortWordTyposInSecondLetterOrSwapped()
    {
        Assert.Equal("Gladiator", Labels("gald")[0]); // swapped 2nd and 3rd letters
        Assert.Equal("Gladiator", Labels("gkad")[0]); // wrong 2nd letter
        Assert.Contains("The Matrix", Labels("mtarix"));
    }

    [Fact]
    public void LeadingArticleDoesNotHideTheTitleStart()
    {
        var idx = TitleIndex.Build(new[]
        {
            new TitleEntry { Key = "m603", Kind = "movie", Popularity = 40, Titles = { "The Matrix" } },
            new TitleEntry { Key = "m9", Kind = "movie", Popularity = 40, Titles = { "Saving Mat" } },
        });
        Assert.Equal("The Matrix", idx.Search("mat", 5)[0].Label);
    }

    [Fact]
    public void SeriesPopularityDoesNotDrownOutMovies()
    {
        // TMDB scores series far higher than movies; ranks are compared per kind.
        var entries = new List<TitleEntry>();
        for (var i = 0; i < 300; i++)
        {
            entries.Add(new TitleEntry { Key = "t" + i, Kind = "tv", Popularity = 1000 - i, Titles = { "Show " + i } });
            entries.Add(new TitleEntry { Key = "m" + i, Kind = "movie", Popularity = 100 - (i * 0.1), Titles = { "Film " + i } });
        }

        entries.Add(new TitleEntry { Key = "t999", Kind = "tv", Popularity = 196, Titles = { "Markus Lanz" } });
        entries.Add(new TitleEntry { Key = "m603", Kind = "movie", Popularity = 99.5, Titles = { "The Matrix" } });
        var idx = TitleIndex.Build(entries);
        Assert.Equal("The Matrix", idx.Search("matr", 5)[0].Label); // exact prefix beats a 1-typo match
    }

    [Fact]
    public void HiddenLibraryTitlesAreNotOwnedAndLibraryOnlyOnesAreLeftOut()
    {
        var secret = Guid.NewGuid();
        var shared = Guid.NewGuid();
        var idx = TitleIndex.Build(new[]
        {
            new TitleEntry { Key = "m98", Popularity = 30, InLibrary = true, LibraryItemIds = new[] { secret }, Titles = { "Gladiator" } },
            new TitleEntry { Key = "j1", InLibrary = true, LibraryItemIds = new[] { secret }, Titles = { "Gladys Home Video" } },
            new TitleEntry { Key = "j2", InLibrary = true, LibraryItemIds = new[] { shared }, Titles = { "Glad Family Trip" } },
        });
        var visible = new HashSet<Guid> { shared };
        var results = idx.Search("glad", 10, e => e.LibraryItemIds.Any(visible.Contains));
        Assert.DoesNotContain(results, r => r.Label == "Gladys Home Video");
        Assert.False(results.Single(r => r.Label == "Gladiator").InLibrary);
        Assert.True(results.Single(r => r.Label == "Glad Family Trip").InLibrary);
    }

    [Fact]
    public void LoneSurrogateDoesNotThrow()
    {
        var q = new string('a', 99) + "\uD83D";
        Assert.NotNull(TextNormalizer.Normalize(q));
        Assert.Empty(Index.Search("\uD83D", 5));
    }

    [Fact]
    public void FirstLetterMustBeRight()
    {
        Assert.DoesNotContain("7de Laan", Labels("glaa", 10));
        Assert.DoesNotContain("Blade Runner 2049", Labels("glad", 10));
    }

    [Fact]
    public void WholeWordWithTypoBeatsLoosePrefix()
    {
        var labels = Labels("matrx");
        Assert.True(labels.IndexOf("The Matrix") < labels.IndexOf("Matriarcas"), string.Join(", ", labels));
    }

    [Fact]
    public void MissingLetterIsForgiven() => Assert.Equal("The Matrix", Labels("matrx")[0]);

    [Fact]
    public void SwappedLettersAreForgiven() => Assert.Equal("Gladiator", Labels("galdiator")[0]);

    [Fact]
    public void HungarianTitleWithoutAccentsReturnsTheHungarianLabel()
    {
        Assert.Equal("A Gyűrűk Ura: A Gyűrű Szövetsége", Labels("gyuruk ura")[0]);
        Assert.Equal("Trónok harca", Labels("tronok")[0]);
    }

    [Fact]
    public void SeveralWordsInAnyPosition() => Assert.Equal("The Lord of the Rings: The Fellowship of the Ring", Labels("lord rings")[0]);

    [Fact]
    public void ShortWordsNeedExactStart() => Assert.Empty(Labels("xq"));

    [Fact]
    public void BadLastWordIsDropped() => Assert.Equal("Game of Thrones", Labels("game of thrones zzzzzz")[0]);

    [Fact]
    public void LibraryTitlesComeFirst()
    {
        var idx = TitleIndex.Build(new[]
        {
            E("m98", 30, "Gladiator"),
            new TitleEntry { Key = "m10", Popularity = 2, InLibrary = true, Titles = { "The Gladiators" } },
        });
        var first = idx.Search("gladiat", 5)[0];
        Assert.Equal("The Gladiators", first.Label);
        Assert.True(first.InLibrary);
    }

    [Fact]
    public void DuplicateLabelsAreMerged()
    {
        var idx = TitleIndex.Build(new[] { E("m1", 5, "Dune"), E("m2", 3, "Dune") });
        Assert.Single(idx.Search("dune", 5));
    }

    [Fact]
    public void EmptyQueryAndEmptyIndex()
    {
        Assert.Empty(Labels("   "));
        Assert.Empty(TitleIndex.Empty.Search("glad", 5));
    }

    [Theory]
    [InlineData("glaa", "gladiator", 1, 1)]
    [InlineData("glad", "gladiator", 1, 0)]
    [InlineData("matrx", "matrix", 1, 1)]
    [InlineData("galdiator", "gladiator", 2, 1)]
    [InlineData("xyz", "gladiator", 1, 2)]
    public void PrefixDistance(string typed, string word, int max, int expected) =>
        Assert.Equal(expected, TitleIndex.PrefixDistance(typed, word, max));

    [Theory]
    [InlineData("matrx", "matrix", 1, 1)]
    [InlineData("matrx", "matriarcas", 1, 2)]
    [InlineData("glad", "gladiator", 1, 2)]
    public void WholeWordDistance(string typed, string word, int max, int expected) =>
        Assert.Equal(expected, TitleIndex.PrefixDistance(typed, word, max, wholeWord: true));

    [Theory]
    [InlineData("Mátrix", "matrix")]
    [InlineData("Ocean's Eleven", "oceans eleven")]
    [InlineData("Spider-Man: No Way Home", "spider man no way home")]
    [InlineData("Trónok harca", "tronok harca")]
    public void Normalize(string input, string expected) => Assert.Equal(expected, TextNormalizer.Normalize(input));
}
