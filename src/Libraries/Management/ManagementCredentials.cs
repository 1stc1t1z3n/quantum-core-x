using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace QuantumCore.Management;

/// <summary>What a credential is good for: the site (public data and the accounts of the players), reading for the staff, and sending commands</summary>
public enum ManagementScope
{
    Site,
    Read,
    Command,
}

/// <summary>
/// The credentials of the management API, one per scope and two valid at once for each (the current and the next, to change
/// without stopping): <c>Management:Credentials:Site</c>, <c>SiteNext</c>, <c>Read</c>, <c>ReadNext</c>, <c>Command</c>,
/// <c>CommandNext</c>; each also as <c>...File</c> with the path of a file that holds it. Same rules as
/// <see cref="ServiceCredential"/>: from 32 to 256 printable characters, compared in constant time, and no value is shown.
/// </summary>
public sealed class ManagementCredentials
{
    private readonly (ManagementScope Scope, byte[] Hash)[] _hashes;

    private ManagementCredentials((ManagementScope, byte[])[] hashes) => _hashes = hashes;

    public int Count => _hashes.Length;

    public bool Has(ManagementScope scope) => _hashes.Any(x => x.Scope == scope);

    /// <summary>Reads them; throws if one is not usable or if one value serves two scopes</summary>
    public static ManagementCredentials Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection("Management:Credentials");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<(ManagementScope, byte[])>();
        foreach (var scope in Enum.GetValues<ManagementScope>())
        {
            foreach (var name in new[] { scope.ToString(), scope + "Next" })
            {
                var file = section[name + "File"];
                var value = !string.IsNullOrWhiteSpace(file) ? File.ReadAllText(file).Trim() : section[name]?.Trim();
                if (string.IsNullOrEmpty(value)) continue;
                if (value.Length is < ServiceCredential.MinLength or > ServiceCredential.MaxLength ||
                    value.Any(c => c <= ' ' || c > '~'))
                {
                    throw new InvalidOperationException(
                        $"Management:Credentials:{name}: from {ServiceCredential.MinLength} to {ServiceCredential.MaxLength} printable characters, without spaces (the value is not shown)");
                }

                if (!seen.Add(value))
                {
                    throw new InvalidOperationException($"Management:Credentials:{name}: the same value serves two credentials");
                }

                list.Add((scope, SHA256.HashData(Encoding.UTF8.GetBytes(value))));
            }
        }

        return new ManagementCredentials([.. list]);
    }

    /// <summary>The scope the <c>Authorization: Bearer</c> header belongs to, or null. Compares every hash, so the time does not tell which</summary>
    public ManagementScope? Identify(string? authorization)
    {
        const string scheme = "Bearer ";
        if (authorization is null || !authorization.StartsWith(scheme, StringComparison.Ordinal)) return null;
        var sent = SHA256.HashData(Encoding.UTF8.GetBytes(authorization[scheme.Length..]));
        ManagementScope? found = null;
        foreach (var (scope, hash) in _hashes)
        {
            if (CryptographicOperations.FixedTimeEquals(hash, sent)) found = scope;
        }

        return found;
    }
}
