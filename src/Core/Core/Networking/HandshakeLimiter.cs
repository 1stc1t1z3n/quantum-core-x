using System.Collections.Concurrent;
using System.Net;

namespace QuantumCore.Core.Networking;

/// <summary>
/// ADR-005, section 5: what the key agreement may cost a server. Token buckets per IP address (IPv6: a /64) and for all
/// of them, a part of the global one kept for addresses that have used little of their own, and a ceiling of agreements
/// at once (the others wait). A request refused before any key is made counts too, for less.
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
        _lastSweep = _global.Stamp;
    }

    /// <summary>Addresses that have a bucket now</summary>
    public int Tracked => _perIp.Count;

    /// <summary>Takes <paramref name="cost"/> from the address and from the global bucket; false when either is short.
    /// Nothing is taken from either when it is refused.</summary>
    public bool TryTake(IPAddress address, double cost)
    {
        ArgumentNullException.ThrowIfNull(address);
        var now = _time.GetTimestamp();
        Sweep(now, false);
        var key = ConnectionLimiter.KeyOf(address);
        while (true)
        {
            if (!_perIp.TryGetValue(key, out var bucket))
            {
                if (_perIp.Count >= _options.MaxTrackedAddresses)
                {
                    Sweep(now, true); // at the ceiling: forget the full ones now, and refuse if none was
                    if (_perIp.Count >= _options.MaxTrackedAddresses) return false;
                }

                bucket = _perIp.GetOrAdd(key, static (_, s) => new Bucket(s.Burst, s.Now),
                    (Burst: _options.PerIpBurst, Now: now));
            }

            lock (bucket)
            {
                if (bucket.Removed) continue; // swept between the lookup and the lock: take from a bucket that is in the table
                Refill(bucket, now, _options.PerIpBurst, _options.PerIpPerSecond);
                if (bucket.Tokens < cost) return false;
                // an address that has used more than half of its own can only take what is left above the reserve
                var heavy = bucket.Tokens < _options.PerIpBurst / 2.0;
                lock (_global)
                {
                    Refill(_global, now, _options.GlobalBurst, _options.GlobalPerSecond);
                    var floor = heavy ? _options.GlobalBurst * _options.ReservedFraction : 0;
                    if (_global.Tokens - cost < floor) return false;
                    _global.Tokens -= cost;
                }

                bucket.Tokens -= cost;
                return true;
            }
        }
    }

    /// <summary>Waits for a place among the agreements at once; false when the wait ran out</summary>
    public async Task<bool> EnterAsync(TimeSpan timeout, CancellationToken cancellationToken)
        => await _concurrent.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);

    public void Leave() => _concurrent.Release();

    private void Refill(Bucket bucket, long now, double burst, double perSecond)
    {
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

        foreach (var (key, bucket) in _perIp)
        {
            lock (bucket)
            {
                Refill(bucket, now, _options.PerIpBurst, _options.PerIpPerSecond);
                if (bucket.Tokens >= _options.PerIpBurst && _perIp.TryRemove(key, out _)) bucket.Removed = true;
            }
        }
    }

    public void Dispose() => _concurrent.Dispose();
}
