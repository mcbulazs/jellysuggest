namespace Jellyfin.Plugin.JellySuggest.Search;

/// <summary>
/// An immutable, in-memory, typo-tolerant index of titles.
///
/// Every word typed is matched as the start of a word in a title ("glad" finds
/// "Gladiator"), in any order, with typos allowed by word length: none up to 3 letters,
/// one from 4, two from 8 ("glaa" still finds "Gladiator"). The first letter has to be
/// right. Results are ranked by: in the viewer's library, popularity (as a rank within
/// movies or within series, since TMDB scores series much higher), typos, the title
/// starting with what was typed (ignoring "The", "A"...), and whole words. One build
/// serves many searches from many threads.
/// </summary>
public sealed class TitleIndex
{
    // Scoring. Popularity is 10·log10(titles of that kind / rank): the most popular title
    // scores ~54, the 300th ~29, the 100,000th ~3. A typo costs 15, so a very popular
    // title with one typo ("glaa" → Gladiator) still beats an obscure exact match
    // ("GLAAD Awards"), but not a well-known exact one ("matr" → The Matrix, not Markus Lanz).
    private const double TypoPenalty = 15;
    private const double PopularityWeight = 10;
    private const double LibraryBonus = 25;
    private const double TitleStartBonus = 8;
    private const double WholeWordBonus = 5;
    private const double ExtraWordPenalty = 0.3;
    private const int MaxDriverVariants = 60000;

    // Leading words that don't count as the title's start ("The Matrix" starts with "matrix").
    private static readonly HashSet<string> Articles = new(StringComparer.Ordinal)
    {
        "the", "a", "an", "az", "der", "die", "das", "le", "la", "les", "l", "el", "los", "las", "il", "lo", "gli", "i", "de", "het", "een",
    };

    private readonly TitleEntry[] _entries;
    private readonly double[] _popularityScore;
    private readonly string[] _variantText;
    private readonly int[] _variantEntry;
    private readonly int[][] _variantTokens;
    private readonly int[] _variantStart;   // index into _variantTokens[v] of the first non-article word
    private readonly string[] _tokens;      // sorted, ordinal
    private readonly int[][] _postings;     // token → variant ids, ascending (= most relevant first)

    public static TitleIndex Empty { get; } = Build(Array.Empty<TitleEntry>());

    public int EntryCount => _entries.Length;

    public int VariantCount => _variantText.Length;

    private TitleIndex(TitleEntry[] entries, double[] popularityScore, string[] variantText, int[] variantEntry, int[][] variantTokens, int[] variantStart, string[] tokens, int[][] postings)
    {
        _entries = entries;
        _popularityScore = popularityScore;
        _variantText = variantText;
        _variantEntry = variantEntry;
        _variantTokens = variantTokens;
        _variantStart = variantStart;
        _tokens = tokens;
        _postings = postings;
    }

