using System.Buffers;

namespace QuantumCore.Game;

/// <summary>
/// Text a player sends to other players (chat, shout, whisper, guild news and rank names): the control characters
/// that are white space (tab, line breaks, U+0085: char.IsWhiteSpace) become a space, so a command still splits its
/// arguments where it did ("/tp\tBob" is "/tp Bob", not "/tpBob"), and the others go. In Windows-1252 those are the bytes 0x01-0x1F and 0x7F, and the five it leaves unassigned (0x81, 0x8D, 0x8F,
/// 0x90, 0x9D), which read as U+0081... The original passes them on (only the NUL ends its strings, as it does here
/// on read); a line break or a C1 byte in another player's chat window is the client's to misdraw. The colour and
/// link codes (|c, |H, |h, |r, ||) are printable, so they stay as the client writes them.
/// </summary>
internal static class PlayerText
{
    // char.IsControl: U+0000-U+001F and U+007F-U+009F (the other 0x80-0x9F bytes of 1252 read as €, ‚, ... not these)
    private static readonly SearchValues<char> Controls = SearchValues.Create(
        string.Concat(Enumerable.Range(0, 0x20).Concat(Enumerable.Range(0x7F, 0x21)).Select(x => (char)x)));

    /// <summary>The text with its white-space controls as spaces and without the other controls; the same instance,
    /// with no allocation, when it has none</summary>
    public static string Clean(string text)
    {
        var first = text.AsSpan().IndexOfAny(Controls);
        if (first < 0) return text;

        return string.Create(text.Length - Count(text.AsSpan(first)), (text, first), static (dest, state) =>
        {
            var (source, at) = state;
            source.AsSpan(0, at).CopyTo(dest);
            var written = at;
            foreach (var c in source.AsSpan(at))
            {
                if (!char.IsControl(c)) dest[written++] = c;
                else if (char.IsWhiteSpace(c)) dest[written++] = ' ';
            }
        });

        static int Count(ReadOnlySpan<char> rest)
        {
            var count = 0;
            foreach (var c in rest) if (char.IsControl(c) && !char.IsWhiteSpace(c)) count++;
            return count;
        }
    }
}
