using System;
using System.Collections.Generic;

namespace Site.Search;

/// <summary>
/// The docs search: every section of every guide (the site generator writes them to <c>/search-index.txt</c>, one
/// per line: url, page, heading and text, separated by tabs), matched against the words of a query.
/// </summary>
/// <remarks>
/// ASCII-only case folding and matching on purpose, like <see cref="Code.Highlighter"/>: the Unicode-aware string APIs
/// pull large tables into the Wasm. The docs are English, so it finds what people type.
/// </remarks>
public sealed class SearchIndex
{
    public const string Path = "/search-index.txt";

    private readonly Entry[] entries;

    private SearchIndex(Entry[] entries) => this.entries = entries;

    public int Count => entries.Length;

    public static SearchIndex Parse(string text)
    {
        var list = new List<Entry>();
        foreach (var line in text.Split('\n'))
        {
            var fields = line.Split('\t');
            if (fields.Length == 4)
            {
                list.Add(new Entry(fields[0], fields[1], fields[2], fields[3]));
            }
        }

        return new SearchIndex(list.ToArray());
    }

    /// <summary>The best matches for <paramref name="query"/>: sections that contain every word of it, best first.</summary>
    public Hit[] Find(string query, int max = 12)
    {
        var terms = Terms(query);
        if (terms.Count == 0)
        {
            return Array.Empty<Hit>();
        }

        var whole = Lower(query.Trim());
        var found = new List<Scored>();
        for (var e = 0; e < entries.Length; e++)
        {
            var entry = entries[e];
            var score = 0;
            foreach (var term in terms)
            {
                var s = 0;
                var inPage = IndexOf(entry.PageKey, term, 0);
                if (inPage == 0) s += 12;
                else if (inPage > 0) s += 8;
                var inHeading = IndexOf(entry.HeadingKey, term, 0);
                if (inHeading == 0) s += 10;
                else if (inHeading > 0) s += 6;
                if (IndexOf(entry.TextKey, term, 0) >= 0) s += 1;
                if (s == 0)
                {
                    score = 0;
                    break;
                }

                score += s;
            }

            if (score == 0)
            {
                continue;
            }

            if (terms.Count > 1 && (IndexOf(entry.HeadingKey, whole, 0) >= 0 || IndexOf(entry.PageKey, whole, 0) >= 0))
            {
                score += 10;
            }

            // A page's own entry (its introduction) ranks above its sections for the same score.
            if (entry.Heading.Length == 0)
            {
                score += 2;
            }

            found.Add(new Scored(score, e, entry));
        }

        found.Sort(static (a, b) => a.Score != b.Score ? b.Score - a.Score : a.Order - b.Order);
        var hits = new Hit[Math.Min(max, found.Count)];
        for (var i = 0; i < hits.Length; i++)
        {
            var entry = found[i].Entry;
            hits[i] = new Hit(entry.Url, entry.Page, entry.Heading, Snippet(entry, terms[0]));
        }

        return hits;
    }

    // Up to ~140 characters of the text around the first match, on word boundaries.
    private static string Snippet(Entry entry, string term)
    {
        var text = entry.Text;
        var at = IndexOf(entry.TextKey, term, 0);
        if (at < 0)
        {
            at = 0;
        }

        var start = Math.Max(0, at - 50);
        while (start > 0 && text[start - 1] != ' ')
        {
            start--;
        }

        var end = Math.Min(text.Length, start + 140);
        while (end < text.Length && text[end] != ' ')
        {
            end++;
        }

        return (start > 0 ? "…" : "") + text.Substring(start, end - start) + (end < text.Length ? "…" : "");
    }

    internal static List<string> Terms(string query)
    {
        var terms = new List<string>();
        foreach (var word in Lower(query).Split(' '))
        {
            if (word.Length > 0 && !terms.Contains(word))
            {
                terms.Add(word);
            }
        }

        return terms;
    }

    internal static string Lower(string s)
    {
        var chars = s.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            if (c >= 'A' && c <= 'Z')
            {
                chars[i] = (char)(c + 32);
            }
            else if (c == '\t' || c == '\n' || c == '\r')
            {
                chars[i] = ' ';
            }
        }

        return new string(chars);
    }

    internal static int IndexOf(string s, string value, int from)
    {
        if (value.Length == 0)
        {
            return from;
        }

        var first = value[0];
        for (var i = from; i <= s.Length - value.Length; i++)
        {
            if (s[i] != first)
            {
                continue;
            }

            var k = 1;
            while (k < value.Length && s[i + k] == value[k])
            {
                k++;
            }

            if (k == value.Length)
            {
                return i;
            }
        }

        return -1;
    }

    private readonly struct Scored(int score, int order, Entry entry)
    {
        public int Score { get; } = score;
        public int Order { get; } = order;
        public Entry Entry { get; } = entry;
    }

    private sealed class Entry(string url, string page, string heading, string text)
    {
        public string Url { get; } = url;
        public string Page { get; } = page;
        public string Heading { get; } = heading;
        public string Text { get; } = text;
        public string PageKey { get; } = Lower(page);
        public string HeadingKey { get; } = Lower(heading);
        public string TextKey { get; } = Lower(text);
    }
}

/// <summary>A search result: a guide or one of its sections.</summary>
public sealed class Hit(string url, string page, string heading, string snippet)
{
    public string Url { get; } = url;
    public string Page { get; } = page;
    public string Heading { get; } = heading;
    public string Snippet { get; } = snippet;
}
