using System.Buffers.Binary;
using System.Security.Cryptography;

namespace QuantumCore.Networking.Cipher;

/// <summary>
/// The two directions of an encrypted connection (ADR-005, sections 3 and 4): AES-256-GCM, a key and a nonce prefix per
/// direction, the nonce is the prefix and a counter that is not sent. One thread seals (the only writer) and one opens
/// (the only reader); neither needs a lock. After a record that does not open no other opens: the connection closes.
/// </summary>
public sealed class CipherSession : IDisposable
{
    private const int NonceSize = 12;
    private const int PrefixSize = 4;
    private const int KeySize = 32;

    private readonly AesGcm _send;
    private readonly AesGcm _receive;
    private readonly byte[] _sendPrefix;
    private readonly byte[] _receivePrefix;
    private readonly ulong _maxRecords;
    private readonly CipherRole _role;
    private ulong _sent;
    private ulong _received;
    private bool _failed; // a record that did not open: nothing opens after it
    private bool _disposed;

    private CipherSession(AesGcm send, byte[] sendPrefix, AesGcm receive, byte[] receivePrefix, ulong maxRecords,
        CipherRole role)
    {
        _role = role;
        _send = send;
        _sendPrefix = sendPrefix;
        _receive = receive;
        _receivePrefix = receivePrefix;
        _maxRecords = maxRecords;
    }

