using System.Text.RegularExpressions;

namespace AGENTSflow.Dashboard.Api.Providers;

/// <summary>
/// Sanitizes active occurrences of the ONLY strictly prohibited model (<c>Claude Fable 5.2</c>)
/// while preserving explicit prohibition notices. Permitted active Gemini models and aliases
/// (<c>Gemini 4 Carbon</c> <c>P3</c>, <c>Gemini 4 Neon</c> <c>P3</c> Orchestrator alias, and
/// <c>Gemini 4 Hydrogen</c> <c>P4</c>) are never flagged or rewritten as prohibited.
/// </summary>
internal static partial class GovernanceModelSanitizer
{
    public static string SanitizeDeprecatedModels(string models) =>
        DeprecatedFableModelRegex().Replace(models, match =>
            IsModelProhibitedInContext(models, match.Index, match.Length) ? match.Value : "Claude Sonnet 5.6");

    private static bool IsModelProhibitedInContext(string text, int matchIndex, int matchLength)
    {
        var (start, end, left, right) = FindModelClauseBounds(text, matchIndex, matchLength);
        var before = text.AsSpan(start, left - start);
        if (HasPrefixProhibition(before))
        {
            return true;
        }

        if (left < matchIndex && HasParentheticalSiblingProhibition(before))
        {
            return true;
        }

        if (!PositiveOverrideRegex().IsMatch(before) && HasEnclosingParentheticalPrefixProhibition(text, start))
        {
            return true;
        }

        var after = SliceAfterClauseToContrast(text.AsSpan(right, end - right));
        return HasPostfixProhibition(after);
    }

