using System.Collections.Concurrent;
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
        public Func<IPlayerEntity, ItemInstance, Task> Callback { get; set; }
        public Func<IPlayerEntity, ItemInstance, bool>? Condition { get; set; }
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

    public static async Task OnNpcGiveAsync(uint npcId, IPlayerEntity player, ItemInstance item)
    {
        ArgumentNullException.ThrowIfNull(player);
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

        events.RemoveAll(e => e.Condition is not null && !e.Condition(player, item));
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

            await events[selected].Callback(player, item);

            return;
        }

        if (events.Count == 0)
        {
            return;
        }

        await events[0].Callback(player, item);
    }

    /// <summary>Process-wide event for every player (e.g. a shop). Per-player events belong on a quest.</summary>
    public static void RegisterNpcClickEvent(string name, uint npcId, Func<IPlayerEntity, uint, Task> callback,
        Func<IPlayerEntity, bool>? condition = null)
    {
        var e = new NpcClickEvent { Name = name, NpcId = npcId, Callback = callback, Condition = condition };
        NpcClickEvents.AddOrUpdate(npcId, _ => [e], (_, old) => [..old, e]);
    }

    /// <summary>Process-wide event for every player. Per-player events belong on a quest.</summary>
    public static void RegisterNpcGiveEvent(string name, uint npcId, Func<IPlayerEntity, ItemInstance, Task> callback,
        Func<IPlayerEntity, ItemInstance, bool>? condition = null)
    {
        var e = new NpcGiveEvent { Name = name, NpcId = npcId, Callback = callback, Condition = condition };
        NpcGiveEvents.AddOrUpdate(npcId, _ => [e], (_, old) => [..old, e]);
    }
}