    /// <summary>
    /// The session from the local ephemeral key and the point of the peer. Takes <paramref name="local"/>: it is disposed
    /// here, right after the derivation, and the secret and the key bytes are zeroed on every path.
    /// False, with no cause told, for an invalid point or a secret of zeros.
    /// </summary>
    /// <param name="transcript">T, see <see cref="CipherSigning.Transcript"/></param>
    /// <param name="maxRecords">Only the tests lower it</param>
    public static bool TryCreate(ECDiffieHellman local, ReadOnlySpan<byte> peerPoint, ReadOnlySpan<byte> transcript,
        CipherRole role, out CipherSession? session, ulong maxRecords = CipherConstants.MaxRecords)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxRecords, CipherConstants.MaxRecords);
        session = null;
        ECDiffieHellman? peer = null;
        byte[]? secret = null;
        byte[]? clientToServer = null;
        byte[]? serverToClient = null;
        try
        {
            if (!CipherKeyAgreement.TryImportPoint(peerPoint, out peer)) return false;
            secret = local.DeriveRawSecretAgreement(peer!.PublicKey);
            if (secret.AsSpan().IndexOfAnyExcept((byte)0) < 0) return false;
            clientToServer = new byte[KeySize + PrefixSize];
            HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, clientToServer, transcript, "qcx c2s"u8);
            serverToClient = new byte[KeySize + PrefixSize];
            HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, serverToClient, transcript, "qcx s2c"u8);
            var (sendKey, receiveKey) = role == CipherRole.Server
                ? (serverToClient, clientToServer)
                : (clientToServer, serverToClient);
            var send = new AesGcm(sendKey.AsSpan(0, KeySize), CipherConstants.TagSize);
            AesGcm receive;
            try
            {
                receive = new AesGcm(receiveKey.AsSpan(0, KeySize), CipherConstants.TagSize);
            }
            catch
            {
                send.Dispose();
                throw;
            }

            session = new CipherSession(send, sendKey[KeySize..], receive, receiveKey[KeySize..], maxRecords, role);
            return true;
        }
        catch (Exception e) when (e is CryptographicException or PlatformNotSupportedException)
        {
            return false;
        }
        finally
        {
            local.Dispose();
            peer?.Dispose();
            if (secret is not null) CryptographicOperations.ZeroMemory(secret);
            if (clientToServer is not null) CryptographicOperations.ZeroMemory(clientToServer);
            if (serverToClient is not null) CryptographicOperations.ZeroMemory(serverToClient);
        }
    }

    /// <summary>
    /// Whether the next record may be empty: only the first one a client receives (the server's, which confirms the
    /// keys). Derived here so the rule does not depend on the caller; also what the reader asks for the length.
    /// </summary>
    public bool NextMayBeEmpty => _role == CipherRole.Client && _received == 0;

    /// <summary>
    /// Writes a record (length, ciphertext, tag) for <paramref name="plaintext"/> to <paramref name="destination"/>,
    /// which holds at least <c>plaintext.Length + RecordOverhead</c> bytes. No allocation.
    /// </summary>
    /// <returns>False when the counter is at its limit or the plaintext is above 4096 bytes: close the connection</returns>
    public bool TrySeal(ReadOnlySpan<byte> plaintext, Span<byte> destination, out int written)
    {
        written = 0;
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (plaintext.Length > CipherConstants.MaxRecordPlaintext || _sent >= _maxRecords) return false;
        var total = plaintext.Length + CipherConstants.RecordOverhead;
        if (destination.Length < total) throw new ArgumentException("Destination too small", nameof(destination));
        BinaryPrimitives.WriteUInt16LittleEndian(destination, (ushort)plaintext.Length);
        Span<byte> nonce = stackalloc byte[NonceSize];
        Nonce(_sendPrefix, _sent++, nonce); // counted before the use: a nonce is never used twice, even if Encrypt throws
        _send.Encrypt(nonce, plaintext, destination.Slice(CipherConstants.LengthSize, plaintext.Length),
            destination.Slice(CipherConstants.LengthSize + plaintext.Length, CipherConstants.TagSize),
            destination[..CipherConstants.LengthSize]);
        written = total;
        return true;
    }

    /// <summary>
    /// The plaintext length a record declares, from its first two bytes. Zero is only valid when
    /// <paramref name="allowEmpty"/> (the server's first record, which confirms the keys). The reader asks this first, so
    /// it never waits for more than 4096 + the overhead.
    /// </summary>
    public static bool TryReadLength(ReadOnlySpan<byte> header, bool allowEmpty, out int length)
    {
        length = 0;
        if (header.Length < CipherConstants.LengthSize) return false;
        length = BinaryPrimitives.ReadUInt16LittleEndian(header);
        return length <= CipherConstants.MaxRecordPlaintext && (length > 0 || allowEmpty);
    }

    /// <summary>
    /// Opens a whole record. False for a wrong size, a tag that does not verify (altered, repeated, reordered, cut) or the
    /// counter at its limit: close the connection, nothing is tried again. No allocation.
    /// </summary>
    public bool TryOpen(ReadOnlySpan<byte> record, Span<byte> plaintext, out int length)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        length = 0;
        if (_failed) return false;
        _failed = true; // until this record opens
        if (!TryReadLength(record, NextMayBeEmpty, out var declared) ||
            record.Length != declared + CipherConstants.RecordOverhead || plaintext.Length < declared ||
            _received >= _maxRecords)
            return false;
        Span<byte> nonce = stackalloc byte[NonceSize];
        Nonce(_receivePrefix, _received, nonce);
        try
        {
            _receive.Decrypt(nonce, record.Slice(CipherConstants.LengthSize, declared),
                record.Slice(CipherConstants.LengthSize + declared, CipherConstants.TagSize), plaintext[..declared],
                record[..CipherConstants.LengthSize]);
        }
        catch (CryptographicException)
        {
            return false;
        }

        _failed = false;
        _received++;
        length = declared;
        return true;
    }

    private static void Nonce(byte[] prefix, ulong counter, Span<byte> nonce)
    {
        prefix.CopyTo(nonce);
        BinaryPrimitives.WriteUInt64BigEndian(nonce[PrefixSize..], counter);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _send.Dispose();
        _receive.Dispose();
        CryptographicOperations.ZeroMemory(_sendPrefix);
        CryptographicOperations.ZeroMemory(_receivePrefix);
    }
}
