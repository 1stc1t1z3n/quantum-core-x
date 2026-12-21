using System.Collections.Concurrent;
using System.Net;

namespace QuantumCore.Core.Networking;

/// <summary>
/// ADR-005, section 5: what the key agreement may cost a server. Token buckets per IP address (IPv6: a /64) and for all
/// of them, a part of the global one kept for addresses that have had a full login lately (a memory with a ceiling and a
/// validity) and half of it also for the ones that have used little of their own, and a ceiling of agreements at once (the
/// others wait). A request refused before any key is made counts too, for less.
/// </summary>
public sealed class HandshakeLimiter : IDisposable
{
    private sealed class Bucket(double tokens, long stamp)
    {
        public double Tokens = tokens;
        public long Stamp = stamp;
        public bool Removed; // under its lock: the sweep took it out of the table, so what is taken from it is lost
    }

    private readonly CipherOptions _options;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<(ulong Prefix, bool V6), Bucket> _perIp = new();
    private readonly Bucket _global;
    private readonly ConcurrentDictionary<(ulong Prefix, bool V6), long> _known = new(); // address -> timestamp it is known until
    private readonly long _knownTicks;
    private int _tracked; // _perIp.Count takes every lock of the table: this is kept next to it
    private int _knownCount;
    private long _lastKnownSweep;
    private readonly SemaphoreSlim _concurrent;
    private long _lastSweep;

    public HandshakeLimiter(CipherOptions options, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _time = time ?? TimeProvider.System;
        _global = new Bucket(options.GlobalBurst, _time.GetTimestamp());
        var max = options.MaxConcurrentHandshakes > 0
            ? options.MaxConcurrentHandshakes
            : Math.Max(2, Environment.ProcessorCount / 4);
        _concurrent = new SemaphoreSlim(max, max);
        _lastSweep = _lastKnownSweep = _global.Stamp;
        _knownTicks = (long)(options.KnownValidity.TotalSeconds * _time.TimestampFrequency);
    }

    /// <summary>Addresses that have a bucket now</summary>
    public int Tracked => Volatile.Read(ref _tracked);

    /// <summary>Addresses with a full login lately that the limiter remembers</summary>
    public int Known => Volatile.Read(ref _knownCount);

    public enum Take
    {
        Taken,
        /// <summary>The address is short, or it is new and the table is full</summary>
        Address,
        /// <summary>The global bucket (or its reserve, for an address that used much of its own and has no recent login) is short</summary>
        Global,
    }

    /// <summary>Takes <paramref name="cost"/> from the address and from the global bucket; false when either is short.
    /// Nothing is taken from either when it is refused.</summary>
    public bool TryTake(IPAddress address, double cost) => TakeFrom(address, cost) == Take.Taken;

    /// <summary>As <see cref="TryTake"/>, and says which of the two was short</summary>
    public Take TakeFrom(IPAddress address, double cost)
    {
        ArgumentNullException.ThrowIfNull(address);
        var now = _time.GetTimestamp();
        Sweep(now, false);
        var key = ConnectionLimiter.KeyOf(address);
        while (true)
        {
            if (!_perIp.TryGetValue(key, out var bucket))
            {
                if (Tracked >= _options.MaxTrackedAddresses)
                {
                    Sweep(now, true); // at the ceiling: forget the full ones now, and refuse if none was
                    if (Tracked >= _options.MaxTrackedAddresses) return Take.Address;
                }

                var created = new Bucket(_options.PerIpBurst, now);
                if (!_perIp.TryAdd(key, created)) continue; // another thread added it: take from that one
                Interlocked.Increment(ref _tracked);
                bucket = created;
            }

            lock (bucket)
            {
                if (bucket.Removed) continue; // swept between the lookup and the lock: take from a bucket that is in the table
                Refill(bucket, now, _options.PerIpBurst, _options.PerIpPerSecond);
                if (bucket.Tokens < cost) return Take.Address;
                // the reserve of the global bucket: all of it for an address with a full login lately, half for one that has
                // used little of its own (all while nobody is known: a restart), none for the others
                var reserve = _options.GlobalBurst * _options.ReservedFraction;
                var floor = IsKnown(key, now) ? 0 : bucket.Tokens < _options.PerIpBurst / 2.0 ? reserve : Known == 0 ? 0 : reserve / 2;
                lock (_global)
                {
                    Refill(_global, now, _options.GlobalBurst, _options.GlobalPerSecond);
                    if (_global.Tokens - cost < floor) return Take.Global;
                    _global.Tokens -= cost;
                }

                bucket.Tokens -= cost;
                return Take.Taken;
            }
        }
    }

