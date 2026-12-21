using System.Security.Cryptography;

namespace QuantumCore.HeadlessClient;

/// <summary>
/// What the client knows of a realm that has the cipher (ADR-005): in production it comes from the signed manifest.
/// The keys are the servers' public signing keys; the client accepts a server only if it signs with one of them.
/// </summary>
/// <param name="Realm">The realm, as the servers sign it</param>
/// <param name="Required">The realm's servers are in <c>Required</c> mode (the manifest says so): the hello says the client
/// does not talk without the cipher. In <c>Optional</c> mode it is not set</param>
/// <param name="AuthKey">Public key of the auth server</param>
/// <param name="GameKey">Public key of the game server</param>
public sealed record CipherClientOptions(string Realm, bool Required, ECDsa AuthKey, ECDsa GameKey);
