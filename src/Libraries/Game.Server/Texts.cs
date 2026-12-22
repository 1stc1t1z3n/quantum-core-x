using QuantumCore.API;

namespace QuantumCore.Game;

/// <summary>
/// The texts the core sends to players, in European Portuguese and in English (<see cref="Text"/>). One field per text;
/// a plugin declares its own the same way. <c>TextsTests</c> checks every field of this class.
/// </summary>
public static class Texts
{
    public static readonly Text LanguageUsage = new("language.usage",
        "Uso: /language pt|en",
        "Usage: /language pt|en");

    public static readonly Text LanguageChanged = new("language.changed",
        "Idioma: português.",
        "Language: English.");

    public static readonly Text LanguageNotSaved = new("language.not-saved",
        "Não foi possível guardar o idioma: só fica até saíres. Tenta outra vez mais tarde.",
        "The language could not be saved: it lasts until you log out. Try again later.");
}