    /// <summary>Gives back part of what a <see cref="TakeFrom"/> took, to the address and to the global bucket (never above their
    /// burst): the whole token is taken before the request is read, and a request refused for being invalid keeps only the
    /// cheap part of it</summary>
    public void Refund(IPAddress address, double amount)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (_perIp.TryGetValue(ConnectionLimiter.KeyOf(address), out var bucket))
        {
            lock (bucket) bucket.Tokens = Math.Min(_options.PerIpBurst, bucket.Tokens + amount);
        }

        lock (_global) _global.Tokens = Math.Min(_options.GlobalBurst, _global.Tokens + amount);
    }

    /// <summary>A full login came from the address: for <see cref="CipherOptions.KnownValidity"/> it may use the reserve however much of its own it has used.
    /// At the ceiling of <see cref="CipherOptions.MaxKnownAddresses"/> the expired are forgotten and, if none was, the new
    /// address is not kept (the ceiling can be passed by the few adds that race).</summary>
    public void NoteLogin(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        var now = _time.GetTimestamp();
        var key = ConnectionLimiter.KeyOf(address);
        if (_known.TryGetValue(key, out var until))
        {
            _known.TryUpdate(key, now + _knownTicks, until); // lost only to another login, or to the sweep of an expired one
            return;
        }

        if (Known >= _options.MaxKnownAddresses)
        {
            SweepKnown(now);
            if (Known >= _options.MaxKnownAddresses) return;
        }

        if (_known.TryAdd(key, now + _knownTicks)) Interlocked.Increment(ref _knownCount);
    }

    private bool IsKnown((ulong Prefix, bool V6) key, long now) => _known.TryGetValue(key, out var until) && until > now;

    private void SweepKnown(long now)
    {
        // at most once a second: the walk of the table for each login at the ceiling would cost more than it saves
        var last = Interlocked.Read(ref _lastKnownSweep);
        if (_time.GetElapsedTime(last, now) < TimeSpan.FromSeconds(1) ||
            Interlocked.CompareExchange(ref _lastKnownSweep, now, last) != last) return;
        foreach (var (key, until) in _known)
        {
            if (until <= now && _known.TryRemove(KeyValuePair.Create(key, until))) Interlocked.Decrement(ref _knownCount);
        }
    }

    /// <summary>Waits for a place among the agreements at once; false when the wait ran out</summary>
    public async Task<bool> EnterAsync(TimeSpan timeout, CancellationToken cancellationToken)
        => await _concurrent.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);

    public void Leave() => _concurrent.Release();

    private void Refill(Bucket bucket, long now, double burst, double perSecond)
    {
        // a thread that read the clock before another took the lock has an older "now": the bucket never goes back in time
        if (now <= bucket.Stamp) return;
        var seconds = _time.GetElapsedTime(bucket.Stamp, now).TotalSeconds;
        bucket.Stamp = now;
        bucket.Tokens = Math.Min(burst, bucket.Tokens + seconds * perSecond);
    }

    /// <summary>Once a minute, forgets the addresses whose bucket is full again: the table does not grow with the
    /// addresses that ever came</summary>
    private void Sweep(long now, bool atCeiling)
    {
        // at the ceiling, at most once a second: a walk of the whole table for each new address would cost more than it saves
        var last = Interlocked.Read(ref _lastSweep);
        if (_time.GetElapsedTime(last, now) < (atCeiling ? TimeSpan.FromSeconds(1) : TimeSpan.FromMinutes(1)) ||
            Interlocked.CompareExchange(ref _lastSweep, now, last) != last) return;

        SweepKnown(now);
        foreach (var (key, bucket) in _perIp)
        {
            lock (bucket)
            {
                Refill(bucket, now, _options.PerIpBurst, _options.PerIpPerSecond);
                if (bucket.Tokens >= _options.PerIpBurst && _perIp.TryRemove(key, out _))
                {
                    bucket.Removed = true;
                    Interlocked.Decrement(ref _tracked);
                }
            }
        }
    }

    public void Dispose() => _concurrent.Dispose();
}
