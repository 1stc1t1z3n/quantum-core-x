using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using QuantumCore.Networking;
using QuantumCore.Networking.Cipher;

namespace QuantumCore.Core.Networking;

/// <summary>
/// The server's side of the negotiation of ADR-005, one per server (auth or game): the signing key, the mode and the
/// realm it binds, and the limits of the key agreement. Shared by all connections of the server; the work of one
/// connection is <see cref="NegotiateAsync"/>.
/// </summary>
public sealed class CipherNegotiator : IDisposable
{
    private readonly ILogger _logger;
    private readonly CipherOptions _options;
    private readonly ECDsa _key;
    private readonly byte[] _fingerprint;
    private readonly CipherService _service;
    private readonly HandshakeLimiter _limiter;
    private readonly TimeSpan _wait;
    private long _refusedCount;
    private long _refusedLastLog;
    private long _globalRefusedCount;
    private long _globalRefusedLastLog;

    private CipherNegotiator(CipherOptions options, ECDsa key, CipherService service, TimeSpan wait, ILogger logger,
        TimeProvider time)
    {
        _options = options;
        _key = key;
        _service = service;
        _wait = wait;
        _logger = logger;
        _fingerprint = CipherSigning.KeyFingerprint(key);
        _limiter = new HandshakeLimiter(options, time);
    }

    public bool Required => _options.Mode == CipherPolicy.Required;

    /// <summary>The server of <paramref name="mode"/> (<see cref="HostingOptions.MODE_AUTH"/> or game), or null when its
    /// cipher is Off. Fails the start, with a message that says what is wrong and never the key, when it cannot work.</summary>
    /// <exception cref="InvalidOperationException">No usable signing key, or the platform has no AES-GCM</exception>
    public static CipherNegotiator? Create(HostingOptions hosting, string mode, ILogger logger, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(hosting);
        ArgumentNullException.ThrowIfNull(logger);
        var options = hosting.Cipher;
        if (options.Mode == CipherPolicy.Off) return null;
        var name = $"Hosting:{mode}:Cipher";
        if (!options.IsValid) throw new InvalidOperationException($"{name}: {CipherOptions.Error}");
        if (!AesGcm.IsSupported) throw new InvalidOperationException($"{name}: this platform has no AES-GCM");
        var service = mode switch
        {
            HostingOptions.MODE_AUTH => CipherService.Auth,
            HostingOptions.MODE_GAME => CipherService.Game,
            _ => throw new InvalidOperationException($"{name}: the cipher is for the auth and the game servers"),
        };

        var key = LoadKey(options.KeyFile!, name);
        var negotiator = new CipherNegotiator(options, key, service, hosting.LoginTimeout, logger,
            time ?? TimeProvider.System);
        logger.LogInformation("{Name}: {Mode}, signing key {KeyId}", name, options.Mode,
            Convert.ToHexString(negotiator._fingerprint));
        return negotiator;
    }

