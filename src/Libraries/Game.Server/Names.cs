using System.Buffers;
using System.Diagnostics.CodeAnalysis;

namespace QuantumCore.Game;

/// <summary>
/// Names of characters and guilds, as the original's check_name_alphabet (the European locales): ASCII letters and
/// digits only, so a name has one form (no accents, no look-alikes) and compares case-insensitively everywhere.
/// </summary>
internal static class Names
{
    private static readonly SearchValues<char> Allowed =
        SearchValues.Create("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");

    public static bool IsValid([NotNullWhen(true)] string? name, int minLength, int maxLength) =>
        name is not null && name.Length >= minLength && name.Length <= maxLength &&
        !name.AsSpan().ContainsAnyExcept(Allowed);
}
