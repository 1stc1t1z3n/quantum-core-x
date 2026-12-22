namespace QuantumCore.API.Core.Models;

/// <summary>
/// Why an item or yang changed hands. The numbers are stored in the movement log and never change: a new reason takes
/// a new number, an old one is never reused.
/// </summary>
public enum MoveReason : short
{
    /// <summary>A change made outside any <see cref="MoveScope"/>: a flow that forgot to say why (tests fail on it)</summary>
    Unspecified = 0,

    /// <summary>From the ground to a player (the first line of an item that a monster dropped: it had none before)</summary>
    PickedUp = 1,

    /// <summary>From a player to the ground</summary>
    Dropped = 2,

    ShopBought = 3,
    ShopSold = 4,
    Trade = 5,

    /// <summary>The item was improved (new vnum, sockets or bonuses) and what was used up</summary>
    UpgradeSuccess = 6,

    /// <summary>The item was destroyed by an upgrade that failed</summary>
    UpgradeFailed = 7,

    /// <summary>Consumed: potions, arrows (written as totals, see <see cref="MoveScope"/>)</summary>
    Used = 8,

    Quest = 9,
    GmCommand = 10,
    Expired = 11,
    CharacterDeleted = 12,

    /// <summary>Two stacks joined</summary>
    StackMerged = 13,

    /// <summary>The player destroyed the item</summary>
    Destroyed = 14,

    /// <summary>Yang from the ground to a player (written as totals)</summary>
    YangPickedUp = 16,

    /// <summary>Yang from a player to the ground</summary>
    YangDropped = 17,

    /// <summary>A command every player may use (no permission needed) moved something</summary>
    PlayerCommand = 18,
}

/// <summary>Who and why of a change: kept with each queued write and written with it in the movement log</summary>
public sealed class MoveTag
{
    internal MoveTag(MoveReason reason, Guid operationId, bool aggregated, Guid relatedItemId = default)
    {
        Reason = reason;
        OperationId = operationId;
        Aggregated = aggregated;
        RelatedItemId = relatedItemId;
    }

    public MoveReason Reason { get; }

    /// <summary>Joins the lines of one trade, one upgrade, one purchase (empty for the totals)</summary>
    public Guid OperationId { get; }

    /// <summary>Written as a total per player and minute, not one line per change</summary>
    public bool Aggregated { get; }

    /// <summary>The item the one of this line was split from, when there is one</summary>
    public Guid RelatedItemId { get; init; }
}

/// <summary>
/// The reason of the item and yang changes a flow queues, carried to the write-behind queue (which writes the movement
/// log in the transaction of the change). Open it where the flow starts: <c>using var _ = MoveScope.Begin(MoveReason.Trade);</c>.
/// Everything queued inside it (also after an await) carries the reason and one operation id. The changes that are
/// only a bag slot, equipment or shortcut move are not movements and need no scope.
/// </summary>
public static class MoveScope
{
    private static readonly AsyncLocal<MoveTag?> Tag = new();
    private static readonly Dictionary<MoveReason, MoveTag> Shared = new()
    {
        [MoveReason.Used] = new MoveTag(MoveReason.Used, Guid.Empty, true),
        [MoveReason.YangPickedUp] = new MoveTag(MoveReason.YangPickedUp, Guid.Empty, true),
    };

    [ThreadStatic] private static MoveTag? _now;

    /// <summary>The tag of the flow that calls (null: none was opened)</summary>
    public static MoveTag? Current => _now ?? Tag.Value;

    /// <summary>
    /// Like <see cref="Begin(MoveReason)"/> for a flow with no await inside (the compiler refuses one: a ref struct):
    /// for the hot paths, because the totals reasons then allocate nothing (an AsyncLocal does at every change).
    /// </summary>
    public static NowScope BeginNow(MoveReason reason)
    {
        var previous = _now;
        _now = Shared.TryGetValue(reason, out var shared) ? shared : new MoveTag(reason, Guid.NewGuid(), false);
        return new NowScope(previous);
    }

    /// <summary>Like <see cref="Begin"/>, but keeps the scope of the flow that called when there is one (a helper used by many flows)</summary>
    public static Scope BeginIfNone(MoveReason reason) => Tag.Value is { } current ? new Scope(current) : Begin(reason);

    /// <summary>Opens the scope; dispose it (or leave the method) to restore the one outside. The totals reasons share one tag (no new tag per call; setting the AsyncLocal still allocates a little, as any change of the execution context does).</summary>
    public static Scope Begin(MoveReason reason)
    {
        var previous = Tag.Value;
        Tag.Value = Shared.TryGetValue(reason, out var shared) ? shared : new MoveTag(reason, Guid.NewGuid(), false);
        return new Scope(previous);
    }

    /// <summary>Like <see cref="Begin(MoveReason)"/> for a reason that is normally a total, but one line per change (with the item id)</summary>
    public static Scope BeginWithLines(MoveReason reason)
    {
        var previous = Tag.Value;
        Tag.Value = new MoveTag(reason, Guid.NewGuid(), false);
        return new Scope(previous);
    }

    /// <summary>Like <see cref="Begin(MoveReason)"/>, for the item that was split from <paramref name="relatedItemId"/> (empty: none)</summary>
    public static Scope Begin(MoveReason reason, Guid relatedItemId)
    {
        if (relatedItemId == Guid.Empty) return Begin(reason);
        var previous = Tag.Value;
        Tag.Value = new MoveTag(reason, Guid.NewGuid(), false, relatedItemId);
        return new Scope(previous);
    }

    public readonly ref struct NowScope(MoveTag? previous)
    {
        private readonly MoveTag? _previous = previous;
        public void Dispose() => _now = _previous;
    }

    public readonly record struct Scope(MoveTag? Previous) : IDisposable
    {
        public void Dispose() => Tag.Value = Previous;
    }
}
