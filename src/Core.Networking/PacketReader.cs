using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace QuantumCore.Networking;

public class PacketReader : IPacketReader
{
    private readonly ILogger<PacketReader> _logger;
    private readonly IPacketManager _packetManager;
    private readonly int _bufferSize;
    private long _unreadableCount;
    private long _unreadableLastLog;

    public PacketReader([ServiceKey] string serviceKey, ILogger<PacketReader> logger, IConfiguration configuration,
        IServiceProvider serviceProvider)
    {
        _logger = logger;
        _packetManager = serviceProvider.GetRequiredKeyedService<IPacketManager>(serviceKey);
        _bufferSize = configuration.GetValue<int?>("BufferSize") ?? 4096;
        _logger.LogDebug("Using buffer size {BufferSize}", _bufferSize);
    }

    public async IAsyncEnumerable<object> EnumerateAsync(Stream stream,
        [EnumeratorCancellation] CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var buffer = ArrayPool<byte>.Shared.Rent(_bufferSize);
        while (true)
        {
            // read header
            try
            {
                await stream.ReadExactlyAsync(buffer.AsMemory(0, 1), token);
            }
            catch (ObjectDisposedException)
            {
                _logger.LogDebug("Connection was disposed while waiting or reading new packages. This may be fine");
                break;
            }
            catch (IOException)
            {
                _logger.LogDebug("Connection was closed while reading a packet header. This may be fine");
                break;
            }

            var header = buffer[0];

            // read sub header
            byte? subHeader = null;

            try
            {
                if (_packetManager.IsSubPacketDefinition(header))
                {
                    await stream.ReadExactlyAsync(buffer.AsMemory(1, 1), token);
                    subHeader = buffer[1];
                }
            }
            catch (ObjectDisposedException)
            {
                _logger.LogDebug("Connection was disposed while waiting or reading new packages. This may be fine");
                break;
            }
            catch (IOException)
            {
                _logger.LogDebug("Connection was closed while reading a packet sub header. This may be fine");
                break;
            }

            if (!_packetManager.TryGetPacketInfo(header, subHeader, out var packetInfo))
            {
                // Without the packet's size there is no way to find the next header: the connection ends, like
                // the original (UNKNOWN HEADER closes the descriptor). Never the payload: it may hold a password.
                LogUnreadable("unknown header", header, subHeader);
                break;
            }

            // read full packet from stream
            IPacketSerializable packet;
            try
            {
                packet = (IPacketSerializable)await packetInfo.DeserializeFromStreamAsync(stream);
                if (_logger.IsEnabled(LogLevel.Debug) && packet is ISensitivePacket)
                {
                    _logger.LogDebug(" IN: {Type} => (redacted)", packet.GetType());
                }
                else if (_logger.IsEnabled(LogLevel.Debug))
                {
                    // Serialize leaves the gaps of fixed-size fields untouched, and the pooled buffer can hold an
                    // earlier packet of another connection (a password): clear it first, as Connection does
                    Array.Clear(buffer, 0, packet.GetSize());
                    packet.Serialize(buffer);
                    var bytes = string.Join("", buffer[..packet.GetSize()].Select(x => x.ToString("X2")));
                    _logger.LogDebug(" IN: {Type} => {Packet} (0x{Bytes})", packet.GetType(),
#pragma warning disable VSTHRD103 // use async overload - doesn't work here
                        JsonSerializer.Serialize<object>(packet), bytes);
#pragma warning restore VSTHRD103
                }
            }
            catch (InvalidDataException)
            {
                // a declared size above the packet buffer (NetworkingConstants.BufferSize) or below the fixed part:
                // nothing more is read from the client, so memory stays bounded, and the connection ends
                LogUnreadable("invalid size", header, subHeader);
                break;
            }
            catch (ObjectDisposedException)
            {
                _logger.LogDebug("Connection was disposed while waiting or reading new packages. This may be fine");
                break;
            }
            catch (IOException)
            {
                _logger.LogDebug("Connection was closed while reading a packet body. This may be fine");
                break;
            }

            yield return packet;

            try
            {
                if (packetInfo.HasSequence)
                {
                    // read sequence to finalize the package read process
                    await stream.ReadExactlyAsync(buffer.AsMemory(0, 1), token);
                }
            }
            catch (ObjectDisposedException)
            {
                _logger.LogDebug("Connection was disposed while waiting or reading new packages. This may be fine");
                break;
            }
            catch (IOException)
            {
                _logger.LogDebug("Connection was closed while reading a packet sequence. This may be fine");
                break;
            }
        }

        ArrayPool<byte>.Shared.Return(buffer);
    }

    /// <summary>At most one warning a second for all connections, so a bot reconnecting in a loop cannot flood
    /// the log; the count says how many there were.</summary>
    private void LogUnreadable(string reason, byte header, byte? subHeader)
    {
        var count = Interlocked.Increment(ref _unreadableCount);
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _unreadableLastLog);
        if (now - last < 1000 || Interlocked.CompareExchange(ref _unreadableLastLog, now, last) != last) return;

        _logger.LogWarning(
            "Closing connection: {Reason} 0x{Header:X2}{SubHeader} ({Count} unreadable packets since start)",
            reason, header, subHeader is { } sub ? $"|0x{sub:X2}" : "", count);
    }
}