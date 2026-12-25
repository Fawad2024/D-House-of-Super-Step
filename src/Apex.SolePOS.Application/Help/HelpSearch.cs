namespace Apex.SolePOS.Application.Help;

/// <summary>Finds help topics by the words typed. Works on the built-in topics only: nothing is looked up online.</summary>
public static class HelpSearch
{
    /// <summary>Words that say nothing about the topic ("how do I …").</summary>
    private static readonly HashSet<string> Ignored = new(StringComparer.Ordinal)
    {
        "how", "to", "do", "does", "i", "a", "an", "the", "of", "in", "on", "is", "it", "my", "can", "we", "you", "for", "and", "or", "what", "with",
        "kaise", "kya", "ka", "ki", "ke", "karna", "karen", "hai",
    };

    /// <summary>
    /// The topics that contain every word typed (a word matches the start of a word in the topic), or, when no topic has
    /// all of them, those with the most. Best match first: the title counts most, then the search words, then the text. An empty search gives every topic in order.
    /// </summary>
    /// <param name="extraText">More text of a topic that is searched too (the list of keyboard shortcuts).</param>
    public static IReadOnlyList<HelpArticle> Find(IReadOnlyList<HelpArticle> articles, string? query, Func<HelpArticle, string>? extraText = null)
    {
        ArgumentNullException.ThrowIfNull(articles);
        var typed = Words(query);
        var words = typed.Where(w => !Ignored.Contains(w)).ToList();
        if (words.Count == 0)
        {
            return articles;
        }

        var found = articles
            .Select((article, index) => (Article: article, Index: index, Result: Score(article, words, extraText?.Invoke(article))))
            .Where(x => x.Result.Matched > 0)
            .ToList();
        var most = found.Count == 0 ? 0 : found.Max(x => x.Result.Matched);
        return [.. found.Where(x => x.Result.Matched == most)
            .OrderByDescending(x => x.Result.Score).ThenBy(x => x.Index)
            .Select(x => x.Article)];
    }

    private static (int Matched, int Score) Score(HelpArticle article, List<string> words, string? extra)
    {
        var title = Words(article.Title);
        var keywords = Words(article.Keywords + " " + article.Category);
        var text = Words(string.Join(' ', [article.Summary, .. article.Steps, .. article.Notes, extra ?? string.Empty]));
        var (matched, total) = (0, 0);
        foreach (var word in words)
        {
            var score = (Matches(title, word) ? 20 : 0) + (Matches(keywords, word) ? 8 : 0) + (Matches(text, word) ? 2 : 0);
            matched += score > 0 ? 1 : 0;
            total += score;
        }

        return (matched, total);
    }

    /// <summary>"exchanges" finds "exchange" and "exch" finds it too.</summary>
    private static bool Matches(List<string> words, string typed)
    {
        var single = typed.Length > 3 && typed.EndsWith('s') ? typed[..^1] : typed;
        return words.Any(w => w.StartsWith(typed, StringComparison.Ordinal) || w.StartsWith(single, StringComparison.Ordinal));
    }

    private static List<string> Words(string? text) =>
        [.. (text ?? string.Empty).ToLowerInvariant()
            .Split([.. " \t\r\n.,;:!?()/\\\"'*+-–—…|&"], StringSplitOptions.RemoveEmptyEntries)];
}