    private static bool HasPrefixProhibition(ReadOnlySpan<char> before)
    {
        var beforeStr = before.ToString();
        var prefixMatch = PrefixProhibitionRegex().Match(beforeStr);
        while (prefixMatch.Success)
        {
            var wordBeforeMatch = prefixMatch.Value
                .Split([':', '-', '–', '—', ' '], StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault() ?? string.Empty;
            if (NegatableProhibitionWordRegex().IsMatch(wordBeforeMatch) &&
                NegationPrefixRegex().IsMatch(beforeStr.AsSpan(0, prefixMatch.Index)))
            {
                prefixMatch = prefixMatch.NextMatch();
                continue;
            }

            var tail = before[(prefixMatch.Index + prefixMatch.Length)..];
            return !PositiveOverrideRegex().IsMatch(tail);
        }

        return false;
    }

    private static bool HasParentheticalSiblingProhibition(ReadOnlySpan<char> before)
    {
        var beforeStr = before.ToString();
        var contrastMatches = ContrastConjunctionRegex().Matches(beforeStr);
        if (contrastMatches.Count > 0)
        {
            var lastContrast = contrastMatches[^1];
            beforeStr = beforeStr[(lastContrast.Index + lastContrast.Length)..];
        }

        Match? lastActiveMatch = null;
        foreach (Match match in PostfixProhibitionRegex().Matches(beforeStr))
        {
            if (NegatableProhibitionWordRegex().IsMatch(match.Value) &&
                NegationPrefixRegex().IsMatch(beforeStr.AsSpan(0, match.Index)))
            {
                continue;
            }

            lastActiveMatch = match;
        }

        if (lastActiveMatch is null)
        {
            return false;
        }

        var tail = beforeStr.AsSpan(lastActiveMatch.Index + lastActiveMatch.Length);
        return !ParentheticalOverrideRegex().IsMatch(tail);
    }

    private static bool HasEnclosingParentheticalPrefixProhibition(string text, int clauseStart)
    {
        var probeStart = clauseStart;
        while (probeStart > 0 && text[probeStart - 1] is '(' or '[')
        {
            var outerBoundary = FindOuterClauseStart(text, probeStart - 1);
            var outerBefore = text.AsSpan(outerBoundary, (probeStart - 1) - outerBoundary);
            if (HasPrefixProhibition(outerBefore))
            {
                return true;
            }

            if (PositiveOverrideRegex().IsMatch(outerBefore))
            {
                return false;
            }

            probeStart = outerBoundary;
        }

        return false;
    }

    private static int FindOuterClauseStart(string text, int openParenIndex)
    {
        for (var i = openParenIndex - 1; i >= 0; i--)
        {
            var ch = text[i];
            if (ch is ';' or '|' or '\r' or '\n' or '(' or '[' ||
                (ch == '.' && (i + 1 >= text.Length || char.IsWhiteSpace(text[i + 1]))))
            {
                return i + 1;
            }
        }

        return 0;
    }

    private static bool HasPostfixProhibition(ReadOnlySpan<char> after)
    {
        var afterStr = after.ToString();
        foreach (Match match in PostfixProhibitionRegex().Matches(afterStr))
        {
            if (NegatableProhibitionWordRegex().IsMatch(match.Value) &&
                NegationPrefixRegex().IsMatch(afterStr.AsSpan(0, match.Index)))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    private static ReadOnlySpan<char> SliceAfterClauseToContrast(ReadOnlySpan<char> after)
    {
        var depth = 0;
        var cut = after.Length;
        var i = 0;
        while (i < after.Length)
        {
            var ch = after[i];
            if (ch is '(' or '[')
            {
                depth++;
                i++;
                continue;
            }

            if (ch is ')' or ']')
            {
                if (depth > 0)
                {
                    depth--;
                }
                i++;
                continue;
            }

            if (depth == 0 && ch == ',')
            {
                var rest = after[(i + 1)..];
                if (!CommaContinuationRegex().IsMatch(rest) && !IsCoordinatedSubjectListContinuation(rest))
                {
                    var asideMatch = CommaAsideRegex().Match(rest.ToString());
                    if (asideMatch.Success)
                    {
                        var remainingAfterAside = rest[asideMatch.Length..];
                        if (CommaContinuationRegex().IsMatch(remainingAfterAside))
                        {
                            var prefix = after[..i].ToString();
                            var suffix = remainingAfterAside.ToString();
                            return SliceAfterClauseToContrast((prefix + "," + suffix).AsSpan());
                        }
                    }

                    cut = i;
                    break;
                }
            }

            i++;
        }

        var sliced = after[..cut];
        var contrast = ContrastConjunctionRegex().Match(sliced.ToString());
        return contrast.Success ? sliced[..contrast.Index] : sliced;
    }

    private static (int Start, int End, int Left, int Right) FindModelClauseBounds(string text, int matchIndex, int matchLength)
    {
        var left = matchIndex;
        var right = matchIndex + matchLength;

        while (true)
        {
            var probeLeft = left - 1;
            while (probeLeft >= 0 && (char.IsWhiteSpace(text[probeLeft]) || text[probeLeft] is '`' or '*'))
            {
                probeLeft--;
            }

            var probeRight = right;
            while (probeRight < text.Length && (char.IsWhiteSpace(text[probeRight]) || text[probeRight] is '`' or '*'))
            {
                probeRight++;
            }

            if (probeLeft >= 0 && probeRight < text.Length &&
                ((text[probeLeft] == '(' && text[probeRight] == ')') ||
                 (text[probeLeft] == '[' && text[probeRight] == ']')))
            {
                left = probeLeft;
                right = probeRight + 1;
                continue;
            }

            break;
        }

        var start = 0;
        for (var i = left - 1; i >= 0; i--)
        {
            var ch = text[i];
            if (ch is ';' or '|' or '\r' or '\n' or '(' or '[' ||
                (ch == '.' && (i + 1 >= text.Length || char.IsWhiteSpace(text[i + 1]))))
            {
                start = i + 1;
                break;
            }
        }

        var end = text.Length;
        var depth = 0;
        for (var i = right; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch is '(' or '[')
            {
                depth++;
                continue;
            }

            if (ch is ')' or ']')
            {
                if (depth > 0)
                {
                    depth--;
                    continue;
                }

                end = i;
                break;
            }

            if (depth == 0 && (ch is ';' or '|' or '\r' or '\n' ||
                (ch == '.' && (i + 1 >= text.Length || char.IsWhiteSpace(text[i + 1])))))
            {
                end = i;
                break;
            }
        }

        return (start, end, left, right);
    }

    private static bool IsCoordinatedSubjectListContinuation(ReadOnlySpan<char> rest)
    {
        var match = CoordinatedListAndOrRegex().Match(rest.ToString());
        if (!match.Success)
        {
            return false;
        }

        var prefixBeforeConjunction = rest[..match.Index];
        return !DisallowedListItemTokenRegex().IsMatch(prefixBeforeConjunction);
    }

    [GeneratedRegex(@"(?:Claude Fable 5\.2(?![0-9])(?:\s*/\s*Sonnet-class)?|claude-fable-5-2(?![0-9]))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeprecatedFableModelRegex();

    [GeneratedRegex(@"(?:\b(?:do\s+not(?:\s+(?:use|select|pick|choose|allow|permit|enable|run))?|don't(?:\s+(?:use|select|pick|choose|allow|permit|enable|run))?|must\s+not\s+(?:use|select|pick|choose|allow|permit|enable|run)|should\s+not\s+(?:use|select|pick|choose|allow|permit|enable|run)|shouldn't\s+(?:use|select|pick|choose|allow|permit|enable|run)|never\s+(?:use|select|pick|choose|allow|permit|enable|run)|avoid)\b|\b(?:prohibited|banned|forbidden|disallowed)\b(?:\s+(?!writer\b|active\b|allowed\b|preferred\b)[a-z][a-z\-/]*){0,3}\s*[:\-–—])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.RightToLeft)]
    private static partial Regex PrefixProhibitionRegex();

    [GeneratedRegex(@"\b(?:writer|active|allowed|preferred|use|prefer|instead)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PositiveOverrideRegex();

    [GeneratedRegex(@"\b(?:(?:writer|active|allowed|preferred)\s*:|use|prefer|instead|(?:is|are)\s+(?:active|allowed|preferred))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ParentheticalOverrideRegex();

    [GeneratedRegex(@"\b(?:not|never|no\s+longer|isn't|aren't|wasn't|weren't)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NegationPrefixRegex();

    [GeneratedRegex(@"^(?:prohibited|banned|forbidden|disallowed)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NegatableProhibitionWordRegex();

    [GeneratedRegex(@"^\s*[`*]*\s*(?:which|strictly|is|are|must\s+not|should\s+not|shouldn't|never|do\s+not(?:\s+use)?|don't(?:\s+use)?|avoid|prohibited|banned|forbidden|disallowed|(?:not|no\s+longer)\s+(?:allowed|permitted))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CommaContinuationRegex();

    [GeneratedRegex(@"^\s*(?:although|though|even\s+though|while|however|nonetheless|admittedly|unfortunately|deprecated|legacy|formerly|despite|in\s+spite\s+of|regardless\s+of|notwithstanding)\b[^,.;:|()\[\]\r\n]{0,60},", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CommaAsideRegex();

    [GeneratedRegex(@"\b(?:and|or)\b(?=[^.;:|()\[\]\r\n]*\b(?:prohibited|banned|forbidden|must\s+not|should\s+not|shouldn't|never|do\s+not(?:\s+use)?|don't(?:\s+use)?|avoid|disallowed|(?:not|no\s+longer)\s+(?:allowed|permitted))\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CoordinatedListAndOrRegex();

    [GeneratedRegex(@"[:;()\[\]]|\b(?:is|are|was|were|be|use|uses|prefer|prefers|writer|active|allowed|preferred|whereas|while|but)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DisallowedListItemTokenRegex();

    [GeneratedRegex(@"\b(?:whereas|while|although|though|but|unless|except)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ContrastConjunctionRegex();

    [GeneratedRegex(@"\b(?:prohibited|banned|forbidden|must\s+not|should\s+not|shouldn't|never|do\s+not(?:\s+(?:use|select|pick|choose|allow|permit|enable|run))?|don't(?:\s+(?:use|select|pick|choose|allow|permit|enable|run))?|avoid|disallowed|(?:not|no\s+longer)\s+(?:allowed|permitted))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PostfixProhibitionRegex();
}
