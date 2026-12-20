using System.Collections.Frozen;
using System.Reflection;
using Microsoft.Extensions.Logging;

namespace QuantumCore.Networking;

/// <summary>
/// Shared by every connection thread of a server. All lookups are filled in the constructor and are read-only
/// afterwards, so concurrent reads need no lock.
/// </summary>
public class PacketManager : IPacketManager
{
    private readonly FrozenDictionary<(byte Header, byte? SubHeader), PacketInfo> _infos;
    private readonly FrozenDictionary<Type, PacketInfo> _infosByType;
    private readonly bool[] _hasSubPackets = new bool[byte.MaxValue + 1];
    private readonly int[] _subHeaderOffsets = new int[byte.MaxValue + 1];

    public PacketManager(ILogger<PacketManager> logger, IEnumerable<Type> packetTypes,
        Type[]? packetHandlerTypes = null)
    {
        ArgumentNullException.ThrowIfNull(packetTypes);
        var infos = new Dictionary<(byte Header, byte? SubHeader), PacketInfo>();
        var infosByType = new Dictionary<Type, PacketInfo>();
        foreach (var packetType in packetTypes)
        {
            var (header, subHeader) = GetHeaders(packetType);

            // last or default so it can be overriden via plugins - last one is chosen
            var candidates = packetHandlerTypes?
                .Where(x =>
                    x is { IsAbstract: false, IsInterface: false } &&
                    x
                        .GetInterfaces()
                        .Any(i => i.IsGenericType && i.GenericTypeArguments.First() == packetType)
                )
                .ToArray() ?? [];
            var packetHandlerType = candidates.LastOrDefault();
            var info = new PacketInfo(packetType, packetHandlerType, candidates.Length > 1 ? candidates[..^1] : null)
                { Header = header };
            infos.Add((header, subHeader), info);
            infosByType.Add(packetType, info);
            if (subHeader.HasValue)
            {
                var offset = (int)packetType.GetProperty(nameof(IPacketSerializable.SubHeaderOffset),
                    BindingFlags.Static | BindingFlags.Public)!.GetValue(null)!;
                if (_hasSubPackets[header] && _subHeaderOffsets[header] != offset)
                {
                    // the reader finds the sub header before it knows the type, so one header has one position
                    throw new InvalidOperationException(
                        $"Header 0x{header:X2}: {packetType.Name} puts its sub header after {offset} bytes, other " +
                        $"packets of this header after {_subHeaderOffsets[header]}");
                }

                _hasSubPackets[header] = true;
                _subHeaderOffsets[header] = offset;
                logger.LogDebug("Registered header 0x{Header:X2}|0x{SubHeader:X2} with handler {HandlerType}", header,
                    subHeader, packetHandlerType);
            }
            else
            {
                logger.LogDebug("Registered header 0x{Header:X2} with handler {HandlerType}", header,
                    packetHandlerType);
            }
        }

        _infos = infos.ToFrozenDictionary();
        _infosByType = infosByType.ToFrozenDictionary();
    }

    public bool TryGetPacketInfo(in byte header, in byte? subHeader, out PacketInfo packetInfo)
    {
        return _infos.TryGetValue((header, subHeader), out packetInfo);
    }

    public bool TryGetPacketInfo(IPacketSerializable packet, out PacketInfo packetInfo)
    {
        ArgumentNullException.ThrowIfNull(packet);
        return _infosByType.TryGetValue(packet.GetType(), out packetInfo);
    }

    public IEnumerable<PacketInfo> Packets => _infosByType.Values;

    public bool IsSubPacketDefinition(in byte header)
    {
        return _hasSubPackets[header];
    }

    public int GetSubHeaderOffset(in byte header)
    {
        return _subHeaderOffsets[header];
    }

    private static (byte Header, byte? SubHeader) GetHeaders(Type packetType)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Public;
        var header = (byte)packetType.GetProperty(nameof(IPacketSerializable.Header), flags)!.GetValue(null)!;
        var subHeader = (byte?)packetType.GetProperty(nameof(IPacketSerializable.SubHeader), flags)!.GetValue(null);
        return (header, subHeader);
    }
}