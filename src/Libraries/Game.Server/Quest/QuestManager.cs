using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.World;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.Quest;

internal sealed class QuestManager : IQuestManager, ILoadable
{
    /// <param name="Id">The stable id the state is saved under; null: the state is not saved</param>
    private sealed record Registered(Type Type, string? Id, string[] Aliases);

    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<QuestManager> _logger;
    private readonly Dictionary<string, Registered> _quests = new(); // by class name: the key of IPlayerEntity.Quests
    private readonly Dictionary<string, string> _ids = new(); // every id and alias, to the class that owns it

    public QuestManager(IServiceProvider serviceProvider, ILogger<QuestManager> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    public Task LoadAsync(CancellationToken token = default)
    {
        // Scan for all available quests
        var assembly = Assembly.GetAssembly(typeof(QuestManager));
        if (assembly is null)
        {
            return Task.CompletedTask;
        }

        foreach (var questType in assembly.GetTypes()
                     .Where(type => type.GetCustomAttribute<QuestAttribute>() is not null))
        {
            RegisterQuest(questType);
        }

        return Task.CompletedTask;
    }

    public void InitializePlayer(IPlayerEntity player) => InitializePlayer(player, null);

    public void InitializePlayer(IPlayerEntity player, IReadOnlyCollection<QuestStateData>? saved)
    {
        ArgumentNullException.ThrowIfNull(player);

        // One flag budget for all the quests of this player (QuestState.MaxFlagsPerPlayer). Saved states of ids no
        // quest has (a removed quest) are not loaded and not touched: the rows stay for the day it comes back.
        var budget = new QuestFlagBudget();
        var rows = new Dictionary<string, QuestStateData>(StringComparer.Ordinal);
        foreach (var row in saved ?? [])
        {
            rows[row.QuestId] = row;
        }

        foreach (var (key, registered) in _quests)
        {
            var state = new QuestState(registered.Id ?? "", budget);
            if (registered.Id is not null)
            {
                LoadState(player, state, registered, rows);
            }

            Quest quest;
            try
            {
                quest = (Quest)ActivatorUtilities.CreateInstance(_serviceProvider, registered.Type, state, player);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Failed to initialize quest {Id} for {Player}", key, player);
                continue;
            }

            quest.Init();
            player.Quests[key] = quest;
        }
    }

    private void LoadState(IPlayerEntity player, QuestState state, Registered registered,
        Dictionary<string, QuestStateData> rows)
    {
        var id = registered.Id!;
        IReadOnlyList<string>? replaces = registered.Aliases.Length == 0 ? null : registered.Aliases;
        var renamed = false;
        if (!rows.TryGetValue(id, out var data))
        {
            // renamed: what was saved under an older id is this quest's (the first save moves it)
            foreach (var alias in registered.Aliases)
            {
                if (rows.TryGetValue(alias, out data))
                {
                    renamed = true;
                    break;
                }
            }
        }

        if (data is not null)
        {
            var left = state.Load(data.State, data.Flags);
            if (left > 0)
            {
                _logger.LogWarning("Quest {Id} of {Player}: {Left} saved values do not fit the limits and were dropped",
                    id, player, left);
            }
        }

        if (player is not PlayerEntity entity)
        {
            return; // not a real player (tests): the state lives in memory
        }

        state.Changed += changed => entity.SaveQuestState(changed.ToData(replaces));
        if (renamed)
        {
            entity.SaveQuestState(state.ToData(replaces));
        }
    }

    public void RegisterQuest(Type questType)
    {
        ArgumentNullException.ThrowIfNull(questType);
        var key = questType.FullName ?? Guid.NewGuid().ToString();
        var attribute = questType.GetCustomAttribute<QuestAttribute>();
        var id = attribute?.Id;
        string[] aliases = attribute?.Aliases ?? [];
        if (_quests.ContainsKey(key))
        {
            _logger.LogError("Can't register quest {Type} because it's already registered or a duplicate",
                questType.FullName);
            return;
        }

        var names = id is null ? [] : new[] { id }.Concat(aliases).ToArray();
        if (names.FirstOrDefault(name => !QuestState.IsValidName(name)) is { } invalid)
        {
            _logger.LogError("Can't register quest {Type}: '{Id}' is not a valid quest id (1 to 32 of a-z 0-9 _ .)",
                questType.FullName, invalid);
            return;
        }

        var taken = names.FirstOrDefault(_ids.ContainsKey);
        if (taken is not null || names.Distinct().Count() != names.Length)
        {
            _logger.LogError("Can't register quest {Type}: the id '{Id}' belongs to another quest",
                questType.FullName, taken ?? id);
            return;
        }

        foreach (var name in names)
        {
            _ids[name] = key;
        }

        _logger.LogInformation("Registered quest {Id}", key);
        _quests[key] = new Registered(questType, id, aliases);
    }
}
