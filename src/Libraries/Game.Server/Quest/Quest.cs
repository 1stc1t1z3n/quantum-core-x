using System.Diagnostics;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Quest;
using QuantumCore.API.Game.World;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Packets.Quest;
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
    /// nothing. The state moves first and without waiting (<see cref="QuestState.TryTransition"/>), so of two answers to
    /// the same dialog, or two dialogs, only one gets <see cref="QuestRewardResult.Granted"/>: the reward is never given
    /// twice. The new state, the items, the yang and the experience reach the database in one write unit (ADR-003):
    /// after a crash the player has all of it or none. If the items do not fit, the state goes back and nothing is given.
    /// </summary>
    // ponytail: an exception from the inventory (the player was dead-lettered, so the session is ending) leaves the state
    // moved in memory; the next login reads the database, which has none of it.
    protected async Task<QuestRewardResult> CompleteAsync(string from, string to, QuestReward? reward = null)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        reward ??= new QuestReward();
        if (State.Name != from)
        {
            return QuestRewardResult.WrongState;
        }

        if (reward.Gold > 0 && (long)Player.GetPoint(EPoint.GOLD) + reward.Gold >= Shop.MaxGold)
        {
            return QuestRewardResult.TooMuchGold;
        }

        var player = Player as PlayerEntity;
        using var unit = player?.BeginWriteUnit() ?? default; // before the claim: the new state is part of the unit
        State.SetName(to); // the claim: before any await
        var held = new List<ItemInstance>();
        try
        {
            var placed = new List<ItemInstance>();
            foreach (var item in reward.Items ?? [])
            {
                player?.Bag.Mark(item); // not moved, used or taken until the unit is decided
                held.Add(item);
                if (!await Player.Inventory.PlaceItemAsync(item))
                {
                    foreach (var done in placed)
                    {
                        player?.Bag.Unmark(done);
                        held.Remove(done);
                        await Player.TakeItemAsync(done, done.Count); // inside the unit: the insert and this delete cancel out
                    }

                    State.SetName(from);
                    return QuestRewardResult.NoSpace;
                }

                placed.Add(item);
            }

            foreach (var item in placed)
            {
                Player.SendItem(item);
                if (player is not null) await player.ForgetCachedItemAsync(item); // PlaceItemAsync cached it ahead of the commit
            }

            Player.AddPoint(EPoint.EXPERIENCE, (int)Math.Min(reward.Experience, int.MaxValue));
            Player.AddPoint(EPoint.GOLD, (int)reward.Gold);
            player?.SavePlayerSnapshot(); // experience too, in the same unit
            Player.SendPoints();
            return QuestRewardResult.Granted;
        }
        finally
        {
            if (player is not null)
            {
                foreach (var item in held) player.Bag.Unmark(item);
            }
        }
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