using System.Diagnostics;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Quest;
using QuantumCore.API.Game.World;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Packets.Quest;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.World;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.Quest;

public abstract class Quest : IQuest
{
    public QuestState State { get; }
    public IPlayerEntity Player { get; }

    private string _questScript = "";
    private QuestSkin _currentSkin = QuestSkin.NORMAL;

    private TaskCompletionSource<bool>? _currentNextTask;
    private TaskCompletionSource<byte>? _currentChoiceTask;
    private TaskCompletionSource<string>? _currentInputTask;
    private int _currentChoiceCount;

    /// <summary>Above this the client means "continue" (the original's ScriptAnswer: answer > 250 resumes)</summary>
    private const byte MAX_CHOICE_ANSWER = 250;

    protected Quest(QuestState state, IPlayerEntity player)
    {
        State = state;
        Player = player;
    }

    // Written by Init (player load), read by GameEventManager on this player's packets; dies with the player.
    internal List<GameEventManager.NpcClickEvent> NpcClickEvents { get; } = [];
    internal List<GameEventManager.NpcGiveEvent> NpcGiveEvents { get; } = [];

    public abstract void Init();

    /// <summary>NPC click event for this quest's player only</summary>
    protected void RegisterNpcClickEvent(string name, uint npcId, Func<IPlayerEntity, uint, Task> callback,
        Func<IPlayerEntity, bool>? condition = null) =>
        NpcClickEvents.Add(new GameEventManager.NpcClickEvent
        {
            Name = name, NpcId = npcId, Callback = callback, Condition = condition
        });

    /// <summary>NPC give event for this quest's player only; the count is how many of the stack were given</summary>
    protected void RegisterNpcGiveEvent(string name, uint npcId,
        Func<IPlayerEntity, ItemInstance, byte, Task> callback,
        Func<IPlayerEntity, ItemInstance, byte, bool>? condition = null) =>
        NpcGiveEvents.Add(new GameEventManager.NpcGiveEvent
        {
            Name = name, NpcId = npcId, Callback = callback, Condition = condition
        });

    protected void SendScript()
    {
        Player.Connection.Send(new QuestScript { Skin = (byte)_currentSkin, Source = _questScript });

        _currentSkin = QuestSkin.NORMAL;
        _questScript = "";
    }

    protected void SetSkin(QuestSkin skin)
    {
        _currentSkin = skin;
    }

    public bool Answer(byte answer)
    {
        if (answer > MAX_CHOICE_ANSWER)
        {
            return _currentNextTask?.TrySetResult(true) ?? false;
        }

        // The answer comes from the client: an option that was not offered (or a second answer) is ignored
        if (answer >= _currentChoiceCount)
        {
            return false;
        }

        return _currentChoiceTask?.TrySetResult(answer) ?? false;
    }

    /// <summary>
    /// The text the player typed (CG 30, QuestInputString), answering <see cref="InputAsync"/>. Returns false,
    /// and changes nothing, if no input waits for it.
    /// </summary>
    public bool Input(string text) => _currentInputTask?.TrySetResult(text) ?? false;

    public void Cancel()
    {
        _currentNextTask?.TrySetCanceled();
        _currentChoiceTask?.TrySetCanceled();
        _currentInputTask?.TrySetCanceled();
        EndWait();
    }

    /// <summary>
    /// The player waits for one dialog at a time (GameEventManager ignores NPC clicks and gives meanwhile, like
    /// the original's quest IsRunning): set while a page waits for the answer, cleared when the wait ends.
    /// </summary>
    private async Task<T> WaitAsync<T>(Task<T> answer)
    {
        Player.CurrentQuest = this;
        try
        {
#pragma warning disable VSTHRD003 // avoid awaiting foreign tasks - is ok here
            return await answer;
#pragma warning restore VSTHRD003
        }
        finally
        {
            EndWait();
        }
    }

    private void EndWait()
    {
        if (ReferenceEquals(Player.CurrentQuest, this))
        {
            Player.CurrentQuest = null;
        }
    }

    protected void Text(string str)
    {
        _questScript += str + "[ENTER]";
    }

    /// <summary>
    /// Sends the page with a [NEXT] button and waits for the player to press it (or close the window, also 254),
    /// like the original's wait(). The rest of the dialog runs when the answer arrives (QuestAnswerHandler).
    /// </summary>
    protected async Task NextAsync()
    {
        _currentNextTask?.TrySetCanceled();
        _currentNextTask = new TaskCompletionSource<bool>();

        _questScript += "[NEXT]";
        SendScript();

#pragma warning disable VSTHRD003 // avoid awaiting foreign tasks - is ok here
        await WaitAsync(_currentNextTask.Task);
#pragma warning restore VSTHRD003
    }

    /// <summary>
    /// Sends the page with a text box and waits for what the player types, like the original's input(): the
    /// client sends it back in QuestInputString (at most 64 characters; empty if the box is left empty)
    /// </summary>
    protected async Task<string> InputAsync()
    {
        _currentInputTask?.TrySetCanceled();
        _currentInputTask = new TaskCompletionSource<string>();

        _questScript += "[INPUT]";
        SendScript();

#pragma warning disable VSTHRD003 // avoid awaiting foreign tasks - is ok here
        return await WaitAsync(_currentInputTask.Task);
#pragma warning restore VSTHRD003
    }

