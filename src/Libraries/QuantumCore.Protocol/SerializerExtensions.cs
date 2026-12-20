using System.Runtime.CompilerServices;
using System.Text;

namespace QuantumCore.Networking;

public static class SerializerExtensions
{
    /// <summary>
    /// The client's code page (Windows-1252: all of Portuguese, € at 0x80), one byte per char both ways; a char it
    /// does not have is written as '?' (each byte reads as a char, as on Windows). Taken from the provider itself, so it
    /// needs no
    /// <see cref="Encoding.RegisterProvider"/> first (server, tests and headless client alike).
    /// </summary>
    private static readonly Encoding Cp1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252,
        new EncoderReplacementFallback("?"), new DecoderReplacementFallback("?"))!;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static async ValueTask<T> ReadEnumFromStreamAsync<T>(this Stream stream, byte[] buffer)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(buffer);
        await stream.ReadExactlyAsync(buffer.AsMemory(0, 1));
        return (T)(object)buffer[0];
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static async ValueTask<T> ReadValueFromStreamAsync<T>(this Stream stream, byte[] buffer)
        where T : ISpanParsable<T> // should match all relevant types
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(buffer);
        var length = typeof(T) switch
        {
            { } type when type == typeof(Half) || type == typeof(short) || type == typeof(ushort) => 2,
            { } type when type == typeof(int) || type == typeof(uint) || type == typeof(float) => 4,
            { } type when type == typeof(long) || type == typeof(ulong) || type == typeof(double) => 8,
            { } type when type == typeof(byte) || type == typeof(sbyte) || type == typeof(bool) => 1,
            _ => throw new ArgumentOutOfRangeException(nameof(T), $"Type {typeof(T)} cannot be handled")
        };
        await stream.ReadExactlyAsync(buffer.AsMemory(0, length));
        return typeof(T) switch
        {
            { } type when type == typeof(int) => (T)(object)BitConverter.ToInt32(buffer.AsSpan(0, length)),
            { } type when type == typeof(uint) => (T)(object)BitConverter.ToUInt32(buffer.AsSpan(0, length)),
            { } type when type == typeof(float) => (T)(object)BitConverter.ToSingle(buffer.AsSpan(0, length)),
            { } type when type == typeof(Half) => (T)(object)BitConverter.ToHalf(buffer.AsSpan(0, length)),
            { } type when type == typeof(short) => (T)(object)BitConverter.ToInt16(buffer.AsSpan(0, length)),
            { } type when type == typeof(ushort) => (T)(object)BitConverter.ToUInt16(buffer.AsSpan(0, length)),
            { } type when type == typeof(long) => (T)(object)BitConverter.ToInt64(buffer.AsSpan(0, length)),
            { } type when type == typeof(ulong) => (T)(object)BitConverter.ToUInt64(buffer.AsSpan(0, length)),
            { } type when type == typeof(double) => (T)(object)BitConverter.ToDouble(buffer.AsSpan(0, length)),
            { } type when type == typeof(bool) => (T)(object)BitConverter.ToBoolean(buffer.AsSpan(0, length)),
            { } type when type == typeof(byte) => (T)(object)buffer[0],
            { } type when type == typeof(sbyte) => (T)(object)buffer[0],
            _ => throw new ArgumentOutOfRangeException(nameof(T), $"Type {typeof(T)} cannot be handled")
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static async ValueTask<string> ReadStringFromStreamAsync(this Stream stream, byte[] buffer, int size)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(buffer);
        CheckSize(buffer, size);
        await stream.ReadExactlyAsync(buffer.AsMemory(0, size));
        // only this packet's bytes: past size the pooled buffer still holds older packets (other connections too)
        var length = buffer.AsSpan(0, size).IndexOf((byte)0);

        // the string ends with the first null byte, after that garbage could be in the string
        if (length == -1)
        {
            return Cp1252.GetString(buffer.AsSpan(0, size));
        }

        return Cp1252.GetString(buffer.AsSpan(0, length));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static async ValueTask<byte[]> ReadByteArrayFromStreamAsync(this Stream stream, byte[] buffer, int size)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(buffer);
        CheckSize(buffer, size);
        await stream.ReadExactlyAsync(buffer.AsMemory(0, size));
        return buffer[..size];
    }

    /// <summary>
    /// A dynamic size comes from the client: above the packet buffer (or negative, when the declared size is
    /// below the fixed part) the packet cannot be read and the stream cannot be resynchronised.
    /// </summary>
    private static void CheckSize(byte[] buffer, int size)
    {
        if ((uint)size > (uint)buffer.Length)
        {
            throw new InvalidDataException($"Packet field size {size} outside 0..{buffer.Length}");
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string ReadNullTerminatedString(this ReadOnlySpan<byte> span)
    {
        var length = span.IndexOf((byte)0);
        if (length == -1)
        {
            return Cp1252.GetString(span);
        }

        return Cp1252.GetString(span[..length]);
    }

    public static void WriteString(this byte[] bytes, string? str, in int index, in int length)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var field = bytes.AsSpan(index, length);
        if (string.IsNullOrWhiteSpace(str))
        {
            field.Clear();
            return;
        }

        // one byte per char (each half of a surrogate pair is a '?'), so the sizes from string.Length stay right
        var written = Cp1252.GetBytes(str.AsSpan(0, Math.Min(str.Length, length)), field);
        field[written..].Clear();
        field[^1] = 0; // terminate string
    }
}