    /// <summary>Builds an index. Entries are ordered library first, then by popularity rank.</summary>
    public static TitleIndex Build(IEnumerable<TitleEntry> source)
    {
        var all = source.Where(e => e.Titles.Count > 0).ToList();

        // Popularity as a rank within its kind, so series (whose TMDB scores run far
        // higher) don't drown out movies.
        var popScore = new Dictionary<TitleEntry, double>(ReferenceEqualityComparer.Instance);
        foreach (var kind in all.GroupBy(e => e.Kind))
        {
            var ranked = kind.Where(e => e.Popularity > 0).OrderByDescending(e => e.Popularity).ToList();
            for (var r = 0; r < ranked.Count; r++)
            {
                popScore[ranked[r]] = PopularityWeight * Math.Log10(Math.Max(1.0, (double)Math.Max(ranked.Count, 1000) / (r + 1)));
            }
        }

        var entries = all
            .OrderByDescending(e => e.InLibrary)
            .ThenByDescending(e => popScore.GetValueOrDefault(e))
            .ToArray();
        var popularity = entries.Select(e => popScore.GetValueOrDefault(e)).ToArray();

        var variantText = new List<string>();
        var variantEntry = new List<int>();
        var variantWords = new List<string[]>();
        for (var i = 0; i < entries.Length; i++)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var title in entries[i].Titles)
            {
                if (string.IsNullOrWhiteSpace(title))
                {
                    continue;
                }

                var words = TextNormalizer.Tokenize(title);
                if (words.Length == 0 || !seen.Add(string.Join(' ', words)))
                {
                    continue; // same title after normalising (e.g. only accents differ)
                }

                variantText.Add(title.Trim());
                variantEntry.Add(i);
                variantWords.Add(words);
            }
        }

        var tokens = variantWords.SelectMany(w => w).Distinct(StringComparer.Ordinal).ToArray();
        Array.Sort(tokens, StringComparer.Ordinal);
        var tokenId = new Dictionary<string, int>(tokens.Length, StringComparer.Ordinal);
        for (var t = 0; t < tokens.Length; t++)
        {
            tokenId[tokens[t]] = t;
        }

        var postingLists = new List<int>[tokens.Length];
        var variantTokens = new int[variantWords.Count][];
        var variantStart = new int[variantWords.Count];
        for (var v = 0; v < variantWords.Count; v++)
        {
            var words = variantWords[v];
            var ids = new int[words.Length];
            for (var w = 0; w < ids.Length; w++)
            {
                var id = tokenId[words[w]];
                ids[w] = id;
                var list = postingLists[id] ??= new List<int>(2);
                if (list.Count == 0 || list[^1] != v)
                {
                    list.Add(v);
                }
            }

            var start = 0;
            while (start < words.Length - 1 && Articles.Contains(words[start]))
            {
                start++;
            }

            variantTokens[v] = ids;
            variantStart[v] = start;
        }

        var postings = postingLists.Select(l => l?.ToArray() ?? Array.Empty<int>()).ToArray();
        return new TitleIndex(entries, popularity, variantText.ToArray(), variantEntry.ToArray(), variantTokens, variantStart, tokens, postings);
    }

    /// <summary>Allowed typos for a typed word of this length.</summary>
    internal static int MaxTypos(int length) => length >= 8 ? 2 : length >= 4 ? 1 : 0;

    /// <summary>
    /// Suggestions for <paramref name="query"/>. <paramref name="canSee"/> says whether the
    /// viewer can open a library title (by its Jellyfin item ids); titles they can't are
    /// treated as not owned, and library-only titles they can't see are left out.
    /// </summary>
    public IReadOnlyList<Suggestion> Search(string? query, int limit, Func<TitleEntry, bool>? canSee = null)
    {
        var words = TextNormalizer.Tokenize(query);
        if (words.Length == 0 || limit <= 0 || _entries.Length == 0)
        {
            return Array.Empty<Suggestion>();
        }

        if (words.Length > 8)
        {
            words = words[..8];
        }

        // Which title words each typed word can stand for. A typed word that matches
        // nothing at all is dropped (probably a bad typo) as long as something is left.
        var matches = new List<WordMatch>();
        for (var i = 0; i < words.Length; i++)
        {
            var m = MatchToken(words[i]);
            if (m.Count > 0)
            {
                matches.Add(new WordMatch(words[i], i == 0, m));
            }
        }

        if (matches.Count == 0)
        {
            return Array.Empty<Suggestion>();
        }

        var results = Collect(matches, words.Length, limit, canSee);
        if (results.Count == 0 && matches.Count > 1)
        {
            // Nothing has all the words: try again without the last one.
            matches.RemoveAt(matches.Count - 1);
            results = Collect(matches, words.Length, limit, canSee);
        }

        return results;
    }

    private sealed record WordMatch(string Word, bool IsFirstTyped, Dictionary<int, Match> Tokens);

    /// <summary>How a typed word matches one title word.</summary>
    internal readonly record struct Match(int Distance, bool WholeWord);

    private List<Suggestion> Collect(List<WordMatch> matches, int typedWords, int limit, Func<TitleEntry, bool>? canSee)
    {
        // Drive the search from the rarest typed word; check the others per title.
        var driver = 0;
        long driverSize = long.MaxValue;
        for (var i = 0; i < matches.Count; i++)
        {
            long size = 0;
            foreach (var tok in matches[i].Tokens.Keys)
            {
                size += _postings[tok].Length;
            }

            if (size < driverSize)
            {
                driverSize = size;
                driver = i;
            }
        }

        // Candidates arrive in variant order: library titles first, then by popularity, and
        // all names of one title next to each other. So titles can be finished one at a
        // time, and once even a perfect match further down couldn't reach the top results,
        // the rest can be skipped.
        //
        // Per title: rank by its best-scoring name, but label it with the name that needed
        // the fewest typos, preferring the main (first) name on a tie, so "matrx" shows
        // "The Matrix" rather than "Mátrix".
        var keep = limit * 3; // extra room for duplicate labels
        var heap = new PriorityQueue<int, (double Score, int Entry)>(keep + 1, TopComparer.Instance);
        var best = new Dictionary<int, (double Score, int Variant, int Typos, bool Owned)>();
        var maxBonus = (WholeWordBonus * matches.Count) + TitleStartBonus;
        var current = -1;
        (double Score, int Variant, int Typos, bool Owned) cur = default;
        var haveCurrent = false;

        void Finish()
        {
            if (!haveCurrent)
            {
                return;
            }

            best[current] = cur;
            heap.Enqueue(current, (cur.Score, current));
            if (heap.Count > keep)
            {
                heap.Dequeue();
            }

            haveCurrent = false;
        }

        foreach (var v in DriverCandidates(matches[driver]))
        {
            var e = _variantEntry[v];
            if (e != current)
            {
                Finish();
                current = e;
                if (heap.Count >= keep && !_entries[e].InLibrary
                    && _popularityScore[e] + maxBonus < PeekScore(heap))
                {
                    break; // nothing less popular can make it into the top results
                }
            }

            var entry = _entries[e];
            var owned = entry.InLibrary;
            if (owned && canSee is not null && !canSee(entry))
            {
                if (entry.Key.StartsWith('j'))
                {
                    continue; // only known from a library this viewer can't open
                }

                owned = false;
            }

            var (score, typos) = Score(v, e, owned, matches, typedWords);
            if (double.IsNegativeInfinity(score))
            {
                continue;
            }

            if (!haveCurrent)
            {
                cur = (score, v, typos, owned);
                haveCurrent = true;
                continue;
            }

            var label = typos < cur.Typos || (typos == cur.Typos && v < cur.Variant) ? v : cur.Variant;
            cur = (Math.Max(score, cur.Score), label, Math.Min(typos, cur.Typos), owned);
        }

        Finish();
        var bestPerEntry = best;

        var ordered = new List<(double Score, int Entry)>(heap.Count);
        while (heap.TryDequeue(out var e, out var p))
        {
            ordered.Add(p);
        }

        ordered.Reverse(); // best first

        var results = new List<Suggestion>(limit);
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, e) in ordered)
        {
            var b = bestPerEntry[e];
            var label = _variantText[b.Variant];
            if (!labels.Add(label))
            {
                continue; // two titles with the same name: clicking either searches the same text
            }

            var entry = _entries[e];
            results.Add(new Suggestion(label, entry.Kind, entry.Year, b.Owned));
            if (results.Count >= limit)
            {
                break;
            }
        }

        return results;
    }

    private static double PeekScore(PriorityQueue<int, (double Score, int Entry)> heap) =>
        heap.TryPeek(out _, out var p) ? p.Score : double.NegativeInfinity;

    /// <summary>Orders the heap so the worst result is dequeued first (lower score, then later entry).</summary>
    private sealed class TopComparer : IComparer<(double Score, int Entry)>
    {
        public static readonly TopComparer Instance = new();

        public int Compare((double Score, int Entry) x, (double Score, int Entry) y)
        {
            var c = x.Score.CompareTo(y.Score);
            return c != 0 ? c : y.Entry.CompareTo(x.Entry);
        }
    }

    /// <summary>
    /// The driver word's titles in variant order (most relevant first) across all its
    /// matching words, capped so a two-letter query can't scan the whole catalogue.
    /// </summary>
    private IEnumerable<int> DriverCandidates(WordMatch driver)
    {
        var lists = driver.Tokens.Keys.Select(t => _postings[t]).Where(p => p.Length > 0).ToList();
        if (lists.Count == 1)
        {
            foreach (var v in lists[0])
            {
                yield return v;
            }

            yield break;
        }

        // k-way merge of the ascending posting lists.
        var pq = new PriorityQueue<(int List, int Pos), int>(lists.Count);
        for (var i = 0; i < lists.Count; i++)
        {
            pq.Enqueue((i, 0), lists[i][0]);
        }

        var last = -1;
        var count = 0;
        while (count < MaxDriverVariants && pq.TryDequeue(out var at, out var v))
        {
            if (v != last)
            {
                last = v;
                count++;
                yield return v;
            }

            if (at.Pos + 1 < lists[at.List].Length)
            {
                pq.Enqueue((at.List, at.Pos + 1), lists[at.List][at.Pos + 1]);
            }
        }
    }

    private (double Score, int Typos) Score(int variant, int entryIndex, bool owned, List<WordMatch> matches, int typedWords)
    {
        var vtokens = _variantTokens[variant];
        var typos = 0;
        var wholeWords = 0;
        var startsWithFirst = false;
        for (var i = 0; i < matches.Count; i++)
        {
            var best = int.MaxValue;
            var whole = false;
            for (var w = 0; w < vtokens.Length; w++)
            {
                if (matches[i].Tokens.TryGetValue(vtokens[w], out var m) && (m.Distance < best || (m.Distance == best && m.WholeWord)))
                {
                    whole = m.WholeWord;
                    best = m.Distance;
                }
            }

            if (best == int.MaxValue)
            {
                return (double.NegativeInfinity, 0); // this title lacks one of the typed words
            }

            typos += best;
            if (whole)
            {
                wholeWords++;
            }

            if (matches[i].IsFirstTyped && vtokens.Length > 0 && matches[i].Tokens.ContainsKey(vtokens[_variantStart[variant]]))
            {
                startsWithFirst = true;
            }
        }

        var score = -TypoPenalty * typos
            + _popularityScore[entryIndex]
            + WholeWordBonus * wholeWords
            - ExtraWordPenalty * Math.Min(10, Math.Max(0, vtokens.Length - typedWords));
        if (owned)
        {
            score += LibraryBonus;
        }

        if (startsWithFirst)
        {
            score += TitleStartBonus;
        }

        return (score, typos);
    }

    /// <summary>
    /// Title words a typed word can stand for, with the typos needed. Typo matches must
    /// keep the first letter: people rarely mistype it, and without this rule "glad"
    /// would suggest "Blade Runner". Every title word with that first letter is checked,
    /// so a wrong second letter or swapped letters ("gald", "mrat") are still found.
    /// </summary>
    private Dictionary<int, Match> MatchToken(string word)
    {
        var result = new Dictionary<int, Match>();
        var maxTypos = MaxTypos(word.Length);

        // Exact prefix: every title word that starts with what was typed.
        var lo = LowerBound(word);
        for (var t = lo; t < _tokens.Length && _tokens[t].StartsWith(word, StringComparison.Ordinal); t++)
        {
            result[t] = new Match(0, _tokens[t].Length == word.Length);
        }

        if (maxTypos == 0)
        {
            return result;
        }

        // The words starting with the same letter are one contiguous range of the sorted list.
        var first = word[..1];
        var from = LowerBound(first);
        var to = char.IsHighSurrogate(word[0]) || word[0] == char.MaxValue ? _tokens.Length : LowerBound(((char)(word[0] + 1)).ToString());
        var minLength = word.Length - maxTypos;
        for (var t = from; t < to; t++)
        {
            var token = _tokens[t];
            if (token.Length < minLength || result.ContainsKey(t))
            {
                continue;
            }

            var d = PrefixDistance(word, token, maxTypos);
            if (d <= maxTypos)
            {
                // "matrx" is the whole word "matrix" with one typo, not just its start.
                var whole = Math.Abs(token.Length - word.Length) <= maxTypos && PrefixDistance(word, token, maxTypos, wholeWord: true) <= maxTypos;
                result[t] = new Match(d, whole);
            }
        }

        return result;
    }

    private int LowerBound(string prefix)
    {
        int lo = 0, hi = _tokens.Length;
        while (lo < hi)
        {
            var mid = (lo + hi) >>> 1;
            if (string.CompareOrdinal(_tokens[mid], prefix) < 0)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    /// <summary>
    /// Fewest typos (insertions, deletions, substitutions, swapped neighbours) to turn
    /// <paramref name="typed"/> into the start of <paramref name="word"/> (or the whole
    /// word with <paramref name="wholeWord"/>). Returns max+1 when it's more than
    /// <paramref name="max"/>.
    /// </summary>
    internal static int PrefixDistance(string typed, string word, int max, bool wholeWord = false)
    {
        var n = typed.Length;
        var m = wholeWord ? word.Length : Math.Min(word.Length, n + max);
        if (n == 0)
        {
            return 0;
        }

        // d[i, j]: typos between typed[..i] and word[..j]; three rows for the swap rule.
        Span<int> buffer = stackalloc int[3 * (m + 1)];
        var prev2 = buffer[..(m + 1)];
        var prev = buffer.Slice(m + 1, m + 1);
        var cur = buffer.Slice(2 * (m + 1), m + 1);
        for (var j = 0; j <= m; j++)
        {
            prev[j] = j;
        }

        for (var i = 1; i <= n; i++)
        {
            cur[0] = i;
            var rowMin = cur[0];
            for (var j = 1; j <= m; j++)
            {
                var cost = typed[i - 1] == word[j - 1] ? 0 : 1;
                var v = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + cost);
                if (i > 1 && j > 1 && typed[i - 1] == word[j - 2] && typed[i - 2] == word[j - 1])
                {
                    v = Math.Min(v, prev2[j - 2] + 1);
                }

                cur[j] = v;
                rowMin = Math.Min(rowMin, v);
            }

            if (rowMin > max)
            {
                return max + 1;
            }

            var tmp = prev2;
            prev2 = prev;
            prev = cur;
            cur = tmp;
        }

        if (wholeWord)
        {
            return Math.Min(prev[m], max + 1);
        }

        // Best match of the whole typed word against any start of the title word
        // whose length is within the allowed typos.
        var best = max + 1;
        for (var j = Math.Max(0, n - max); j <= m; j++)
        {
            best = Math.Min(best, prev[j]);
        }

        return best;
    }
}
