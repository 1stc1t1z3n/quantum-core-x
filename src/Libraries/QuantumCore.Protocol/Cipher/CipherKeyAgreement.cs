using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;

namespace QuantumCore.Networking.Cipher;

/// <summary>The ephemeral ECDH P-256 keys of a connection, and the check of the point that comes from the peer</summary>
public static class CipherKeyAgreement
{
    /// <summary>A new key pair: never reused between connections</summary>
    public static ECDiffieHellman CreateEphemeral() => ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>The public point, uncompressed: 0x04, X, Y. The private part is never exported.</summary>
    public static byte[] ExportPoint(ECDiffieHellman key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var q = key.ExportParameters(false).Q;
        var point = new byte[CipherConstants.PointSize];
        point[0] = 0x04;
        q.X!.CopyTo(point, 1);
        q.Y!.CopyTo(point, 33);
        return point;
    }

    // NIST P-256: p, and b of y^2 = x^3 - 3x + b
    private static readonly BigInteger P = BigInteger.Parse("0ffffffff00000001000000000000000000000000ffffffffffffffffffffffff",
        NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    private static readonly BigInteger B = BigInteger.Parse("05ac635d8aa3a93e7b3ebbd55769886bc651d06b0cc53b0f63bce3c3e27d2604b",
        NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    /// <summary>
    /// Checks size, prefix and that the point is on the curve, before any key is made: both coordinates below p and
    /// y^2 = x^3 - 3x + b (mod p), checked here and not left to the platform (the point is public). One answer for
    /// every cause.
    /// </summary>
    public static bool TryImportPoint(ReadOnlySpan<byte> point, out ECDiffieHellman? peer)
    {
        peer = null;
        if (point.Length != CipherConstants.PointSize || point[0] != 0x04) return false;
        var x = new BigInteger(point.Slice(1, 32), isUnsigned: true, isBigEndian: true);
        var y = new BigInteger(point.Slice(33, 32), isUnsigned: true, isBigEndian: true);
        if (x >= P || y >= P || (y * y - (x * x * x - 3 * x + B)) % P != 0) return false;
        try
        {
            var parameters = new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = point.Slice(1, 32).ToArray(), Y = point.Slice(33, 32).ToArray() },
            };
            parameters.Validate();
            peer = ECDiffieHellman.Create(parameters);
            return true;
        }
        catch (Exception e) when (e is CryptographicException or PlatformNotSupportedException)
        {
            // the platform answers a point that is not on the curve with either; one answer for both
            return false;
        }
    }
}
