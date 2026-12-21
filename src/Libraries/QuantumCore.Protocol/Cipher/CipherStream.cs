using System.Buffers;

namespace QuantumCore.Networking.Cipher;

/// <summary>
/// The stream of a connection that may turn the cipher on (ADR-005, section 4): it wraps the stream of the socket and
/// is transparent until <see cref="EnableReading"/> and <see cref="EnableWriting"/>, which a connection calls at
/// different moments (the read loop handles the hello; the writer meets the accept in the queue). After that every
/// write is made of records and every read opens them. The packet reader reads from it as from the socket.
/// </summary>
/// <remarks>
/// One reader and one writer at a time, as the connection has. The raw and the decrypted buffers are rented only when
/// the cipher is on and go back to the pool cleared; the session is disposed when the last read or write that was
/// running when <see cref="Dispose"/> came has ended.
/// </remarks>
public sealed class CipherStream : Stream
{
    private readonly Stream _inner;
    private readonly bool _oneByteReads;
    private readonly Action? _onRefused;
    private CipherSession? _session;
    private byte[]? _raw;
    private byte[]? _plain;
    private int _plainStart;
    private int _plainEnd;
    private volatile bool _reading;
    private volatile bool _writing;
    private int _active;
    private int _disposeRequested;
    private int _released;
    private readonly TaskCompletionSource _confirmed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <param name="inner">The stream of the socket</param>
    /// <param name="oneByteReads">A client that has asked for the cipher: until it is on, a read takes one byte, so the
    /// reader never takes bytes past the accept (the server sends it and the first record in one write) into a buffer
    /// that does not decrypt</param>
    /// <param name="onRefused">Called, once, when a record is refused (the connection closes); never given the cause</param>
    public CipherStream(Stream inner, bool oneByteReads = false, Action? onRefused = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
        _oneByteReads = oneByteReads;
        _onRefused = onRefused;
    }

    /// <summary>Completes when the first record of the server has opened (the client side: the keys are confirmed)</summary>
#pragma warning disable VSTHRD003 // completed by this stream, never by the awaiter
    public Task KeysConfirmed => _confirmed.Task;
#pragma warning restore VSTHRD003

    /// <summary>From the next read on, the bytes are records. Before the reader reads again.</summary>
    public void EnableReading(CipherSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _raw = ArrayPool<byte>.Shared.Rent(CipherConstants.MaxRecordPlaintext + CipherConstants.RecordOverhead);
        _plain = ArrayPool<byte>.Shared.Rent(CipherConstants.MaxRecordPlaintext);
        _reading = true;
    }

    /// <summary>From the next write on, the bytes are sealed. Only the writer calls it, after <see cref="EnableReading"/>
    /// (or on the client, after the accept)</summary>
    public void EnableWriting() => _writing = true;

    /// <summary>Whether what is written is sealed: the caller's buffers hold what a player said, cleared when they go back to a pool</summary>
    public bool Sealing => _writing;

