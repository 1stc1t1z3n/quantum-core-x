using System.Globalization;
using System.Text;

namespace QuantumCore.API;

/// <summary>The languages of the texts a player reads: European Portuguese (the default) and English</summary>
public enum Language : byte
{
    Pt = 0,
    En = 1,
}

public static class Languages
{
    public const int Count = 2;

    /// <summary>The code kept with the account and on the connection (<see cref="IGameConnection.Locale"/>)</summary>
    public static string Code(Language language) => language == Language.En ? "en" : "pt";

    /// <summary>"pt" or "en" (any case); null for anything else</summary>
    public static Language? Parse(string? code) =>
        string.Equals(code, "pt", StringComparison.OrdinalIgnoreCase) ? Language.Pt :
        string.Equals(code, "en", StringComparison.OrdinalIgnoreCase) ? Language.En : null;

    /// <summary>The language of a connection: English only when its locale says so, Portuguese otherwise</summary>
    public static Language Of(IGameConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return Parse(connection.Locale) ?? Language.Pt;
    }
}

/// <summary>
/// A text a player reads, in every language, with a key the compiler checks: declare one as a <c>static readonly</c>
/// field (the core's are in <c>Texts</c>; a plugin declares its own the same way). The templates are
/// <see cref="string.Format(string, object)"/> ones, parsed once; they are formatted with the invariant culture.
/// A template that does not parse, a missing translation or a call with fewer arguments than the template takes never
/// throws: the Portuguese, or the template as written, goes out instead, and <see cref="Problem"/> says what is wrong
/// (the tests fail on it).
/// </summary>
public sealed class Text
{
    private readonly CompositeFormat?[] _formats = new CompositeFormat?[Languages.Count];
    private readonly string[] _templates = new string[Languages.Count];
    private readonly string[] _plain = new string[Languages.Count]; // the text without arguments, formatted once

    public Text(string id, string pt, string en)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(pt);
        Id = id;
        _templates[(int)Language.Pt] = pt;
        _templates[(int)Language.En] = string.IsNullOrEmpty(en) ? pt : en;
        Problem = string.IsNullOrEmpty(pt) || string.IsNullOrEmpty(en) ? "a translation is missing" : null;

        for (var i = 0; i < Languages.Count; i++)
        {
            try
            {
                _formats[i] = CompositeFormat.Parse(_templates[i]);
            }
            catch (FormatException)
            {
                Problem ??= $"the {(Language)i} template does not parse";
            }
        }

        // a language that does not parse goes out in the other one
        _formats[(int)Language.En] ??= _formats[(int)Language.Pt];
        _formats[(int)Language.Pt] ??= _formats[(int)Language.En];
        if (Problem is null && Placeholders(pt) != Placeholders(en)) Problem = "the languages take different placeholders";

        for (var i = 0; i < Languages.Count; i++)
        {
            _plain[i] = _formats[i] is { MinimumArgumentCount: 0 } f
                ? string.Format(CultureInfo.InvariantCulture, f)
                : _templates[i];
        }
    }

    /// <summary>The key, for logs and tests</summary>
    public string Id { get; }

    /// <summary>What is wrong with the texts (null when nothing is): a test asserts it is null for every text</summary>
    public string? Problem { get; }

    /// <summary>The template of a language, as declared</summary>
    public string Template(Language language) => _templates[Index(language)];

    public string Format(Language language) => _plain[Index(language)];

    public string Format<T0>(Language language, T0 arg0) =>
        Usable(language, 1) is { } f ? string.Format(CultureInfo.InvariantCulture, f, arg0) : _templates[Index(language)];

    public string Format<T0, T1>(Language language, T0 arg0, T1 arg1) =>
        Usable(language, 2) is { } f
            ? string.Format(CultureInfo.InvariantCulture, f, arg0, arg1)
            : _templates[Index(language)];

    public string Format<T0, T1, T2>(Language language, T0 arg0, T1 arg1, T2 arg2) =>
        Usable(language, 3) is { } f
            ? string.Format(CultureInfo.InvariantCulture, f, arg0, arg1, arg2)
            : _templates[Index(language)];

    /// <summary>For a message to many players: formatted once per language, whatever their number</summary>
    public TextLine Line() => new(_plain[0], _plain[1]);

    public TextLine Line<T0>(T0 arg0) => new(Format(Language.Pt, arg0), Format(Language.En, arg0));

    public TextLine Line<T0, T1>(T0 arg0, T1 arg1) =>
        new(Format(Language.Pt, arg0, arg1), Format(Language.En, arg0, arg1));

    public TextLine Line<T0, T1, T2>(T0 arg0, T1 arg1, T2 arg2) =>
        new(Format(Language.Pt, arg0, arg1, arg2), Format(Language.En, arg0, arg1, arg2));

    public override string ToString() => Id;

    private static int Index(Language language) => language == Language.En ? 1 : 0;

    private CompositeFormat? Usable(Language language, int arguments) =>
        _formats[Index(language)] is { } f && f.MinimumArgumentCount <= arguments ? f : null;

    /// <summary>The argument indexes a template uses, as bits (0 to 63); {{ and }} are not placeholders</summary>
    internal static ulong Placeholders(string template)
    {
        var used = 0UL;
        for (var i = 0; i < template.Length; i++)
        {
            if (template[i] != '{') continue;
            if (i + 1 < template.Length && template[i + 1] == '{')
            {
                i++;
                continue;
            }

            var index = 0;
            var j = i + 1;
            while (j < template.Length && char.IsAsciiDigit(template[j]) && index < 64) index = index * 10 + template[j++] - '0';
            if (j > i + 1 && index < 64) used |= 1UL << index;
            i = j - 1;
        }

        return used;
    }
}

/// <summary>A text formatted in every language, to send to many players (<see cref="Text.Line()"/>)</summary>
public readonly record struct TextLine(string Pt, string En)
{
    public string For(Language language) => language == Language.En ? En : Pt;
}
