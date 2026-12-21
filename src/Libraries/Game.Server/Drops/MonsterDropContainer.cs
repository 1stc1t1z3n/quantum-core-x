using System.Collections.Immutable;
using QuantumCore.Core.Utils;


// the DI's Random: SecureRandom (crypto) in production, a seeded one in tests (S1-81)
#pragma warning disable CA5394
namespace QuantumCore.Game.Drops;

public class MonsterDropContainer
{
}

public record MetinStoneDrop(int MonsterProtoId, int DropChance, ImmutableArray<int> RankChance);

public class MonsterItemGroup : MonsterDropContainer
{
    private readonly List<Drop> _drops = [];
    private readonly List<uint> _probabilities = [];

    public class Drop
    {
        public uint ItemProtoId { get; init; }
        public uint Amount { get; init; }
        public uint Chance { get; set; }
    }

    public uint MonsterProtoId { get; init; }
    public uint MinKillCount { get; init; }

    public ImmutableArray<Drop> Drops
    {
        get => [.. _drops];
        init => _drops = [.. value];
    }

    public ImmutableArray<uint> Probabilities
    {
        get => [.. _probabilities];
        init => _probabilities = [.. value];
    }

    public void AddDrop(uint itemProtoId, uint count, uint dropChance, uint rareDropChance)
    {
        // the running sum of the weights, like the original: the first entry at or past a draw is the pick
        _probabilities.Add(_probabilities.Count == 0 ? dropChance : _probabilities[^1] + dropChance);
        _drops.Add(new Drop
        {
            ItemProtoId = itemProtoId,
            Amount = count,
            Chance = rareDropChance
        });
    }

    public bool IsEmpty => _probabilities.Count == 0;

    public int GetOneIndex(Random random)
    {
        ArgumentNullException.ThrowIfNull(random);
        var n = random.Next(1, (int)_probabilities[^1] + 1);
        for (var i = 0; i < _probabilities.Count; i++)
        {
            if (_probabilities[i] >= n) return i;
        }

        return _probabilities.Count - 1;
    }

    public Drop? GetDrop(Random random)
    {
        if (IsEmpty)
        {
            return null;
        }

        var index = GetOneIndex(random);
        return _drops[index];
    }
}

public class DropItemGroup : MonsterDropContainer
{
    public class Drop
    {
        public uint ItemProtoId { get; init; }
        public uint Amount { get; init; }
        public float Chance { get; init; }
    }

    public uint MonsterProtoId { get; init; }
    public ImmutableArray<Drop> Drops { get; init; } = [];
}

public class LevelItemGroup : MonsterDropContainer
{
    public class Drop
    {
        public uint ItemProtoId { get; init; }
        public uint Amount { get; init; }
        public float Chance { get; init; }
    }

    public uint MonsterProtoId { get; init; }
    public uint LevelLimit { get; init; }
    public ImmutableArray<Drop> Drops { get; init; } = [];
}