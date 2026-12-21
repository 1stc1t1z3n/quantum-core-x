using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using QuantumCore.Networking.Cipher;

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

    public bool TryGetHeader(object packet, out byte header)
    {
        if (packet is SkippedPacket skipped)
        {
            header = skipped.Header;
            return true;
        }

        if (packet is IPacketSerializable serializable && _packetManager.TryGetPacketInfo(serializable, out var info))
        {
            header = info.Header;
            return true;
        }

        header = 0;
        return false;
    }

    public async IAsyncEnumerable<object> EnumerateAsync(Stream stream,
        [EnumeratorCancellation] CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var buffer = ArrayPool<byte>.Shared.Rent(_bufferSize);
        try
        {
            using var input = new ReadBuffer(stream, buffer); // disposing it leaves the connection open
            while (true)
            {
                // read header
                try
                {
                    await input.EnsureAsync(1, token);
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

                var header = input.TakeAt(0);

                // read sub header: right after the header, or after the fields before it (TPacketGCShop: WORD size).
                // Those bytes stay for the deserializer, which reads them as its first fields.
                byte? subHeader = null;

                try
                {
                    if (_packetManager.IsSubPacketDefinition(header))
                    {
                        var subHeaderOffset = _packetManager.GetSubHeaderOffset(header);
                        await input.EnsureAsync(subHeaderOffset + 1, token);
                        subHeader = input.TakeAt(subHeaderOffset);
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
                    if (subHeader is null && _packetManager.TryGetSkippedSize(header, out var skippedSize))
                    {
                        // SEC-04: a packet of the original client we do not define yet. Its size is known, so the next
                        // header is found and the connection stays. Debug only: it is legitimate traffic, not an attack
                        try
                        {
                            for (var left = skippedSize - 1; left > 0; left -= input.Skip(left))
                            {
                                await input.EnsureAsync(1, token);
                            }
                        }
                        catch (Exception e) when (e is ObjectDisposedException or IOException)
                        {
                            _logger.LogDebug("Connection was closed while skipping a packet. This may be fine");
                            break;
                        }

                        if (_logger.IsEnabled(LogLevel.Debug))
                        {
                            _logger.LogDebug("Skipped packet 0x{Header:X2} of the original protocol ({Size} bytes)",
                                header, skippedSize);
                        }

                        yield return SkippedPacket.For(header); // counted in the packet limits, not handled
                        continue;
                    }

                    // Without the packet's size there is no way to find the next header: the connection ends, like
                    // the original (UNKNOWN HEADER closes the descriptor). Never the payload: it may hold a password.
                    LogUnreadable("unknown header", header, subHeader);
                    break;
                }

                // read the rest of the packet: from the buffer, and from the connection what has not arrived yet
                IPacketSerializable packet;
                try
                {
                    packet = (IPacketSerializable)await packetInfo.DeserializeFromStreamAsync(input);
                    if (_logger.IsEnabled(LogLevel.Debug) && packet is ISensitivePacket or CipherHello)
                    {
                        _logger.LogDebug(" IN: {Type} => (redacted)", packet.GetType());
                    }
                    else if (_logger.IsEnabled(LogLevel.Debug))
                    {
                        // Serialize leaves the gaps of fixed-size fields untouched: a new array, not a pooled one that can
                        // hold an earlier packet of another connection (a password)
                        var bytes = new byte[packet.GetSize()];
                        packet.Serialize(bytes);
                        _logger.LogDebug(" IN: {Type} => {Packet} (0x{Bytes})", packet.GetType(),
#pragma warning disable VSTHRD103 // use async overload - doesn't work here
                            JsonSerializer.Serialize<object>(packet), Convert.ToHexString(bytes));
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

                if (header is 0xF6 or 0xF7 && input.HasUnread && packet is CipherHello or CipherAccept) // by header first: it costs nothing per packet
                {
                    // what follows a hello or an accept is records, which only the stream decrypts: nothing may be in
                    // the buffer by now
                    LogUnreadable("bytes after the cipher negotiation", header, subHeader);
                    break;
                }

                yield return packet;

                try
                {
                    if (packetInfo.HasSequence)
                    {
                        // read sequence to finalize the package read process
                        await input.EnsureAsync(1, token);
                        input.Skip(1);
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
        }
        finally
        {
            // Also when the caller stops at a packet (a flood). No read is using it: the enumeration only ends between
            // reads. Cleared, as it may hold a password
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    /// <summary>
    /// What is read ahead of a connection: one read takes all that has arrived, up to the buffer, instead of one read
    /// per field. It never waits for more than it is asked for, and reads again only when the buffer has not got it.
    /// </summary>
    private sealed class ReadBuffer(Stream inner, byte[] buffer) : Stream
    {
        private int _start; // the bytes not taken yet are _start.._end
        private int _end;

        /// <summary>Bytes read from the connection that no packet has taken yet</summary>
        public bool HasUnread => _end > _start;

        /// <summary>Waits until at least <paramref name="count"/> bytes are there to take</summary>
        /// <exception cref="ObjectDisposedException">The connection was closed on this side: what it had sent before is
        /// not read any more, as when each read went to the socket (a wrong handshake closes only the socket)</exception>
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))] // no allocation when it has to wait
        public async ValueTask EnsureAsync(int count, CancellationToken token)
        {
            ObjectDisposedException.ThrowIf(!inner.CanRead, inner);
            token.ThrowIfCancellationRequested();
            while (_end - _start < count)
            {
                if (await FillAsync(token) == 0) throw new EndOfStreamException();
            }
        }

        /// <summary>Takes the byte after the next <paramref name="offset"/> ones, which stay</summary>
        public byte TakeAt(int offset)
        {
            var value = buffer[_start + offset];
            buffer.AsSpan(_start, offset).CopyTo(buffer.AsSpan(_start + 1));
            _start++;
            return value;
        }

        /// <summary>Drops up to <paramref name="count"/> of the bytes that are there</summary>
        /// <returns>How many</returns>
        public int Skip(int count)
        {
            count = Math.Min(count, _end - _start);
            _start += count;
            return count;
        }

        /// <summary>The only read of the connection. A cipher belongs here, but note that a read can hold the packet that
        /// turns it on and ciphered bytes after it.</summary>
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        private async ValueTask<int> FillAsync(CancellationToken token)
        {
            buffer.AsSpan(_start, _end - _start).CopyTo(buffer);
            _end -= _start;
            _start = 0;
            var read = await inner.ReadAsync(buffer.AsMemory(_end), token);
            _end += read;
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> destination,
            CancellationToken cancellationToken = default)
        {
            if (_start == _end) await FillAsync(cancellationToken);
            var count = Math.Min(destination.Length, _end - _start);
            buffer.AsSpan(_start, count).CopyTo(destination.Span);
            _start += count;
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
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