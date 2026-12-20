using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace QuantumCore.Core.Networking;

/// <summary>
/// Open connections per IP address (S1-84): IPv4 by address, IPv6 by /64 (one customer's network). No global lock:
/// each count changes by compare-and-swap, and goes away at 0, so the dictionary holds only addresses with a
/// connection open.
/// </summary>
public sealed class ConnectionLimiter(int maxPerIp)
{
    private readonly ConcurrentDictionary<(ulong Prefix, bool V6), int> _open = new();

    /// <summary>The addresses with a connection open (0 once every connection is released)</summary>
    public int Count => _open.Count;

    /// <summary>Takes a slot for the address; false when it already has <c>maxPerIp</c> open (0: no limit)</summary>
    public bool TryAcquire(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (maxPerIp <= 0) return true;

        var key = KeyOf(address);
        while (true)
        {
            if (_open.TryGetValue(key, out var open))
            {
                if (open >= maxPerIp) return false;
                if (_open.TryUpdate(key, open + 1, open)) return true;
            }
            else if (_open.TryAdd(key, 1))
            {
                return true;
            }
        }
    }

    /// <summary>Gives back the slot of a <see cref="TryAcquire"/> that returned true</summary>
    public void Release(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (maxPerIp <= 0) return;

        var key = KeyOf(address);
        while (_open.TryGetValue(key, out var open))
        {
            if (open <= 1 ? _open.TryRemove(KeyValuePair.Create(key, open)) : _open.TryUpdate(key, open - 1, open))
            {
                return;
            }
        }
    }

    /// <summary>The address, or its /64 for IPv6 (an IPv4-mapped one is IPv4)</summary>
    internal static (ulong Prefix, bool V6) KeyOf(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out _);
        return address.AddressFamily == AddressFamily.InterNetworkV6
            ? (BinaryPrimitives.ReadUInt64BigEndian(bytes), true)
            : (BinaryPrimitives.ReadUInt32BigEndian(bytes), false);
    }
}