    protected async Task<byte> ChoiceAsync(bool done = false, params string[] options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Debug.Assert(options.Length > 0);

        _currentChoiceTask?.TrySetCanceled();
        _currentChoiceTask = new TaskCompletionSource<byte>();
        _currentChoiceCount = options.Length;

        _questScript += "[QUESTION ";

        for (var i = 0; i < options.Length; i++)
        {
            if (i != 0)
            {
                _questScript += "|";
            }

            Debug.Assert(!options[i].Contains(';'));
            Debug.Assert(!options[i].Contains('|'));

            _questScript += $"{i + 1};" + options[i];
        }

        _questScript += "]";

        if (done)
        {
            _questScript += "[DONE]";
        }

        SendScript();

#pragma warning disable VSTHRD003 // avoid awaiting foreign tasks - is ok here
        return await WaitAsync(_currentChoiceTask.Task);
#pragma warning restore VSTHRD003
    }

    /// <summary>
    /// Moves the quest from the state <paramref name="from"/> to <paramref name="to"/> and gives the reward, all or
    /// nothing. Everything is decided and changed in one step with no await (the way a trade is completed): the player
    /// can receive, the quest is in <paramref name="from"/>, the yang fits, and every item fits the bag. Only then the
    /// state moves, the items go in, the yang and experience are added and one write unit with all of it is queued;
    /// if anything does not serve, nothing was touched and there is nothing to undo. Two answers to the same dialog
    /// get one <see cref="QuestRewardResult.Granted"/>, and while a reward waits for the database the player gets no
    /// other (<see cref="QuestRewardResult.Busy"/>, so a step chained from this one waits its turn).
    /// Then it waits for the commit with the new items held (not movable, usable or droppable); the client sees the
    /// items and the points only after it. If the database refuses, the usual dead letter ends the session, the client
    /// saw nothing, and this throws <see cref="DeadLetterException"/>.
    /// An open trade does not stop it: the trade checks the bag again when it is accepted.
    /// </summary>
    // ponytail: the experience goes through AddPoint, which may show a level up to the client before the commit; the
    // session ends if the database refuses, so the next login has the old level.
    protected async Task<QuestRewardResult> CompleteAsync(string from, string to, QuestReward? reward = null)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        reward ??= new QuestReward();
        if (Player is not PlayerEntity player || !player.CanReceiveReward)
        {
            return QuestRewardResult.Unavailable;
        }

        if (State.Name != from)
        {
            return QuestRewardResult.WrongState;
        }

        if (player.RewardPending)
        {
            return QuestRewardResult.Busy;
        }

        if (reward.Gold > 0 && (long)player.Player.Gold + reward.Gold >= Shop.MaxGold)
        {
            return QuestRewardResult.TooMuchGold;
        }

        var items = new List<ItemInstance>();
        foreach (var spec in reward.Items ?? [])
        {
            var proto = player.ItemManager.GetItem(spec.Vnum) ??
                        throw new ArgumentException($"The reward has an item that does not exist: {spec.Vnum}");
            items.Add(player.ItemManager.CreateItem(proto, spec.Count));
        }

        // The biggest first, each in the first free slot of its real size; the first that does not fit takes the ones
        // placed back out (memory only, nothing queued yet)
        var bag = player.Bag;
        var placed = new List<ItemInstance>();
        foreach (var item in items.OrderByDescending(x => player.ItemManager.GetItem(x.ItemId)?.Size ?? 1))
        {
            if (!bag.TryPlaceFirstFree(item))
            {
                foreach (var done in placed) bag.RemoveItem(done);

                return QuestRewardResult.NoSpace;
            }

            placed.Add(item);
        }

        using var move = MoveScope.Begin(MoveReason.Quest);
        Task? commit = null;
        player.RewardPending = true;
        foreach (var item in items) bag.Mark(item); // not the player's to drop, sell, give or use until it is decided
        try
        {
            using (var unit = player.BeginWriteUnit())
            {
                // first, as it does the most (a level up): if it throws, the state has not moved
                if (reward.Experience > 0) player.AddPoint(EPoint.EXPERIENCE, (int)Math.Min(reward.Experience, int.MaxValue));
                State.SetName(to); // queued by the state's own hook: it joins the unit
                foreach (var item in items) player.QueueItem(item);
                player.Player.Gold += reward.Gold; // not SetPoint: the row is queued once, below, with the experience
                player.SavePlayerSnapshot();
                commit = unit.CommitAsync();
            }

            await commit;
        }
        catch when (commit is null)
        {
            foreach (var item in items) bag.RemoveItem(item); // the step did not end: the bag does not keep its items
            throw;
        }
        finally
        {
            foreach (var item in items) bag.Unmark(item);
            player.RewardPending = false;
        }

        if (!player.CanReceiveReward)
        {
            return QuestRewardResult.Granted; // left meanwhile: the database has it, the client is gone
        }

        foreach (var item in items) player.SendItem(item);
        player.SendPoints();
        return QuestRewardResult.Granted;
    }

    protected void Done(bool silent = false)
    {
        if (!silent)
        {
            _questScript += "[ENTER]";
        }

        _questScript += "[DONE]";

        SendScript();
    }
}