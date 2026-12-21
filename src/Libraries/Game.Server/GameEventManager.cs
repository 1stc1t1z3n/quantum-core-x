using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.World;
using QuantumCore.Game.Quest;

namespace QuantumCore.Game;

/// <summary>
/// Process-wide NPC events (shops) are registered once at startup; per-player events (quests) live on the
/// player's quest instances (<see cref="Quest.Quest.RegisterNpcClickEvent"/>) and go away with the player.
/// </summary>
public static class GameEventManager
{
    internal struct NpcClickEvent
    {
        public string Name { get; set; }
        public uint NpcId { get; set; }
        public Func<IPlayerEntity, uint, Task> Callback { get; set; }
        public Func<IPlayerEntity, bool>? Condition { get; set; }
    }

    internal struct NpcGiveEvent
    {
        public string Name { get; set; }
        public uint NpcId { get; set; }
        public Func<IPlayerEntity, ItemInstance, byte, Task> Callback { get; set; }
        public Func<IPlayerEntity, ItemInstance, byte, bool>? Condition { get; set; }
    }

    // ponytail: the shared registry (shops) is still static, so several hosts in one process (E2E) pile their
    // shops together and a shop click shows N choices. Make GameEventManager a singleton per host if that matters.
    // Copy-on-write arrays: lock-free reads from any connection thread, atomic registration.
    private static readonly ConcurrentDictionary<uint, NpcClickEvent[]> NpcClickEvents = new();
    private static readonly ConcurrentDictionary<uint, NpcGiveEvent[]> NpcGiveEvents = new();

    /// <summary>Process-wide click + give events registered for an NPC (tests)</summary>
    internal static int CountNpcEvents(uint npcId) =>
        (NpcClickEvents.TryGetValue(npcId, out var click) ? click.Length : 0) +
        (NpcGiveEvents.TryGetValue(npcId, out var give) ? give.Length : 0);

    public static async Task OnNpcClickAsync(uint npcId, IPlayerEntity player, uint entityVid)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (player.CurrentQuest is not null)
        {
            return; // a dialog still waits for this player's answer (see Quest.WaitAsync)
        }

        var events = new List<NpcClickEvent>();
        if (NpcClickEvents.TryGetValue(npcId, out var shared))
        {
            events.AddRange(shared);
        }

        foreach (var quest in player.Quests.Values)
        {
            if (quest is Quest.Quest q)
            {
                events.AddRange(q.NpcClickEvents.Where(e => e.NpcId == npcId));
            }
        }

        events.RemoveAll(e => e.Condition is not null && !e.Condition(player));
        if (events.Count > 1)
        {
            // todo make sure interface IPlayerEntity is enough
            var internalQuest = player.GetQuestInstance<InternalQuest>();

            if (internalQuest is null)
            {
                return;
            }

            var selected = await internalQuest.SelectQuestAsync(events.Select(e => e.Name));
            if (events[selected].Callback.Target is not Quest.Quest)
            {
                internalQuest.EndQuest();
            }

            await events[selected].Callback(player, entityVid);

            return;
        }

        if (events.Count == 0)
        {
            return;
        }

        await events[0].Callback(player, entityVid);
    }

    /// <param name="count">How many of the stack the player gave (CG 83; 1 up to the stack's count)</param>
    public static async Task OnNpcGiveAsync(uint npcId, IPlayerEntity player, ItemInstance item, byte count)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (player.CurrentQuest is not null)
        {
            return; // a dialog still waits for this player's answer (see Quest.WaitAsync)
        }

        var events = new List<NpcGiveEvent>();
        if (NpcGiveEvents.TryGetValue(npcId, out var shared))
        {
            events.AddRange(shared);
        }

        foreach (var quest in player.Quests.Values)
        {
            if (quest is Quest.Quest q)
            {
                events.AddRange(q.NpcGiveEvents.Where(e => e.NpcId == npcId));
            }
        }

        events.RemoveAll(e => e.Condition is not null && !e.Condition(player, item, count));
        if (events.Count > 1)
        {
            // todo make sure interface IPlayerEntity is enough
            var internalQuest = player.GetQuestInstance<InternalQuest>();

            if (internalQuest is null) return;

            var selected = await internalQuest.SelectQuestAsync(events.Select(e => e.Name));
            if (events[selected].Callback.Target is not Quest.Quest)
            {
                internalQuest.EndQuest();
            }

            await events[selected].Callback(player, item, count);

            return;
        }

        if (events.Count == 0)
        {
            return;
        }

        await events[0].Callback(player, item, count);
    }

    /// <summary>
    /// Runs an NPC event started by a packet handler without holding the connection's packet loop: the event runs
    /// there until it waits for the player (a [NEXT] page or a choice), and the rest runs when the answer comes in,
    /// inside QuestAnswerHandler on the same loop (the quest keeps the waiting state, per player). Awaiting the
    /// whole event in the handler would wait for an answer that this loop itself has to read (a deadlock).
    /// </summary>
    // ponytail: since ADR-001 step 3 a packet handler of a player in the game runs on the tick, under its
    // synchronization context, and an event it starts resumes there after an await (a database or cache call lets the
    // tick go meanwhile). Only a handler that runs off the tick (no tick running, or the player not in the world yet)
    // resumes on the thread pool, beside the connection's next packets; a quest that consumes a given item still
    // checks and takes it in one step, with no await in between (TakeItemAsync).
    internal static void RunWithoutWaiting(Task npcEvent, ILogger logger)
    {
        if (npcEvent.IsCompletedSuccessfully || npcEvent.IsCanceled)
        {
            return;
        }

        _ = npcEvent.ContinueWith(t => LogFailure(t.Exception!, logger), CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    // ponytail: one error per 10 s for the whole server (a client can repeat a failing click), like QuestAnswerHandler
    private static long _lastFailureAt = -10_000;

    private static void LogFailure(AggregateException exception, ILogger logger)
    {
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastFailureAt);
        if (now - last >= 10_000 && Interlocked.CompareExchange(ref _lastFailureAt, now, last) == last)
        {
            logger.LogError(exception, "NPC event failed");
        }
    }

    /// <summary>Process-wide event for every player (e.g. a shop). Per-player events belong on a quest.</summary>
    public static void RegisterNpcClickEvent(string name, uint npcId, Func<IPlayerEntity, uint, Task> callback,
        Func<IPlayerEntity, bool>? condition = null)
    {
        var e = new NpcClickEvent { Name = name, NpcId = npcId, Callback = callback, Condition = condition };
        NpcClickEvents.AddOrUpdate(npcId, _ => [e], (_, old) => [..old, e]);
    }

    /// <summary>Process-wide event for every player. Per-player events belong on a quest.</summary>
    public static void RegisterNpcGiveEvent(string name, uint npcId,
        Func<IPlayerEntity, ItemInstance, byte, Task> callback, Func<IPlayerEntity, ItemInstance, byte, bool>? condition = null)
    {
        var e = new NpcGiveEvent { Name = name, NpcId = npcId, Callback = callback, Condition = condition };
        NpcGiveEvents.AddOrUpdate(npcId, _ => [e], (_, old) => [..old, e]);
    }
}