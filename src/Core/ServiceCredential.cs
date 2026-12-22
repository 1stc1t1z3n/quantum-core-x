using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace QuantumCore;

/// <summary>The request of the game to the auth server to check a delete code, and where it goes</summary>
public sealed record DeleteCodeCheckRequest(Guid AccountId, string Code);

/// <summary>The answer: only whether the code is the account's</summary>
public sealed record DeleteCodeCheckResponse(bool Match);

/// <summary>The request of the game to keep the language of an account ("pt" or "en")</summary>
public sealed record AccountLanguageRequest(Guid AccountId, string Language);

/// <summary>
/// The credential the game and the auth server share for the calls between them (<c>Auth:Credential</c>, or
/// <c>Auth:CredentialFile</c> with the path of a file that holds it, like a mounted secret). There is no default value:
/// without one, the auth server does not serve those calls (outside Development).
/// </summary>
public static class ServiceCredential
{
    public const string CheckDeleteCodePath = "/internal/delete-code/check";
    public const string AccountLanguagePath = "/internal/account/language";
    public const int MinLength = 32;
    public const int MaxLength = 256;

    /// <summary>The credential configured, or null if there is none; throws if there is one that is not usable</summary>
    public static string? Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection("Auth");
        var file = section["CredentialFile"];
        var value = !string.IsNullOrWhiteSpace(file) ? File.ReadAllText(file).Trim() : section["Credential"]?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        if (value.Length is < MinLength or > MaxLength || value.Any(c => c <= ' ' || c > '~'))
        {
            throw new InvalidOperationException(
                $"Auth:Credential: from {MinLength} to {MaxLength} printable characters, without spaces (the value is not shown)");
        }

        return value;
    }

    /// <summary>Compares in constant time (over the hashes, so the length does not show either)</summary>
    public static bool Equal(string? a, string? b)
    {
        if (a is null || b is null) return false;
        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a)),
            SHA256.HashData(Encoding.UTF8.GetBytes(b)));
    }
}
