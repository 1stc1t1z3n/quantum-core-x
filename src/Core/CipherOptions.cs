using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace QuantumCore;

/// <summary>The cipher of a server (ADR-005); auth and game each have their own (<c>Hosting:auth:Cipher</c>)</summary>
public enum CipherPolicy
{
    /// <summary>Nothing changes: the server speaks as before and treats a request for the cipher like an unknown header</summary>
    Off,

    /// <summary>A client that asks for the cipher gets it; one that does not talks in the clear</summary>
    Optional,

    /// <summary>Before the cipher is on only the handshake, the phase, the ping, the request for it and the
    /// <c>StateCheck</c> (and its reply, which carries no secret) go through; anything else closes the connection</summary>
    Required,
}

public sealed class CipherOptions
{
    /// <summary>
    /// <see cref="CipherPolicy.Off"/> by default. The mode is part of what the server signs, and a client takes it from
    /// the signed manifest: <b>to move a realm from <c>Optional</c> to <c>Required</c> (or back), publish the manifest
    /// with the new mode first and change this after</b>, or the clients that have the old one refuse the server.
    /// <c>Optional</c> and <c>Required</c> need <see cref="KeyFile"/>; the server does not start without a valid one.
    /// </summary>
    public CipherPolicy Mode { get; set; } = CipherPolicy.Off;

    /// <summary>The name of the realm, which the signature binds so an answer of another realm is refused</summary>
    public string Realm { get; set; } = "";

    /// <summary>
    /// Path of the signing key of this server: an ECDSA P-256 private key in PKCS#8 PEM, outside the repository and the
    /// image (a mounted secret), readable by the service account only. Read once at the start; never logged.
    /// Rotating it: put the new key here and publish its public key in the manifest before.
    /// </summary>
    public string? KeyFile { get; set; }

    /// <summary>Key agreements being made at once; the others wait their turn (up to the login timeout). 0: cores / 4, at least 2</summary>
    public int MaxConcurrentHandshakes { get; set; }

    /// <summary>Handshakes one IP address (IPv6: a /64) can start in a burst, and how many it gets back per second.
    /// 100 and 20 a second let a place with some tens of players behind one address (two connections each) in</summary>
    public int PerIpBurst { get; set; } = 100;

    public double PerIpPerSecond { get; set; } = 20;

    /// <summary>The same for all addresses together: the bucket and what it refills per second (about one core)</summary>
    public int GlobalBurst { get; set; } = 2000;

    public double GlobalPerSecond { get; set; } = 500;

    /// <summary>Addresses the limiter keeps a bucket for. At the ceiling it forgets the ones that are full again and,
    /// if none is, refuses the ones it does not know: the table does not grow with a flood of addresses</summary>
    public int MaxTrackedAddresses { get; set; } = 100_000;

    /// <summary>The part of the global bucket kept for addresses with a full login lately; one that has used little of its own can take half of it</summary>
    public double ReservedFraction { get; set; } = 0.25;

    /// <summary>Addresses with a full login that the limiter remembers, and for how long: the memory has a ceiling, and at it
    /// an address that is not there already is not kept</summary>
    public int MaxKnownAddresses { get; set; } = 10_000;

    public TimeSpan KnownValidity { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>What a request refused before any key is made costs, against 1 for a whole handshake</summary>
    public double CheapCost { get; set; } = 0.1;

    public bool IsValid => Mode == CipherPolicy.Off ||
                           (!string.IsNullOrWhiteSpace(KeyFile) && Realm.Length is > 0 and <= 255 &&
                            MaxConcurrentHandshakes >= 0 && PerIpBurst > 0 && PerIpPerSecond > 0 && GlobalBurst > 0 &&
                            GlobalPerSecond > 0 && MaxTrackedAddresses > 0 && MaxKnownAddresses > 0 && KnownValidity > TimeSpan.Zero && ReservedFraction is >= 0 and < 1 && CheapCost is > 0 and <= 1);

    public const string Error =
        "Hosting:Cipher (or Hosting:auth:Cipher, Hosting:game:Cipher): with Mode Optional or Required, KeyFile and Realm (up to 255 characters) are needed and " +
        "the limits must be above 0 (ReservedFraction from 0 to below 1, CheapCost above 0 and up to 1)";

    /// <summary>
    /// Reads the cipher of one server: <c>Hosting:Cipher</c> is the base and <c>Hosting:auth:Cipher</c> or
    /// <c>Hosting:game:Cipher</c> change what they set, so auth and game can have their own key and mode. Anything
    /// that would not be read (an unknown key, a <c>Cipher</c> under another name, a Mode that is not one of the
    /// names, a number included) fails the start: a cipher never stays Off by a typo.
    /// </summary>
    public static void Apply(IConfiguration hosting, string mode, CipherOptions target)
    {
        ArgumentNullException.ThrowIfNull(hosting);
        ArgumentNullException.ThrowIfNull(target);
        foreach (var child in hosting.GetChildren())
        {
            if (child.GetSection("Cipher").Exists() && !child.Key.Equals(HostingOptions.MODE_AUTH, StringComparison.OrdinalIgnoreCase) &&
                !child.Key.Equals(HostingOptions.MODE_GAME, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Hosting:{child.Key}:Cipher is not read: the sections are Hosting:Cipher, Hosting:auth:Cipher and Hosting:game:Cipher");
            }
        }

        var names = typeof(CipherOptions).GetProperties().Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // the sections of both servers are checked by each: one file serves auth and game, and a typo is a typo in either
        foreach (var section in new[]
                 {
                     hosting.GetSection("Cipher"), hosting.GetSection(HostingOptions.MODE_AUTH).GetSection("Cipher"),
                     hosting.GetSection(HostingOptions.MODE_GAME).GetSection("Cipher")
                 })
        {
            foreach (var key in section.GetChildren())
            {
                if (!names.Contains(key.Key))
                    throw new InvalidOperationException($"{section.Path}:{key.Key} is not a cipher option");
            }

            var value = section["Mode"];
            if (value is not null && (value.Length == 0 || char.IsDigit(value[0]) || value[0] is '-' or '+' ||
                                      value.Contains(',') || !Enum.TryParse<CipherPolicy>(value, true, out _))) // "A,B" parses as a flags value
            {
                throw new InvalidOperationException($"{section.Path}:Mode must be Off, Optional or Required");
            }
        }

        // the base was bound with Hosting; the section of the mode goes over it
        var own = hosting.GetSection(mode).GetSection("Cipher");
        if (own.Exists()) own.Bind(target);
    }
}

public static class CipherOptionsExtensions
{
    /// <summary>The cipher of the server <paramref name="mode"/> from <c>Hosting:Cipher</c> and <c>Hosting:&lt;mode&gt;:Cipher</c>
    /// (see <see cref="CipherOptions.Apply"/>), checked at the start</summary>
    public static OptionsBuilder<HostingOptions> ConfigureCipher(this OptionsBuilder<HostingOptions> builder, string mode)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder
            .Configure<IConfiguration>((o, cfg) =>
            {
                if (cfg.GetSection("Cipher").Exists())
                    throw new InvalidOperationException("Cipher is not read at the top level: the section is Hosting:Cipher");
                CipherOptions.Apply(cfg.GetSection("Hosting"), mode, o.Cipher);
            })
            .Validate(o => o.Cipher.IsValid, CipherOptions.Error);
    }
}