    /// <summary>
    /// The server's accept: <paramref name="plain"/> (up to and including the accept) and the empty record leave in one
    /// write, and what is written after is sealed.
    /// </summary>
    public async ValueTask WriteAndEnableAsync(ReadOnlyMemory<byte> plain, CancellationToken cancellationToken)
    {
        Enter();
        try
        {
            var buffer = ArrayPool<byte>.Shared.Rent(plain.Length + CipherConstants.RecordOverhead);
            try
            {
                plain.CopyTo(buffer);
                _writing = true;
                if (!_session!.TrySeal([], buffer.AsSpan(plain.Length), out var n)) throw Refused();
                await _inner.WriteAsync(buffer.AsMemory(0, plain.Length + n), cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }
        finally
        {
            Exit();
        }
    }

    public override bool CanRead => _inner.CanRead;
    public override bool CanWrite => _inner.CanWrite;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        Enter();
        try
        {
            if (!_reading)
            {
                if (_oneByteReads && destination.Length > 1) destination = destination[..1];
                return await _inner.ReadAsync(destination, cancellationToken).ConfigureAwait(false);
            }

            if (destination.IsEmpty) return 0;
            while (_plainStart == _plainEnd)
            {
                if (!await ReadRecordAsync(cancellationToken).ConfigureAwait(false)) return 0;
            }

            var count = Math.Min(destination.Length, _plainEnd - _plainStart);
            _plain.AsSpan(_plainStart, count).CopyTo(destination.Span);
            _plainStart += count;
            return count;
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>False at the end of the stream between two records; a record cut short is an error</summary>
    private async ValueTask<bool> ReadRecordAsync(CancellationToken cancellationToken)
    {
        var raw = _raw!;
        var session = _session!;
        if (!await ReadFullAsync(raw.AsMemory(0, CipherConstants.LengthSize), true, cancellationToken)
                .ConfigureAwait(false)) return false;
        if (!CipherSession.TryReadLength(raw, session.NextMayBeEmpty, out var length)) throw Refused();
        var total = length + CipherConstants.RecordOverhead;
        await ReadFullAsync(raw.AsMemory(CipherConstants.LengthSize, total - CipherConstants.LengthSize), false,
            cancellationToken).ConfigureAwait(false);
        if (!session.TryOpen(raw.AsSpan(0, total), _plain, out var opened)) throw Refused();
        _plainStart = 0;
        _plainEnd = opened;
        _confirmed.TrySetResult(); // a record opened: the keys are the same (the client waits for the first)
        return true;
    }

    private async ValueTask<bool> ReadFullAsync(Memory<byte> destination, bool allowCleanEnd, CancellationToken token)
    {
        var read = 0;
        while (read < destination.Length)
        {
            var n = await _inner.ReadAsync(destination[read..], token).ConfigureAwait(false);
            if (n == 0)
            {
                if (read == 0 && allowCleanEnd) return false;
                throw new EndOfStreamException("Connection closed in the middle of a record");
            }

            read += n;
        }

        return true;
    }

    private IOException Refused()
    {
        _onRefused?.Invoke();
        return new IOException("A cipher record was refused");
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default)
        => WriteCoreAsync(source, cancellationToken);

    private async ValueTask WriteCoreAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken)
    {
        Enter();
        try
        {
            if (!_writing)
            {
                await _inner.WriteAsync(source, cancellationToken).ConfigureAwait(false);
                return;
            }

            var session = _session!;
            var records = Math.Max(1, (source.Length + CipherConstants.MaxRecordPlaintext - 1) /
                                      CipherConstants.MaxRecordPlaintext);
            if (source.IsEmpty) return;
            var buffer = ArrayPool<byte>.Shared.Rent(source.Length + records * CipherConstants.RecordOverhead);
            try
            {
                var written = 0;
                var offset = 0;
                for (var i = 0; i < records; i++)
                {
                    var size = Math.Min(CipherConstants.MaxRecordPlaintext, source.Length - offset);
                    if (!session.TrySeal(source.Span.Slice(offset, size), buffer.AsSpan(written), out var n))
                        throw Refused();
                    written += n;
                    offset += size;
                }

                await _inner.WriteAsync(buffer.AsMemory(0, written), cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }
        finally
        {
            Exit();
        }
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() => _inner.Flush();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    private void Enter()
    {
        Interlocked.Increment(ref _active);
        if (Volatile.Read(ref _disposeRequested) == 0) return;
        Exit(); // not counted, or the session and the buffers would never be released
        throw new ObjectDisposedException(nameof(CipherStream));
    }

    private void Exit()
    {
        if (Interlocked.Decrement(ref _active) == 0 && Volatile.Read(ref _disposeRequested) == 1) Release();
    }

    /// <summary>Disposes the socket stream now; the session and the buffers when no read or write is running</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Interlocked.Exchange(ref _disposeRequested, 1);
            _inner.Dispose();
            if (Volatile.Read(ref _active) == 0) Release();
        }

        base.Dispose(disposing);
    }

    /// <summary>The session and the buffers have been given back (after <see cref="Dispose()"/>, once no read or write runs)</summary>
    public bool Released => Volatile.Read(ref _released) == 1;

    private void Release()
    {
        if (Interlocked.Exchange(ref _released, 1) == 1) return;
        _session?.Dispose();
        if (_raw is not null) ArrayPool<byte>.Shared.Return(_raw, clearArray: true);
        if (_plain is not null) ArrayPool<byte>.Shared.Return(_plain, clearArray: true);
        _raw = _plain = null;
        _confirmed.TrySetCanceled();
    }
}
