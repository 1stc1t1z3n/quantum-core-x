using QuantumCore.API.Packets;
using QuantumCore.Networking;

namespace QuantumCore.Game.World.Entities;

/// <summary>
/// S1-60 (ADR-001 step 1): what a player's connection hands to the tick. A fixed ring, so neither side allocates:
/// it only keeps the packet object the reader already made.
/// <para>
/// One producer, the player's own connection (its read loop, and the commands it runs), and one consumer, the tick.
/// The read loop runs a packet that is not queued only once the tick emptied the ring
/// (<see cref="WaitUntilEmptyAsync"/>), so a connection's packets keep their order.
/// </para>
/// </summary>
#pragma warning disable CA1001 // SemaphoreSlim holds a handle only once AvailableWaitHandle is read: never here
internal sealed class PlayerInbox
{
    /// <summary>
    /// Items a connection may have waiting (power of two). A client reports its position every 300 ms and the tick
    /// runs every 10 to 40 ms (Game:TickRate): a full ring is a flood (SEC, rule 3), and the connection closes.
    /// </summary>
    public const int Capacity = 64;

    /// <summary>How long the read loop waits for the tick before it goes on anyway (the tick stopped)</summary>
    internal static readonly TimeSpan EmptyTimeout = TimeSpan.FromSeconds(1);

    private readonly Item[] _items = new Item[Capacity];
    private readonly SemaphoreSlim _emptied = new(0, 1);
    private int _head; // next to read: the tick's
    private int _tail; // next to write: the producer's
    private int _waiting;
    private int _scheduled; // in SimulationThread.Pending

    /// <param name="Packet">A packet for the tick (TickPacketHandlers), or null for a placement at X, Y (a same-map
    /// <c>Move</c>)</param>
    internal readonly record struct Item(IPacketSerializable? Packet, int X, int Y);

    public bool IsEmpty => Volatile.Read(ref _head) == Volatile.Read(ref _tail);

    /// <summary>Producer only. False if the ring is full.</summary>
    public bool TryEnqueue(in Item item)
    {
        var tail = _tail;
        if (tail - Volatile.Read(ref _head) == Capacity) return false;

        _items[tail & (Capacity - 1)] = item;
        Volatile.Write(ref _tail, tail + 1); // publishes the item
        return true;
    }

    /// <summary>Tick only</summary>
    public bool TryDequeue(out Item item)
    {
        var head = _head;
        if (head == Volatile.Read(ref _tail))
        {
            item = default;
            return false;
        }

        var index = head & (Capacity - 1);
        item = _items[index];
        _items[index] = default; // the packet can go
        Volatile.Write(ref _head, head + 1);
        return true;
    }

    /// <summary>Producer, after an enqueue: true if the player must go into the tick's list (it was not there)</summary>
    public bool TrySchedule() => Interlocked.CompareExchange(ref _scheduled, 1, 0) == 0;

    /// <summary>
    /// Tick only, before it empties the ring. A full fence: either the tick then sees an item enqueued meanwhile,
    /// or its producer sees 0 and schedules the player again.
    /// </summary>
    public void Unschedule() => Interlocked.Exchange(ref _scheduled, 0);

    /// <summary>Tick only, after the ring was emptied: wakes the read loop if it waits</summary>
    public void SignalEmptied()
    {
        if (Interlocked.Exchange(ref _waiting, 0) == 1) _emptied.Release();
    }

    /// <summary>
    /// Producer only: completes once the tick ran everything queued before. Allocates only when it has to wait.
    /// Returns false if the tick did not empty it within <see cref="EmptyTimeout"/> (it stopped).
    /// </summary>
    public Task<bool> WaitUntilEmptyAsync()
    {
        if (IsEmpty) return Task.FromResult(true);

        Interlocked.Exchange(ref _waiting, 1); // a full fence before reading the head again
        if (IsEmpty && Interlocked.Exchange(ref _waiting, 0) == 1) return Task.FromResult(true);

        // not empty, or the tick already took the flag and releases (or released) the semaphore: wait for it
        return WaitForTheTickAsync();
    }

    private async Task<bool> WaitForTheTickAsync()
    {
        if (await _emptied.WaitAsync(EmptyTimeout)) return true;

        // Timed out: take the request back. Left set, the tick's late Release stayed in the semaphore, the next wait
        // passed at once with packets still queued (out of order), and a second late Release threw SemaphoreFull on
        // the tick (S1-116)
        if (Interlocked.Exchange(ref _waiting, 0) == 1) return false;

        await _emptied.WaitAsync(); // the tick took the flag just now: its Release is on its way, and it is empty
        return true;
    }
}
#pragma warning restore CA1001
