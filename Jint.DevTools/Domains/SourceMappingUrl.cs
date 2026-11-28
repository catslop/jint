namespace Jint.DevTools.Domains;

/// <summary>
/// Finds the source map a script names in its own text, as V8 does for <c>Debugger.scriptParsed</c>.
/// </summary>
/// <remarks>
/// The last line of the form <c>//# sourceMappingURL=&lt;url&gt;</c> (or the older <c>//@</c>), with only
/// whitespace before it, wins; the URL runs to the first whitespace. Text that merely contains the words —
/// a regular expression that looks for such comments, a string — is not on such a line and is skipped. A
/// host that wraps a script in more code (a module runner's function) keeps the comment on its own line, and
/// it is found wherever it sits.
/// </remarks>
internal static class SourceMappingUrl
{
    private const string Marker = "sourceMappingURL=";

    /// <summary>The URL the script names, or <see langword="null"/>.</summary>
    internal static string? Find(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var at = text!.Length;
        while (at > 0 && (at = text.LastIndexOf(Marker, at - 1, StringComparison.Ordinal)) >= 0)
        {
            if (IsCommentLine(text, at) && UrlAt(text, at + Marker.Length) is { } url)
            {
                return url;
            }
        }

        return null;
    }

    // "//# " or "//@ " right before the marker, and nothing but whitespace between the line start and it.
    private static bool IsCommentLine(string text, int marker)
    {
        var start = marker - 4;
        if (start < 0 || text[start] != '/' || text[start + 1] != '/' || (text[start + 2] != '#' && text[start + 2] != '@') ||
            text[start + 3] != ' ')
        {
            return false;
        }

        for (var i = start - 1; i >= 0 && text[i] != '\n' && text[i] != '\r'; i--)
        {
            if (!char.IsWhiteSpace(text[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static string? UrlAt(string text, int from)
    {
        var end = from;
        while (end < text.Length && !char.IsWhiteSpace(text[end]))
        {
            end++;
        }

        return end > from ? text.Substring(from, end - from) : null;
    }
}
