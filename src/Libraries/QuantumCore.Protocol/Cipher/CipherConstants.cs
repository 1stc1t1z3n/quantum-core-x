namespace QuantumCore.Networking.Cipher;

/// <summary>ADR-005 sizes and limits</summary>
public static class CipherConstants
{
    public const byte Version = 1;
    public const int PointSize = 65;
    public const int FingerprintSize = 8;
    public const int SignatureSize = 64;
    public const int HelloSize = 68;
    /// <summary>The CipherAccept up to the signature: what the transcript takes</summary>
    public const int AcceptSignedSize = 75;
    public const int AcceptSize = 139;
    public const int TagSize = 16;
    public const int LengthSize = 2;
    /// <summary>Bytes a record adds to its plaintext</summary>
    public const int RecordOverhead = LengthSize + TagSize;
    /// <summary>The most plaintext in one record, both ways</summary>
    public const int MaxRecordPlaintext = 4096;
    /// <summary>Records one key serves per direction; the connection ends before the next would be this one</summary>
    public const ulong MaxRecords = 1UL << 32;
}

public enum CipherService : byte
{
    None = 0,
    Auth = 1,
    Game = 2,
}

/// <summary>The server's mode, as the transcript binds it</summary>
public enum CipherServerMode : byte
{
    None = 0,
    Optional = 1,
    Required = 2,
}

public enum CipherRole
{
    Client,
    Server,
}