    private static ECDsa LoadKey(string path, string name)
    {
        var key = ECDsa.Create();
        try
        {
            // the messages say what is wrong with the file, never what is in it
            string pem;
            try
            {
                pem = File.ReadAllText(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException($"{name}:KeyFile cannot be read");
            }

            try
            {
                key.ImportFromPem(pem);
            }
            catch (Exception e) when (e is CryptographicException or ArgumentException)
            {
                throw new InvalidOperationException($"{name}:KeyFile is not a PEM private key");
            }

            ECParameters parameters;
            try
            {
                parameters = key.ExportParameters(true); // a file with the public key only cannot be exported with D
            }
            catch (Exception e) when (e is CryptographicException or PlatformNotSupportedException)
            {
                throw new InvalidOperationException($"{name}:KeyFile has no private key (a public key was given?)");
            }

            if (parameters.D is null || key.KeySize != 256 || parameters.Curve.Oid.Value != "1.2.840.10045.3.1.7")
                throw new InvalidOperationException($"{name}:KeyFile is not an ECDSA P-256 private key");
            CryptographicOperations.ZeroMemory(parameters.D);
            // a pair that signs and verifies
            var probe = SHA256.HashData("qcx"u8);
            if (!CipherSigning.Verify(key, probe, CipherSigning.Sign(key, probe)))
                throw new InvalidOperationException($"{name}:KeyFile is not a valid key pair");
            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The answer to a hello and the session that goes with it; null when the connection must close, with no cause told
    /// to the client. The cheap checks come first and cost little; a handshake in full takes a turn among the ones at once.
    /// </summary>
    public async Task<(CipherAccept Accept, CipherSession Session)?> NegotiateAsync(CipherHello hello, IPAddress address,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hello);
        ArgumentNullException.ThrowIfNull(address);
        // the token is taken whole before the point is imported (that costs too), and a request that turns out invalid gives
        // back all but the cheap part: a refusal before any key is made stays cheap. Taken in two parts, many requests of
        // one address at once would each take their cheap part and none the rest
        if (!Charge(address, 1)) return null;
        if (hello.Version != CipherConstants.Version || (hello.Flags & ~CipherHello.RequireCipher) != 0 ||
            !CipherKeyAgreement.TryImportPoint(hello.Point, out var peer))
        {
            _limiter.Refund(address, 1 - _options.CheapCost);
            Refused("invalid request");
            return null;
        }

        peer!.Dispose();

        if (!await _limiter.EnterAsync(_wait, cancellationToken).ConfigureAwait(false))
        {
            Refused("waited too long for a turn");
            return null;
        }

        try
        {
#pragma warning disable CA2000 // TryCreate takes it and disposes it
            var local = CipherKeyAgreement.CreateEphemeral(); // always new, never kept
#pragma warning restore CA2000
            CipherAccept accept;
            byte[] transcript;
            try
            {
                accept = new CipherAccept { Fingerprint = _fingerprint, Point = CipherKeyAgreement.ExportPoint(local) };
                var mode = Required ? CipherServerMode.Required : CipherServerMode.Optional;
                transcript = CipherSigning.Transcript(_service, _options.Realm, mode, CipherSigning.Wire(hello),
                    CipherSigning.AcceptSignedBytes(accept));
                accept.Signature = CipherSigning.Sign(_key, transcript);
            }
            catch
            {
                local.Dispose(); // TryCreate did not take it
                throw;
            }

            if (!CipherSession.TryCreate(local, hello.Point, transcript, CipherRole.Server, out var session))
            {
                Refused("invalid request");
                return null;
            }

            return (accept, session!);
        }
        finally
        {
            _limiter.Leave();
        }
    }

    private bool Charge(IPAddress address, double cost)
    {
        switch (_limiter.TakeFrom(address, cost))
        {
            case HandshakeLimiter.Take.Taken:
                return true;
            case HandshakeLimiter.Take.Global:
                var count = Interlocked.Increment(ref _globalRefusedCount);
                var now = Environment.TickCount64;
                var last = Interlocked.Read(ref _globalRefusedLastLog);
                if (now - last >= 1000 && Interlocked.CompareExchange(ref _globalRefusedLastLog, now, last) == last)
                    _logger.LogWarning("Cipher negotiation: the global limit of handshakes refused a request ({Count} since start)", count);
                return false;
            default:
                Refused("over the limit of handshakes");
                return false;
        }
    }

    /// <summary>A full login came from <paramref name="address"/>: it may use the reserve of the global limit for a while</summary>
    public void NoteLogin(IPAddress address) => _limiter.NoteLogin(address);

    /// <summary>At most one warning a second for all connections; a fixed text, never a key, a point or a payload</summary>
    internal void Refused(string reason)
    {
        var count = Interlocked.Increment(ref _refusedCount);
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _refusedLastLog);
        if (now - last < 1000 || Interlocked.CompareExchange(ref _refusedLastLog, now, last) != last) return;
        _logger.LogWarning("Closing connection: cipher negotiation refused ({Reason}; {Count} since start)", reason, count);
    }

    public void Dispose()
    {
        _key.Dispose();
        _limiter.Dispose();
    }
}
