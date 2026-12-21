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

    /// <summary>The part of the global bucket that only addresses that have used little of their own can take</summary>
    public double ReservedFraction { get; set; } = 0.25;

    /// <summary>What a request refused before any key is made costs, against 1 for a whole handshake</summary>
    public double CheapCost { get; set; } = 0.1;

    public bool IsValid => Mode == CipherPolicy.Off ||
                           (!string.IsNullOrWhiteSpace(KeyFile) && Realm.Length is > 0 and <= 255 &&
                            MaxConcurrentHandshakes >= 0 && PerIpBurst > 0 && PerIpPerSecond > 0 && GlobalBurst > 0 &&
                            GlobalPerSecond > 0 && ReservedFraction is >= 0 and < 1 && CheapCost is > 0 and <= 1);

    public const string Error =
        "Hosting:<mode>:Cipher: with Mode Optional or Required, KeyFile and Realm (up to 255 characters) are needed and " +
        "the limits must be above 0 (ReservedFraction from 0 to below 1, CheapCost above 0 and up to 1)";
}
