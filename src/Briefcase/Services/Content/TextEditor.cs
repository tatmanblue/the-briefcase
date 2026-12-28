using System.Text;

namespace Briefcase.Services.Content;

// One replacement in a text file. OldText must occur exactly once unless ReplaceAll is set.
public record TextEdit(string OldText, string NewText, bool ReplaceAll = false);

// The find-and-replace behind edit_file. Works on strings and bytes only, so the file itself is
// written once, after every edit has succeeded.
public static class TextEditor
{
    // Decodes a file so that Encode gives back the same bytes: the byte-order mark, if any, is
    // reported through the encoding. Null when the bytes aren't valid in it (e.g. a Windows-1252
    // file without a mark); re-writing such a file would damage characters no edit touched.
    public static (string Text, Encoding Encoding)? Decode(byte[] bytes)
    {
        Encoding[] marked =
        [
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true),
            // UTF-32 LE starts with the UTF-16 LE mark, so it is checked first
            new UTF32Encoding(bigEndian: false, byteOrderMark: true, throwOnInvalidCharacters: true),
            new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true),
            new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true)
        ];
        var encoding = marked.FirstOrDefault(e => bytes.AsSpan().StartsWith(e.Preamble))
            ?? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        try
        {
            var start = encoding.Preamble.Length;
            return (encoding.GetString(bytes, start, bytes.Length - start), encoding);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    public static byte[] Encode(string text, Encoding encoding) => [.. encoding.Preamble, .. encoding.GetBytes(text)];

    // Applies the edits in order, each to the result of the one before. Returns the new text and how
    // many places were replaced, or an error naming the first edit that can't be applied.
    public static (string? Text, int Replacements, string? Error) Apply(string text, IReadOnlyList<TextEdit> edits)
    {
        // A file with one kind of line ending matches whichever kind the edit uses, and keeps its
        // own. In a file that mixes them, edits have to match exactly.
        var newLine = GetNewLine(text);
        var replacements = 0;

        for (var i = 0; i < edits.Count; i++)
        {
            var label = $"Edit {i + 1} of {edits.Count}";
            var oldText = WithNewLine(edits[i].OldText, newLine);
            var newText = WithNewLine(edits[i].NewText, newLine);

            if (string.IsNullOrEmpty(oldText))
                return (null, 0, $"{label}: oldText is empty.");
            if (oldText == newText)
                return (null, 0, $"{label}: oldText and newText are the same.");

            var first = text.IndexOf(oldText, StringComparison.Ordinal);
            if (first < 0)
                return (null, 0, $"{label}: oldText was not found. It must match the file exactly, including spaces and line breaks.");

            if (edits[i].ReplaceAll)
            {
                replacements += CountMatches(text, oldText);
                text = text.Replace(oldText, newText, StringComparison.Ordinal);
                continue;
            }

            if (text.IndexOf(oldText, first + 1, StringComparison.Ordinal) >= 0)
                return (null, 0, $"{label}: oldText occurs more than once. Include more of the text around it, or set replaceAll.");

            text = string.Concat(text.AsSpan(0, first), newText, text.AsSpan(first + oldText.Length));
            replacements++;
        }

        return (text, replacements, null);
    }

    // Lines startLine (1-based) to startLine + lineCount - 1, with their line endings, plus the last
    // line returned and how many the text has. A startLine past the end gives an empty text.
    public static (string Text, int EndLine, int TotalLines) GetLines(string text, int startLine, int? lineCount)
    {
        var lastWanted = lineCount is null ? long.MaxValue : (long)startLine + lineCount.Value - 1;
        var from = -1;
        var to = 0;
        var line = 0;
        var endLine = startLine - 1;

        for (var position = 0; position < text.Length;)
        {
            var lineBreak = text.IndexOf('\n', position);
            var next = lineBreak < 0 ? text.Length : lineBreak + 1;
            line++;

            if (line >= startLine && line <= lastWanted)
            {
                if (from < 0)
                    from = position;
                to = next;
                endLine = line;
            }
            position = next;
        }

        return (from < 0 ? "" : text[from..to], endLine, line);
    }

    // The line ending used throughout, or null when the text has none or mixes them.
    private static string? GetNewLine(string text)
    {
        var all = text.AsSpan().Count('\n');
        var windows = CountMatches(text, "\r\n");
        return all == 0 ? null : windows == all ? "\r\n" : windows == 0 ? "\n" : null;
    }

    private static string WithNewLine(string? text, string? newLine) =>
        text is null ? "" : newLine is null ? text : text.Replace("\r\n", "\n").Replace("\n", newLine);

    private static int CountMatches(string text, string value)
    {
        var count = 0;
        for (var at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
