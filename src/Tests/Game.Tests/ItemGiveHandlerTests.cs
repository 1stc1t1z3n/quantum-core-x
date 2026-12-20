using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Game;
using QuantumCore.Game.PacketHandlers.Game;

namespace Game.Tests;

/// <summary>
/// ItemGive (CG 83) comes from the client: the NPC must be on the player's map and near him (2000 units, like the
/// original's CanReceiveItem), and the count one the player has in that slot (rule 3).
/// </summary>
public class ItemGiveHandlerTests
{
    private const uint NPC_VID = 7001;
    private const ushort SLOT = 3;
    private static uint _lastNpcClass = 4_000_000_000u;
    private readonly uint _npcClass = Interlocked.Increment(ref _lastNpcClass); // own NPC per test (shared events)
    private readonly IMap _map = Substitute.For<IMap>();
    private readonly IPlayerEntity _player = Substitute.For<IPlayerEntity>();
    private readonly IGameConnection _connection = Substitute.For<IGameConnection>();
    private readonly ItemInstance _item = new() { ItemId = 27001, Count = 5 };
    private int _given;
    private byte _givenCount;

    public ItemGiveHandlerTests()
    {
        _player.Map.Returns(_map);
        _player.Quests.Returns(new Dictionary<string, IQuest>());
        _player.CurrentQuest = null; // not a substitute IQuest: no dialog waits
        _player.PositionX.Returns(1000);
        _player.PositionY.Returns(1000);
        _player.GetItem(WindowType.INVENTORY, SLOT).Returns(_item);
        _connection.Player.Returns(_player);
        GameEventManager.RegisterNpcGiveEvent("test", _npcClass, (_, _, count) =>
        {
            _given++;
            _givenCount = count;
            return Task.CompletedTask;
        });
    }

    private void PutNpc(int x, EEntityType type = EEntityType.NPC, IMap? map = null)
    {
        var npc = Substitute.For<IEntity>();
        npc.Vid.Returns(NPC_VID);
        npc.EntityClass.Returns(_npcClass);
        npc.Type.Returns(type);
        npc.Map.Returns(map ?? _map);
        npc.PositionX.Returns(x);
        npc.PositionY.Returns(1000);
        _map.GetEntity(NPC_VID).Returns(npc);
    }

    private Task GiveAsync(byte count = 1, ushort slot = SLOT) =>
        new ItemGiveHandler(NullLogger<ItemGiveHandler>.Instance).ExecuteAsync(
            new GamePacketContext<ItemGive>(
                new ItemGive { TargetVid = NPC_VID, Window = WindowType.INVENTORY, Position = slot, Count = count },
                _connection));

    [Fact]
    public async Task NearNpc_ItemInTheSlot_IsGivenAsync()
    {
        PutNpc(1000 + ItemGiveHandler.GIVE_MAX_DISTANCE);

        await GiveAsync(count: 5);

        _given.Should().Be(1);
        _givenCount.Should().Be(5, "the quest gets how many of the stack were given");
    }

    [Fact]
    public async Task PartOfTheStack_GivesThatCountAsync()
    {
        PutNpc(1000);

        await GiveAsync(count: 2);

        _givenCount.Should().Be(2);
    }

    [Fact]
    public async Task DeadPlayer_IsIgnoredAsync()
    {
        PutNpc(1000);
        _player.Dead.Returns(true);

        await GiveAsync();

        _given.Should().Be(0);
    }

    [Fact]
    public async Task NpcTooFar_IsIgnoredAsync()
    {
        PutNpc(1000 + ItemGiveHandler.GIVE_MAX_DISTANCE + 1);

        await GiveAsync();

        _given.Should().Be(0);
    }

    [Fact]
    public async Task NpcOnAnotherMap_IsIgnoredAsync()
    {
        PutNpc(1000, map: Substitute.For<IMap>());

        await GiveAsync();

        _given.Should().Be(0);
    }

    [Fact]
    public async Task ToAPlayer_IsIgnoredAsync()
    {
        PutNpc(1000, EEntityType.PLAYER);

        await GiveAsync();

        _given.Should().Be(0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public async Task CountTheItemDoesNotHave_IsIgnoredAsync(byte count)
    {
        PutNpc(1000);

        await GiveAsync(count);

        _given.Should().Be(0);
    }

    [Fact]
    public async Task EmptySlot_IsIgnoredAsync()
    {
        PutNpc(1000);

        await GiveAsync(slot: SLOT + 1);

        _given.Should().Be(0);
    }
}
