namespace Functions.Curator.Rawg;

using System.Text.RegularExpressions;

public static class RawgMatcher
{
    public const int Ps4PlatformId = 18;
    public const int Ps5PlatformId = 187;
    public const double DefaultMatchThreshold = 0.45;
    private const int RegexTimeoutSeconds = 5;
    private const int PopularCharacterMinLength = 200;
    private const int PopularCharacterDivisor = 100;
    private const double ComparedTitleCount = 2.0;
    private const string StraightQuote = "'";
    private const string Hyphen = "-";

    private static readonly Regex TrademarkSigns = new("[™®©]", RegexOptions.None, RegexTimeout);
    private static readonly Regex Quotes = new("['’‘ʼ`]", RegexOptions.None, RegexTimeout);
    private static readonly Regex Dashes = new("[–—]", RegexOptions.None, RegexTimeout);

    private static TimeSpan RegexTimeout => TimeSpan.FromSeconds(RegexTimeoutSeconds);

    public static string Normalize(string title)
    {
        var normalized = TrademarkSigns.Replace(title, string.Empty);
        normalized = Quotes.Replace(normalized, StraightQuote);
        normalized = Dashes.Replace(normalized, Hyphen);
        var words = normalized.Split(default(char[]), StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words).ToLowerInvariant();
    }

    public static double Similarity(string a, string b)
    {
        var normalizedA = Normalize(a);
        var normalizedB = Normalize(b);
        var total = normalizedA.Length + normalizedB.Length;
        if (total == 0)
        {
            return 1.0;
        }

        var matches = MatchedCharacterCount(normalizedA, normalizedB);
        return ComparedTitleCount * matches / total;
    }

    public static RawgCandidate? FindBestMatch(
        string title,
        IReadOnlyList<RawgCandidate> candidates,
        double threshold = DefaultMatchThreshold)
    {
        RawgCandidate? best = null;
        var bestScore = 0.0;
        foreach (var candidate in candidates)
        {
            if (!candidate.PlatformIds.Contains(Ps4PlatformId) && !candidate.PlatformIds.Contains(Ps5PlatformId))
            {
                continue;
            }

            var score = Similarity(title, candidate.Name);
            if (score > bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }

        return best is null || bestScore < threshold ? null : best;
    }

    private static int MatchedCharacterCount(string a, string b)
    {
        var b2j = BuildIndex(b);
        var blocks = new List<int>();
        var pending = new Stack<(int ALo, int AHi, int BLo, int BHi)>();
        pending.Push((0, a.Length, 0, b.Length));
        while (pending.Count > 0)
        {
            var (aLo, aHi, bLo, bHi) = pending.Pop();
            var (i, j, k) = FindLongestMatch(a, b, b2j, aLo, aHi, bLo, bHi);
            if (k <= 0)
            {
                continue;
            }

            blocks.Add(k);
            if (aLo < i && bLo < j)
            {
                pending.Push((aLo, i, bLo, j));
            }

            if (i + k < aHi && j + k < bHi)
            {
                pending.Push((i + k, aHi, j + k, bHi));
            }
        }

        return blocks.Sum();
    }

    private static Dictionary<char, List<int>> BuildIndex(string b)
    {
        var b2j = new Dictionary<char, List<int>>();
        for (var i = 0; i < b.Length; i++)
        {
            if (!b2j.TryGetValue(b[i], out var indices))
            {
                indices = [];
                b2j[b[i]] = indices;
            }

            indices.Add(i);
        }

        if (b.Length < PopularCharacterMinLength)
        {
            return b2j;
        }

        var threshold = (b.Length / PopularCharacterDivisor) + 1;
        foreach (var popular in b2j.Where(pair => pair.Value.Count > threshold).Select(pair => pair.Key).ToList())
        {
            b2j.Remove(popular);
        }

        return b2j;
    }

    private static (int I, int J, int K) FindLongestMatch(
        string a,
        string b,
        Dictionary<char, List<int>> b2j,
        int aLo,
        int aHi,
        int bLo,
        int bHi)
    {
        var window = new MatchWindow(aLo, aHi, bLo, bHi);
        return ExtendMatch(a, b, window, LongestIndexedMatch(a, b2j, window));
    }

    private static (int I, int J, int K) LongestIndexedMatch(
        string a,
        Dictionary<char, List<int>> b2j,
        MatchWindow window)
    {
        var bestI = window.ALo;
        var bestJ = window.BLo;
        var bestSize = 0;
        var j2Len = new Dictionary<int, int>();
        for (var i = window.ALo; i < window.AHi; i++)
        {
            var newJ2Len = new Dictionary<int, int>();
            if (b2j.TryGetValue(a[i], out var indices))
            {
                foreach (var j in indices.SkipWhile(j => j < window.BLo).TakeWhile(j => j < window.BHi))
                {
                    var k = j2Len.GetValueOrDefault(j - 1) + 1;
                    newJ2Len[j] = k;
                    if (k > bestSize)
                    {
                        bestI = i - k + 1;
                        bestJ = j - k + 1;
                        bestSize = k;
                    }
                }
            }

            j2Len = newJ2Len;
        }

        return (bestI, bestJ, bestSize);
    }

    private static (int I, int J, int K) ExtendMatch(
        string a,
        string b,
        MatchWindow window,
        (int I, int J, int K) match)
    {
        var (bestI, bestJ, bestSize) = match;
        while (bestI > window.ALo && bestJ > window.BLo && a[bestI - 1] == b[bestJ - 1])
        {
            bestI--;
            bestJ--;
            bestSize++;
        }

        while (bestI + bestSize < window.AHi && bestJ + bestSize < window.BHi && a[bestI + bestSize] == b[bestJ + bestSize])
        {
            bestSize++;
        }

        return (bestI, bestJ, bestSize);
    }
}
