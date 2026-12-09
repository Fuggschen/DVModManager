using System.Text;
using System.Text.RegularExpressions;

namespace DVModManager.Helpers;

/// <summary>
/// Search box query with a small, Google-like syntax:
/// <list type="bullet">
/// <item>Words separated by spaces must all match.</item>
/// <item><c>OR</c> or <c>|</c> between two terms lets either match. It binds tighter than the
/// spaces, so <c>coal OR oil tanker</c> means (coal or oil) and tanker.</item>
/// <item><c>-word</c> excludes mods that match the word.</item>
/// <item><c>"words"</c> matches whole words only, in that order.</item>
/// <item><c>*</c> inside a term matches any text.</item>
/// </list>
/// Plain words match anywhere inside a field, ignoring case. A term matches if any one field
/// matches it, so a phrase never spans two fields.
/// </summary>
public sealed class ModSearchQuery
{
    private sealed record Term(Regex Pattern, bool Negated)
    {
        public bool Matches(IReadOnlyList<string?> fields) =>
            fields.Any(f => !string.IsNullOrEmpty(f) && Pattern.IsMatch(f)) != Negated;
    }

    // Every clause must match; a clause matches if any of its terms does.
    private readonly List<List<Term>> _clauses;

    private ModSearchQuery(List<List<Term>> clauses) => _clauses = clauses;

    public static readonly ModSearchQuery Empty = new([]);

    public bool IsEmpty => _clauses.Count == 0;

    public bool Matches(params string?[] fields) =>
        _clauses.All(clause => clause.Any(term => term.Matches(fields)));

    public static ModSearchQuery Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Empty;

        var clauses = new List<List<Term>>();
        var pendingOr = false;
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '|')
            {
                pendingOr = clauses.Count > 0;
                i++;
                continue;
            }

            bool negated = false;
            if (c == '-' && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]))
            {
                negated = true;
                i++;
            }

            string value;
            bool quoted = text[i] == '"';
            if (quoted)
            {
                // An unclosed quote runs to the end of the text
                int close = text.IndexOf('"', i + 1);
                int end = close < 0 ? text.Length : close;
                value = text[(i + 1)..end];
                i = close < 0 ? text.Length : close + 1;
            }
            else
            {
                int start = i;
                while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != '"' && text[i] != '|')
                    i++;
                value = text[start..i];
                if (!negated && value == "OR")
                {
                    pendingOr = clauses.Count > 0;
                    continue;
                }
            }

            var pattern = BuildPattern(value, quoted);
            if (pattern == null) continue;

            var term = new Term(pattern, negated);
            if (pendingOr) clauses[^1].Add(term);
            else clauses.Add([term]);
            pendingOr = false;
        }

        return clauses.Count == 0 ? Empty : new ModSearchQuery(clauses);
    }

    private static Regex? BuildPattern(string value, bool wholeWords)
    {
        var words = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return null;

        var sb = new StringBuilder();
        if (wholeWords) sb.Append(@"(?<!\w)");
        for (int w = 0; w < words.Length; w++)
        {
            if (w > 0) sb.Append(@"\s+");
            sb.Append(string.Join(".*?", words[w].Split('*').Select(Regex.Escape)));
        }
        if (wholeWords) sb.Append(@"(?!\w)");

        return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
