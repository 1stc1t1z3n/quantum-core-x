using System.Text;
using AwesomeAssertions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.FileProviders.Physical;
using Microsoft.Extensions.Logging;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Game.Types.Monsters;
using QuantumCore.API.Game.World;
using QuantumCore.Game;
using QuantumCore.Game.Drops;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Services;
using QuantumCore.Game.World;
using Xunit;

namespace Core.Tests;

public class ParserTests
{
    private const float CHANCE_ALLOWED_APPROXIMATION = 0.00005f;

    private readonly ParserService _parserService;

    public ParserTests()
    {
        var fileProvider = Substitute.For<IFileProvider>();
        fileProvider.GetFileInfo(Arg.Any<string>())
            .Returns(call => new PhysicalFileInfo(new FileInfo(call.Arg<string>()!)));
        _parserService = new ParserService(Substitute.For<ILoggerFactory>(), fileProvider);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    [Theory]
    [InlineData("//r	751	311	10	10	0	0	5s	100	1	101")]
    [InlineData("	//r	751	311	10	10	0	0	5s	100	1	101")]
    [InlineData("	")]
    [InlineData("")]
    [InlineData("//")]
    public void Spawn_Null(string input)
    {
        var result = _parserService.GetSpawnFromLine(input);

        result.Should().BeNull();
    }

    [Fact]
    public void Spawn_Regular()
    {
        const string INPUT = "r	751	311	10	10	0	0	5s	100	1	101";
        var result = _parserService.GetSpawnFromLine(INPUT);

        result.Should().BeEquivalentTo(new SpawnPoint
        {
            Type = ESpawnPointType.GROUP_COLLECTION,
            IsAggressive = false,
            X = 751,
            Y = 311,
            RangeX = 10,
            RangeY = 10,
            Direction = 0,
            MaxAmount = 1,
            Chance = 100,
            Monster = 101,
            RespawnTime = 5
        });
    }

    [Fact]
    public void Spawn_GroupAggressive()
    {
        const string INPUT = "ga	188	470	10	10	0	0	0s	100	1	1005";
        var result = _parserService.GetSpawnFromLine(INPUT);

        result.Should().BeEquivalentTo(new SpawnPoint
        {
            Type = ESpawnPointType.GROUP,
            IsAggressive = true,
            X = 188,
            Y = 470,
            RangeX = 10,
            RangeY = 10,
            Direction = 0,
            MaxAmount = 1,
            Chance = 100,
            Monster = 1005,
            RespawnTime = 0
        });
    }

    [Fact]
    public async Task Group_RegularAsync()
    {
        using var input = GetStreamReader("""
                                          Group	Test
                                          {
                                              Vnum	101
                                              Leader	Test	101
                                              1	Test	101
                                              2	Test	101
                                          }
                                          """);

        var groups = await _parserService.ParseFileGroupsAsync(input, TestContext.Current.CancellationToken);

        var result = groups.Select(x => x.ToSpawnGroup()).FirstOrDefault();

        result.Should().BeEquivalentTo(new SpawnGroup
        {
            Name = "Test",
            Id = 101,
            Leader = 101,
            Members = [new SpawnMember { Id = 101 }, new SpawnMember { Id = 101 }]
        });
    }

    [Fact]
    public async Task Group_WhitespaceAsync()
    {
        using var input = GetStreamReader("""
                                          Group   GroupName
                                          {
                                          	Vnum    2430
                                          		Leader  Leader    2493
                                          		1   Mob1  2492
                                          		2   Mob2  2414
                                          		3   Mob2  2414
                                          		4   Mob3  2411
                                          		5   Mob3  2411
                                          		6   Mob3  2411
                                          }
                                          """);

        var groups = await _parserService.ParseFileGroupsAsync(input, TestContext.Current.CancellationToken);

        var result = groups.Select(x => x.ToSpawnGroup()).FirstOrDefault();

        result.Should().BeEquivalentTo(new SpawnGroup
        {
            Name = "GroupName",
            Id = 2430,
            Leader = 2493,
            Members =
            [
                new SpawnMember { Id = 2492 },
                new SpawnMember { Id = 2414 },
                new SpawnMember { Id = 2414 },
                new SpawnMember { Id = 2411 },
                new SpawnMember { Id = 2411 },
                new SpawnMember { Id = 2411 }
            ]
        });
    }

    [Fact]
    public async Task Group_WhitespaceInsteadOfTabAsync()
    {
        using var input = GetStreamReader("""
                                          Group	GroupName
                                          {
                                          	Vnum	2430
                                          	Leader	Leader	2493
                                          	1	Mob1	2447
                                          	2	Mob2 2447
                                          	3	Mob 3	2513
                                          }
                                          """);

        var groups = await _parserService.ParseFileGroupsAsync(input, TestContext.Current.CancellationToken);

        var result = groups.Select(x => x.ToSpawnGroup()).FirstOrDefault();

        result.Should().BeEquivalentTo(new SpawnGroup
        {
            Name = "GroupName",
            Id = 2430,
            Leader = 2493,
            Members =
            [
                new SpawnMember { Id = 2447 }, new SpawnMember { Id = 2447 }, new SpawnMember { Id = 2513 }
            ]
        });
    }

    [Fact]
    public async Task GroupCollection_RegularAsync()
    {
        using var input = GetStreamReader("""
                                          Group	a1_01
                                          {
                                          	Vnum	101
                                          	1	101	1
                                          	2	171	1
                                          }
                                          """);

        var groups = await _parserService.ParseFileGroupsAsync(input, TestContext.Current.CancellationToken);

        var result = groups.Select(x => x.ToSpawnGroupCollection()).FirstOrDefault();

        result.Should().BeEquivalentTo(new SpawnGroupCollection
        {
            Name = "a1_01",
            Id = 101,
            Groups =
            [
                new SpawnGroupCollectionMember { Id = 101, Probability = 1 },
                new SpawnGroupCollectionMember { Id = 171, Probability = 1 }
            ]
        });
    }

    [Fact]
    public async Task GroupCollection_MultipleAsync()
    {
        using var input = GetStreamReader("""
                                          Group	a1_01
                                          {
                                          	Vnum	101
                                          	1	101	1
                                          	2	171	1
                                          }

                                          Group	a1_02
                                          {
                                          	Vnum	102
                                          	1	102	1
                                          	2	171	1
                                          }
                                          """);

        var groups = await _parserService.ParseFileGroupsAsync(input, TestContext.Current.CancellationToken);

        var result = groups.Select(x => x.ToSpawnGroupCollection()).FirstOrDefault();

        result.Should().BeEquivalentTo(new SpawnGroupCollection
        {
            Name = "a1_01",
            Id = 101,
            Groups =
            [
                new SpawnGroupCollectionMember { Id = 101, Probability = 1 },
                new SpawnGroupCollectionMember { Id = 171, Probability = 1 }
            ]
        });
    }

    [Fact]
    public async Task GroupCollection_EmptyLinesAsync()
    {
        using var input = GetStreamReader("""
                                          Group	a1_01
                                          {
                                          	Vnum	101
                                          	1	101	1
                                          	2	171	1
                                          }


                                          """);

        var groups = await _parserService.ParseFileGroupsAsync(input, TestContext.Current.CancellationToken);

        var result = groups.Select(x => x.ToSpawnGroupCollection()).FirstOrDefault();

        result.Should().BeEquivalentTo(new SpawnGroupCollection
        {
            Name = "a1_01",
            Id = 101,
            Groups =
            [
                new SpawnGroupCollectionMember { Id = 101, Probability = 1 },
                new SpawnGroupCollectionMember { Id = 171, Probability = 1 }
            ]
        });
    }

    [Fact]
    public async Task GroupCollection_EmptyLinesInsideAsync()
    {
        using var input = GetStreamReader("""
                                          Group	a1_05
                                          {
                                          	Vnum	105

                                          	1	112	1
                                          	2	113	1
                                          }
                                          """);

        var groups = await _parserService.ParseFileGroupsAsync(input, TestContext.Current.CancellationToken);

        var result = groups.Select(x => x.ToSpawnGroupCollection()).FirstOrDefault();

        result.Should().BeEquivalentTo(new SpawnGroupCollection
        {
            Name = "a1_05",
            Id = 105,
            Groups =
            [
                new SpawnGroupCollectionMember { Id = 112, Probability = 1 },
                new SpawnGroupCollectionMember { Id = 113, Probability = 1 }
            ]
        });
    }

    [Fact]
    public async Task GroupCollection_WithoutAmountAsync()
    {
        using var input = GetStreamReader("""
                                          Group	a1_05
                                          {
                                          	Vnum	105
                                          	1	112
                                          }
                                          """);

        var groups = await _parserService.ParseFileGroupsAsync(input, TestContext.Current.CancellationToken);

        var result = groups.Select(x => x.ToSpawnGroupCollection()).FirstOrDefault();

        result.Should().BeEquivalentTo(new SpawnGroupCollection
        {
            Name = "a1_05", Id = 105, Groups =
            [
                new SpawnGroupCollectionMember { Id = 112, Probability = 1 }
            ]
        });
    }

    [Fact]
    public async Task GroupCollection_NoContentAsync()
    {
        using var input = GetStreamReader("""

                                          """);

        var groups = await _parserService.ParseFileGroupsAsync(input, TestContext.Current.CancellationToken);

        var result = groups.Select(x => x.ToSpawnGroup()).FirstOrDefault();

        result.Should().BeNull();
    }

    private static StreamReader GetStreamReader(string input)
    {
        return new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(input)));
    }

    [Fact]
    public async Task Drop_MobGroupItem_SingleDrop_SingleGroupAsync()
    {
        using var input = GetStreamReader("""
                                          Group	Abc
                                          {
                                          	Mob	101
                                          	Type	drop
                                          	1	10	1	0.09
                                          }
                                          """);

        var itemManager = Substitute.For<IItemManager>();

        var groups = await _parserService.ParseFileGroupsAsync(input, TestContext.Current.CancellationToken);

        var mobDrops = groups.Select(x => _parserService.ParseMobGroup(x, itemManager)).ToList();

        groups.Should().HaveCount(1);
        groups[0].Should().BeEquivalentTo(new ParserService.DataFileGroup
        {
            Name = "Abc",
            Fields = { { "Mob", "101" }, { "Type", "drop" } },
            Data = { new List<string>() { "1", "10", "1", "0.09" } }
        });
        mobDrops.Should().HaveCount(1);
        mobDrops[0].Should().NotBeNull();
        mobDrops[0].Should().BeEquivalentTo(new DropItemGroup
        {
            MonsterProtoId = 101,
            Drops =
            [
                new DropItemGroup.Drop { ItemProtoId = 10, Amount = 1, Chance = 0.09f * 10000.0f }
            ]
        });
    }

    [Fact]
    public async Task Drop_MobGroupItem_SingleDrop_MultipleGroupAsync()
    {
        using var input = GetStreamReader("""
                                          Group	Abc
                                          {
                                          	Mob	101
                                          	Type	drop
                                          	1	10	1	0.09
                                          }
                                          Group	Def
                                          {
                                          	Mob	102
                                          	Type	drop
                                          	1	11	2	0.05
                                          }
                                          """);

        var itemManager = Substitute.For<IItemManager>();

        var groups = await _parserService.ParseFileGroupsAsync(input, TestContext.Current.CancellationToken);

        var mobDrops = groups.Select(x => _parserService.ParseMobGroup(x, itemManager)).ToList();

        groups.Should().HaveCount(2);
        groups[0].Should().BeEquivalentTo(new ParserService.DataFileGroup
        {
            Name = "Abc",
            Fields = { { "Mob", "101" }, { "Type", "drop" } },
            Data = { new List<string>() { "1", "10", "1", "0.09" } }
        });
        groups[1].Should().BeEquivalentTo(new ParserService.DataFileGroup
        {
            Name = "Def",
            Fields = { { "Mob", "102" }, { "Type", "drop" } },
            Data = { new List<string>() { "1", "11", "2", "0.05" } }
        });

        mobDrops.Should().HaveCount(2);
        mobDrops[0].Should().NotBeNull();
        mobDrops[0].Should().BeEquivalentTo(new DropItemGroup
        {
            MonsterProtoId = 101,
            Drops =
            [
                new DropItemGroup.Drop { ItemProtoId = 10, Amount = 1, Chance = 0.09f * 10000.0f }
            ]
        });
        mobDrops[1].Should().NotBeNull();
        mobDrops[1].Should().BeEquivalentTo(new DropItemGroup
        {
            MonsterProtoId = 102,
            Drops =
            [
                new DropItemGroup.Drop { ItemProtoId = 11, Amount = 2, Chance = 0.05f * 10000.0f }
            ]
        });
    }

    [Fact]
    public async Task Drop_MobGroupItem_MultipleDrop_SingleGroupAsync()
    {
        using var input = GetStreamReader("""
                                          Group	Abc
                                          {
                                          	Mob	101
                                          	Type	drop
                                          	1	10	1	0.09
                                          	2	11	2	1
                                          }
                                          """);

        var itemManager = Substitute.For<IItemManager>();

        var groups = await _parserService.ParseFileGroupsAsync(input, TestContext.Current.CancellationToken);

        var mobDrops = groups.Select(x => _parserService.ParseMobGroup(x, itemManager)).ToList();

        groups.Should().HaveCount(1);
        groups[0].Should().BeEquivalentTo(new ParserService.DataFileGroup
        {
            Name = "Abc",
            Fields = { { "Mob", "101" }, { "Type", "drop" } },
            Data = { new List<string>() { "1", "10", "1", "0.09" }, new List<string>() { "2", "11", "2", "1" } }
        });
        mobDrops.Should().HaveCount(1);
        mobDrops[0].Should().NotBeNull();
        mobDrops[0].Should().BeEquivalentTo(new DropItemGroup
        {
            MonsterProtoId = 101,
            Drops =
            [
                new DropItemGroup.Drop { ItemProtoId = 10, Amount = 1, Chance = 0.09f * 10000.0f },
                new DropItemGroup.Drop { ItemProtoId = 11, Amount = 2, Chance = 1.0f * 10000.0f }
            ]
        });
    }

    [Fact]
    public async Task Drop_MobGroupItem_MultipleDrop_MultipleGroupAsync()
    {
        using var input = GetStreamReader("""
                                          Group	Abc
                                          {
                                          	Mob	101
                                          	Type	drop
                                          	1	10	1	0.09
                                          	2	11	2	0.05
                                          }
                                          Group	Def
                                          {
                                          	Mob	102
                                          	Type	drop
                                          	1	11	2	0.05
                                          	2	10	1	0.09
                                          }
                                          """);

        var itemManager = Substitute.For<IItemManager>();

        var groups = await _parserService.ParseFileGroupsAsync(input, TestContext.Current.CancellationToken);

        var mobDrops = groups.Select(x => _parserService.ParseMobGroup(x, itemManager)).ToList();

        groups.Should().HaveCount(2);
        groups[0].Should().BeEquivalentTo(new ParserService.DataFileGroup
        {
            Name = "Abc",
            Fields = { { "Mob", "101" }, { "Type", "drop" } },
            Data = { new List<string>() { "1", "10", "1", "0.09" }, new List<string>() { "2", "11", "2", "0.05" } }
        });
        groups[1].Should().BeEquivalentTo(new ParserService.DataFileGroup
        {
            Name = "Def",
            Fields = { { "Mob", "102" }, { "Type", "drop" } },
            Data = { new List<string>() { "1", "11", "2", "0.05" }, new List<string>() { "2", "10", "1", "0.09" } }
        });

        mobDrops.Should().HaveCount(2);
        mobDrops[0].Should().NotBeNull();
        mobDrops[0].Should().BeEquivalentTo(new DropItemGroup
        {
            MonsterProtoId = 101,
            Drops =
            [
                new DropItemGroup.Drop { ItemProtoId = 10, Amount = 1, Chance = 0.09f * 10000.0f },
                new DropItemGroup.Drop { ItemProtoId = 11, Amount = 2, Chance = 0.05f * 10000.0f }
            ]
        });
        mobDrops[1].Should().NotBeNull();
        mobDrops[1].Should().BeEquivalentTo(new DropItemGroup
        {
            MonsterProtoId = 102,
            Drops =
            [
                new DropItemGroup.Drop { ItemProtoId = 11, Amount = 2, Chance = 0.05f * 10000.0f },
                new DropItemGroup.Drop { ItemProtoId = 10, Amount = 1, Chance = 0.09f * 10000.0f }
            ]
        });
    }

    [Fact]
    public async Task Drop_LevelItem_SingleDrop_SingleGroupAsync()
    {
        using var input = GetStreamReader("""
                                          Group	Abc
                                          {
                                              Level_limit	75
                                          	Mob	101
                                          	Type	limit
                                          	1	10	1	0.09
                                          }
                                          """);

        var itemManager = Substitute.For<IItemManager>();

        var groups = await _parserService.ParseFileGroupsAsync(input, TestContext.Current.CancellationToken);

        var mobDrops = groups.Select(x => _parserService.ParseMobGroup(x, itemManager)).ToList();

        groups.Should().HaveCount(1);
        groups[0].Should().BeEquivalentTo(new ParserService.DataFileGroup
        {
            Name = "Abc",
            Fields = { { "Level_limit", "75" }, { "Mob", "101" }, { "Type", "limit" } },
            Data = { new List<string>() { "1", "10", "1", "0.09" } }
        });
        mobDrops.Should().HaveCount(1);
        mobDrops[0].Should().NotBeNull();
        mobDrops[0].Should().BeEquivalentTo(new LevelItemGroup
        {
            MonsterProtoId = 101,
            LevelLimit = 75,
            Drops =
            [
                new LevelItemGroup.Drop { ItemProtoId = 10, Amount = 1, Chance = 0.09f * 10000.0f }
            ]
        });
    }

    [Fact]
    public async Task Drop_LevelItem_SingleDrop_MultipleGroupAsync()
    {
        using var input = GetStreamReader("""
                                          Group	Abc
                                          {
                                              Level_limit	75
                                          	Mob	101
                                          	Type	limit
                                          	1	10	1	0.09
                                          }
                                          Group	Def
                                          {
                                              Level_limit	75
                                          	Mob	102
                                          	Type	limit
                                          	1	11	2	0.05
                                          }
                                          """);

        var itemManager = Substitute.For<IItemManager>();

        var groups = await _parserService.ParseFileGroupsAsync(input, TestContext.Current.CancellationToken);

        var mobDrops = groups.Select(x => _parserService.ParseMobGroup(x, itemManager)).ToList();

        groups.Should().HaveCount(2);
        groups[0].Should().BeEquivalentTo(new ParserService.DataFileGroup
        {
            Name = "Abc",
            Fields = { { "Level_limit", "75" }, { "Mob", "101" }, { "Type", "limit" } },
            Data = { new List<string>() { "1", "10", "1", "0.09" } }
        });
        groups[1].Should().BeEquivalentTo(new ParserService.DataFileGroup
        {
            Name = "Def",
            Fields = { { "Level_limit", "75" }, { "Mob", "102" }, { "Type", "limit" } },
            Data = { new List<string>() { "1", "11", "2", "0.05" } }
        });
        mobDrops.Should().HaveCount(2);
        mobDrops[0].Should().NotBeNull();
        mobDrops[0].Should().BeEquivalentTo(new LevelItemGroup
        {
            MonsterProtoId = 101,
            LevelLimit = 75,
            Drops =
            [
                new LevelItemGroup.Drop { ItemProtoId = 10, Amount = 1, Chance = 0.09f * 10000.0f }
            ]
        });
        mobDrops[1].Should().NotBeNull();
        mobDrops[1].Should().BeEquivalentTo(new LevelItemGroup
        {
            MonsterProtoId = 102,
            LevelLimit = 75,
            Drops =
            [
                new LevelItemGroup.Drop { ItemProtoId = 11, Amount = 2, Chance = 0.05f * 10000.0f }
            ]
        });
    }

    [Fact]
    public async Task Drop_LevelItem_MultipleDrop_SingleGroupAsync()
    {
        using var input = GetStreamReader("""
                                          Group	Abc
                                          {
                                              Level_limit	75
                                          	Mob	101
                                          	Type	limit
                                          	1	10	1	0.09
                                          	2	11	2	1
                                          }
                                          """);

        var itemManager = Substitute.For<IItemManager>();

        var groups = await _parserService.ParseFileGroupsAsync(input, TestContext.Current.CancellationToken);

        var mobDrops = groups.Select(x => _parserService.ParseMobGroup(x, itemManager)).ToList();

        groups.Should().HaveCount(1);
        groups[0].Should().BeEquivalentTo(new ParserService.DataFileGroup
        {
            Name = "Abc",
            Fields = { { "Level_limit", "75" }, { "Mob", "101" }, { "Type", "limit" } },
            Data = { new List<string>() { "1", "10", "1", "0.09" }, new List<string>() { "2", "11", "2", "1" } }
        });
        mobDrops.Should().HaveCount(1);
        mobDrops[0].Should().NotBeNull();
        mobDrops[0].Should().BeEquivalentTo(new LevelItemGroup()
        {
            MonsterProtoId = 101,
            LevelLimit = 75,
            Drops =
            [
                new LevelItemGroup.Drop { ItemProtoId = 10, Amount = 1, Chance = 0.09f * 10000.0f },
                new LevelItemGroup.Drop { ItemProtoId = 11, Amount = 2, Chance = 1.0f * 10000.0f }
            ]
        });
    }

    [Fact]
    public async Task Drop_LevelItem_MultipleDrop_MultipleGroupAsync()
    {
        using var input = GetStreamReader("""
                                          Group	Abc
                                          {
                                              Level_limit	75
                                          	Mob	101
                                          	Type	limit
                                          	1	10	1	0.09
                                          	2	11	2	1
                                          }
                                          Group	Def
                                          {
                                              Level_limit	75
                                          	Mob	102
                                          	Type	limit
                                          	1	11	2	0.05
                                          	2	10	1	0.09
                                          }
                                          """);

        var itemManager = Substitute.For<IItemManager>();

        var groups = await _parserService.ParseFileGroupsAsync(input, TestContext.Current.CancellationToken);

        var mobDrops = groups.Select(x => _parserService.ParseMobGroup(x, itemManager)).ToList();

        groups.Should().HaveCount(2);
        groups[0].Should().BeEquivalentTo(new ParserService.DataFileGroup
        {
            Name = "Abc",
            Fields = { { "Level_limit", "75" }, { "Mob", "101" }, { "Type", "limit" } },
            Data = { new List<string>() { "1", "10", "1", "0.09" }, new List<string>() { "2", "11", "2", "1" } }
        });
        groups[1].Should().BeEquivalentTo(new ParserService.DataFileGroup
        {
            Name = "Def",
            Fields = { { "Level_limit", "75" }, { "Mob", "102" }, { "Type", "limit" } },
            Data = { new List<string>() { "1", "11", "2", "0.05" }, new List<string>() { "2", "10", "1", "0.09" } }
        });
        mobDrops.Should().HaveCount(2);
        mobDrops[0].Should().NotBeNull();
        mobDrops[0].Should().BeEquivalentTo(new LevelItemGroup()
        {
            MonsterProtoId = 101,
            LevelLimit = 75,
            Drops =
            [
                new LevelItemGroup.Drop { ItemProtoId = 10, Amount = 1, Chance = 0.09f * 10000.0f },
                new LevelItemGroup.Drop { ItemProtoId = 11, Amount = 2, Chance = 1.0f * 10000.0f }
            ]
        });
        mobDrops[1].Should().NotBeNull();
        mobDrops[1].Should().BeEquivalentTo(new LevelItemGroup()
        {
            MonsterProtoId = 102,
            LevelLimit = 75,
            Drops =
            [
                new LevelItemGroup.Drop { ItemProtoId = 11, Amount = 2, Chance = 0.05f * 10000.0f },
                new LevelItemGroup.Drop { ItemProtoId = 10, Amount = 1, Chance = 0.09f * 10000.0f }
            ]
        });
    }

    [Fact]
    public async Task Drop_MonsterItem_SingleDrop_SingleGroupAsync()
    {
        using var input = GetStreamReader("""
                                          Group	Abc
                                          {
                                              Kill_drop	75
                                          	Mob	101
                                          	Type	kill
                                          	1	10	1	20	30
                                          }
                                          """);

        var itemManager = Substitute.For<IItemManager>();

        var groups = await _parserService.ParseFileGroupsAsync(input, TestContext.Current.CancellationToken);

        var mobDrops = groups.Select(x => _parserService.ParseMobGroup(x, itemManager)).ToList();

        groups.Should().HaveCount(1);
        groups[0].Should().BeEquivalentTo(new ParserService.DataFileGroup
        {
            Name = "Abc",
            Fields = { { "Kill_drop", "75" }, { "Mob", "101" }, { "Type", "kill" } },
            Data =
            {
                new List<string>()
                {
                    "1",
                    "10",
                    "1",
                    "20",
                    "30"
                }
            }
        });
        mobDrops.Should().HaveCount(1);
        mobDrops[0].Should().NotBeNull();
        mobDrops[0].Should().BeEquivalentTo(new MonsterItemGroup()
        {
            MonsterProtoId = 101,
            MinKillCount = 75,
            Probabilities = [20],
            Drops = [new MonsterItemGroup.Drop { ItemProtoId = 10, Amount = 1, Chance = 30 }]
        });
    }

    [Fact]
    public async Task Drop_MonsterItem_SingleDrop_MultipleGroupAsync()
    {
        using var input = GetStreamReader("""
                                          Group	Abc
                                          {
                                              Kill_drop	75
                                          	Mob	101
                                          	Type	kill
                                          	1	10	1	20	30
                                          }
                                          Group	Def
                                          {
                                              Kill_drop	75
                                          	Mob	102
                                          	Type	kill
                                          	1	11	2	20	30
                                          }
                                          """);

        var itemManager = Substitute.For<IItemManager>();

        var groups = await _parserService.ParseFileGroupsAsync(input, TestContext.Current.CancellationToken);

        var mobDrops = groups.Select(x => _parserService.ParseMobGroup(x, itemManager)).ToList();

        groups.Should().HaveCount(2);
        groups[0].Should().BeEquivalentTo(new ParserService.DataFileGroup
        {
            Name = "Abc",
            Fields = { { "Kill_drop", "75" }, { "Mob", "101" }, { "Type", "kill" } },
            Data =
            {
                new List<string>()
                {
                    "1",
                    "10",
                    "1",
                    "20",
                    "30"
                }
            }
        });
        groups[1].Should().BeEquivalentTo(new ParserService.DataFileGroup
        {
            Name = "Def",
            Fields = { { "Kill_drop", "75" }, { "Mob", "102" }, { "Type", "kill" } },
            Data =
            {
                new List<string>()
                {
                    "1",
                    "11",
                    "2",
                    "20",
                    "30"
                }
            }
        });
        mobDrops.Should().HaveCount(2);
        mobDrops[0].Should().NotBeNull();
        mobDrops[0].Should().BeEquivalentTo(new MonsterItemGroup()
        {
            MonsterProtoId = 101,
            MinKillCount = 75,
            Probabilities = [20],
            Drops = [new MonsterItemGroup.Drop { ItemProtoId = 10, Amount = 1, Chance = 30 }]
        });
        mobDrops[1].Should().NotBeNull();
        mobDrops[1].Should().BeEquivalentTo(new MonsterItemGroup()
        {
            MonsterProtoId = 102,
            MinKillCount = 75,
            Probabilities = [20],
            Drops = [new MonsterItemGroup.Drop { ItemProtoId = 11, Amount = 2, Chance = 30 }]
        });
    }

    [Fact]
    public async Task Drop_MonsterItem_MultipleDrop_SingleGroupAsync()
    {
        using var input = GetStreamReader("""
                                          Group	Abc
                                          {
                                              Kill_drop	75
                                          	Mob	101
                                          	Type	kill
                                          	1	10	1	20	30
                                          	2	11	2	25	35
                                          }
                                          """);

        var itemManager = Substitute.For<IItemManager>();

        var groups = await _parserService.ParseFileGroupsAsync(input, TestContext.Current.CancellationToken);

        var mobDrops = groups.Select(x => _parserService.ParseMobGroup(x, itemManager)).ToList();

        groups.Should().HaveCount(1);
        groups[0].Should().BeEquivalentTo(new ParserService.DataFileGroup
        {
            Name = "Abc",
            Fields = { { "Kill_drop", "75" }, { "Mob", "101" }, { "Type", "kill" } },
            Data =
            {
                new List<string>()
                {
                    "1",
                    "10",
                    "1",
                    "20",
                    "30"
                },
                new List<string>()
                {
                    "2",
                    "11",
                    "2",
                    "25",
                    "35"
                }
            }
        });
        mobDrops.Should().HaveCount(1);
        mobDrops[0].Should().NotBeNull();
        mobDrops[0].Should().BeEquivalentTo(new MonsterItemGroup()
        {
            MonsterProtoId = 101,
            MinKillCount = 75,
            Probabilities = [20, 45],
            Drops =
            [
                new MonsterItemGroup.Drop { ItemProtoId = 10, Amount = 1, Chance = 30 },
                new MonsterItemGroup.Drop { ItemProtoId = 11, Amount = 2, Chance = 35 }
            ]
        });
    }

    [Fact]
    public async Task Drop_MonsterItem_MultipleDrop_MultipleGroupAsync()
    {
        using var input = GetStreamReader("""
                                          Group	Abc
                                          {
                                              Kill_drop	75
                                          	Mob	101
                                          	Type	kill
                                          	1	10	1	20	30
                                          	2	11	2	25	35
                                          }
                                          Group	Def
                                          {
                                              Kill_drop	75
                                          	Mob	102
                                          	Type	kill
                                          	1	11	2	20	30
                                          	2	11	2	25	35
                                          }
                                          """);

        var itemManager = Substitute.For<IItemManager>();

        var groups = await _parserService.ParseFileGroupsAsync(input, TestContext.Current.CancellationToken);

        var mobDrops = groups.Select(x => _parserService.ParseMobGroup(x, itemManager)).ToList();

        groups.Should().HaveCount(2);
        groups[0].Should().BeEquivalentTo(new ParserService.DataFileGroup
        {
            Name = "Abc",
            Fields = { { "Kill_drop", "75" }, { "Mob", "101" }, { "Type", "kill" } },
            Data =
            {
                new List<string>()
                {
                    "1",
                    "10",
                    "1",
                    "20",
                    "30"
                },
                new List<string>()
                {
                    "2",
                    "11",
                    "2",
                    "25",
                    "35"
                }
            }
        });
        groups[1].Should().BeEquivalentTo(new ParserService.DataFileGroup
        {
            Name = "Def",
            Fields = { { "Kill_drop", "75" }, { "Mob", "102" }, { "Type", "kill" } },
            Data =
            {
                new List<string>()
                {
                    "1",
                    "11",
                    "2",
                    "20",
                    "30"
                },
                new List<string>()
                {
                    "2",
                    "11",
                    "2",
                    "25",
                    "35"
                }
            }
        });
        mobDrops.Should().HaveCount(2);
        mobDrops[0].Should().NotBeNull();
        mobDrops[0].Should().BeEquivalentTo(new MonsterItemGroup()
        {
            MonsterProtoId = 101,
            MinKillCount = 75,
            Probabilities = [20, 45],
            Drops =
            [
                new MonsterItemGroup.Drop { ItemProtoId = 10, Amount = 1, Chance = 30 },
                new MonsterItemGroup.Drop { ItemProtoId = 11, Amount = 2, Chance = 35 }
            ]
        });
        mobDrops[1].Should().NotBeNull();
        mobDrops[1].Should().BeEquivalentTo(new MonsterItemGroup()
        {
            MonsterProtoId = 102,
            MinKillCount = 75,
            Probabilities = [20, 45],
            Drops =
            [
                new MonsterItemGroup.Drop { ItemProtoId = 11, Amount = 2, Chance = 30 },
                new MonsterItemGroup.Drop { ItemProtoId = 11, Amount = 2, Chance = 35 }
            ]
        });
    }

    [Fact]
    public void MobDropGroup_Kill_InvalidKillDrop()
    {
        var input = new ParserService.DataFileGroup
        {
            Name = "Abc",
            Fields = { { "Mob", "101" }, { "Type", "Kill" }, { "Kill_drop", "0" } },
            Data = { new List<string>() { "1", "10", "1", "0.09" }, new List<string>() { "2", "11", "2", "0.05" } }
        };
        var itemManager = Substitute.For<IItemManager>();

        var result = _parserService.ParseMobGroup(input, itemManager);

        result.Should().BeNull();
    }

    [Fact]
    public void MobDropGroup_Kill_NoKillDrop()
    {
        var input = new ParserService.DataFileGroup
        {
            Name = "Abc",
            Fields = { { "Mob", "101" }, { "Type", "Kill" }, },
            Data = { new List<string>() { "1", "10", "1", "0.09" }, new List<string>() { "2", "11", "2", "0.05" } }
        };
        var itemManager = Substitute.For<IItemManager>();

        var result = _parserService.ParseMobGroup(input, itemManager);

        result.Should().BeNull();
    }

    [Fact]
    public void MobDropGroup_Kill_NoMob()
    {
        var input = new ParserService.DataFileGroup
        {
            Name = "Abc",
            Fields = { { "Type", "Kill" }, { "Kill_drop", "10" } },
            Data = { new List<string>() { "1", "10", "1", "0.09" }, new List<string>() { "2", "11", "2", "0.05" } }
        };
        var itemManager = Substitute.For<IItemManager>();

        var action = new Action(() => { _parserService.ParseMobGroup(input, itemManager); });

        Assert.Throws<MissingRequiredFieldException>(action);
    }

    [Fact]
    public void MobDropGroup_Limit_NoLevel()
    {
        var input = new ParserService.DataFileGroup
        {
            Name = "Abc",
            Fields = { { "Mob", "101" }, { "Type", "Limit" }, },
            Data = { new List<string>() { "1", "10", "1", "0.09" }, new List<string>() { "2", "11", "2", "0.05" } }
        };
        var itemManager = Substitute.For<IItemManager>();

        var action = new Action(() => { _parserService.ParseMobGroup(input, itemManager); });

        Assert.Throws<MissingRequiredFieldException>(action);
    }

    [Fact]
    public void MobDropGroup_NoType()
    {
        var input = new ParserService.DataFileGroup
        {
            Name = "Abc",
            Fields = { { "Mob", "101" }, { "Kill_drop", "10" } },
            Data = { new List<string>() { "1", "10", "1", "0.09" }, new List<string>() { "2", "11", "2", "0.05" } }
        };
        var itemManager = Substitute.For<IItemManager>();

        var action = new Action(() => { _parserService.ParseMobGroup(input, itemManager); });

        Assert.Throws<MissingRequiredFieldException>(action);
    }

    [Fact]
    public async Task CommonDrop_SingleLine_SingleDropAsync()
    {
        using var input = new StringReader("""
                                           ABC	1	15	0.08	11	5000
                                           """);

        var result = await _parserService.GetCommonDropsAsync(input, TestContext.Current.CancellationToken);

        result.Should().HaveCount(1);
        result[0].MinLevel.Should().Be(1);
        result[0].MaxLevel.Should().Be(15);
        result[0].ItemProtoId.Should().Be(11);
        result[0].Chance.Should().BeApproximately(0.08f * 10000, CHANCE_ALLOWED_APPROXIMATION);
    }

    [Fact]
    public async Task CommonDrop_SingleLineNoLabel_SingleDropAsync()
    {
        using var input = new StringReader("""
                                           	1	15	0.08	11	5000
                                           """);

        var result = await _parserService.GetCommonDropsAsync(input, TestContext.Current.CancellationToken);

        result.Should().HaveCount(1);
        result[0].MinLevel.Should().Be(1);
        result[0].MaxLevel.Should().Be(15);
        result[0].ItemProtoId.Should().Be(11);
        result[0].Chance.Should().BeApproximately(0.08f * 10000, CHANCE_ALLOWED_APPROXIMATION);
    }

    [Fact]
    public async Task CommonDrop_SingleLineInvalid_SingleDropAsync()
    {
        using var input = new StringReader("""

                                           """);

        var result = await _parserService.GetCommonDropsAsync(input, TestContext.Current.CancellationToken);

        result.Should().HaveCount(0);
    }

    [Fact]
    public async Task CommonDrop_SingleLine_MultipleDrop_WithLabelsAsync()
    {
        using var input = new StringReader("""
                                           ABC	1	15	0.08	11	5000	DEF	1	15	0.104	11	3846	GHI	1	15	0.12	11	3333	JKL	1	15	0.32	11	1250
                                           """);

        var result = await _parserService.GetCommonDropsAsync(input, TestContext.Current.CancellationToken);

        result.Should().HaveCount(4);
        result[0].MinLevel.Should().Be(1);
        result[0].MaxLevel.Should().Be(15);
        result[0].ItemProtoId.Should().Be(11);
        result[0].Chance.Should().BeApproximately(0.08f * 10000, CHANCE_ALLOWED_APPROXIMATION);

        result[1].MinLevel.Should().Be(1);
        result[1].MaxLevel.Should().Be(15);
        result[1].ItemProtoId.Should().Be(11);
        result[1].Chance.Should().BeApproximately(0.104f * 10000, CHANCE_ALLOWED_APPROXIMATION);

        result[2].MinLevel.Should().Be(1);
        result[2].MaxLevel.Should().Be(15);
        result[2].ItemProtoId.Should().Be(11);
        result[2].Chance.Should().BeApproximately(0.12f * 10000, CHANCE_ALLOWED_APPROXIMATION);

        result[3].MinLevel.Should().Be(1);
        result[3].MaxLevel.Should().Be(15);
        result[3].ItemProtoId.Should().Be(11);
        result[3].Chance.Should().BeApproximately(0.32f * 10000, CHANCE_ALLOWED_APPROXIMATION);
    }

    [Fact]
    public async Task CommonDrop_SingleLine_MultipleDropAsync()
    {
        using var input = new StringReader("""
                                           1	15	0.04	12	10000		1	15	0.052	12	7692		1	15	0.06	12	6666		1	15	0.16	12	2500
                                           """);

        var result = await _parserService.GetCommonDropsAsync(input, TestContext.Current.CancellationToken);

        result.Should().HaveCount(4);
        result[0].MinLevel.Should().Be(1);
        result[0].MaxLevel.Should().Be(15);
        result[0].ItemProtoId.Should().Be(12);
        result[0].Chance.Should().BeApproximately(0.04f * 10000, CHANCE_ALLOWED_APPROXIMATION);

        result[1].MinLevel.Should().Be(1);
        result[1].MaxLevel.Should().Be(15);
        result[1].ItemProtoId.Should().Be(12);
        result[1].Chance.Should().BeApproximately(0.052f * 10000, CHANCE_ALLOWED_APPROXIMATION);

        result[2].MinLevel.Should().Be(1);
        result[2].MaxLevel.Should().Be(15);
        result[2].ItemProtoId.Should().Be(12);
        result[2].Chance.Should().BeApproximately(0.06f * 10000, CHANCE_ALLOWED_APPROXIMATION);

        result[3].MinLevel.Should().Be(1);
        result[3].MaxLevel.Should().Be(15);
        result[3].ItemProtoId.Should().Be(12);
        result[3].Chance.Should().BeApproximately(0.16f * 10000, CHANCE_ALLOWED_APPROXIMATION);
    }

    // The kill drop picks by weight: the parser keeps the running sum and a draw 1..sum picks the first entry at or
    // past it. It used to draw below the entry count and return an index counted from the end (out of the list).
    [Theory]
    [InlineData(1, 0)]
    [InlineData(20, 0)]
    [InlineData(21, 1)]
    [InlineData(45, 1)]
    [InlineData(46, 2)]
    [InlineData(50, 2)]
    public void KillGroup_GetOneIndex_PicksByTheSumOfTheWeights(int draw, int expected)
    {
        var group = new MonsterItemGroup { MonsterProtoId = 101, MinKillCount = 1 };
        group.AddDrop(10, 1, 20, 0);
        group.AddDrop(11, 1, 25, 0);
        group.AddDrop(12, 1, 5, 0);
        var dice = new FixedRandomForDrops(draw);

        group.GetOneIndex(dice).Should().Be(expected);
        group.GetDrop(dice)!.ItemProtoId.Should().Be(10u + (uint)expected);
    }

    [Fact]
    public void KillGroup_GetOneIndex_FollowsTheWeights_AndStaysInTheList()
    {
        var group = new MonsterItemGroup { MonsterProtoId = 101, MinKillCount = 1 };
        group.AddDrop(10, 1, 1, 0);
        group.AddDrop(11, 1, 3, 0);
        var dice = new Random(12345);
        var seen = new int[2];
        for (var i = 0; i < 40_000; i++) seen[group.GetOneIndex(dice)]++;

        seen[0].Should().BeInRange(9_500, 10_500); // 1 of 4
        seen[1].Should().BeInRange(29_500, 30_500);
    }

    [Fact]
    public void MobDropGroup_Limit_KeepsTheMonster()
    {
        var input = new ParserService.DataFileGroup
        {
            Name = "Abc",
            Fields = { { "Mob", "101" }, { "Type", "limit" }, { "Level_limit", "20" } },
            Data = { new List<string>() { "1", "10", "1", "0.09" } }
        };

        var group = _parserService.ParseMobGroup(input, Substitute.For<IItemManager>());

        group.Should().BeOfType<LevelItemGroup>().Which.MonsterProtoId.Should().Be(101u);
    }

    private sealed class FixedRandomForDrops(int draw) : Random
    {
        public override int Next(int minValue, int maxValue) => Math.Clamp(draw, minValue, maxValue - 1);
    }

    // each section of a common drop line is a monster rank: pawn, super pawn, knight, super knight; a fifth is not read
    [Fact]
    public async Task CommonDrop_SectionsAreTheRanks_AnEmptyOneIsSkippedAsync()
    {
        using var input = new StringReader(
            "A\t1\t15\t0.04\t11\t1\tB\t0\t0\t0\t12\t1\tC\t1\t15\t0.06\t13\t1\tD\t1\t15\t0.16\t14\t1\tE\t1\t15\t0.2\t15\t1");

        var result = await _parserService.GetCommonDropsAsync(input, TestContext.Current.CancellationToken);

        result.Select(x => (x.Rank, x.ItemProtoId)).Should().Equal((0, 11u), (2, 13u), (3, 14u));
    }

    [Fact]
    public void KillGroup_WeightsPastIntMax_AreRefused()
    {
        var input = new ParserService.DataFileGroup
        {
            Name = "Abc",
            Fields = { { "Mob", "101" }, { "Type", "kill" }, { "Kill_drop", "1" } },
            Data =
            {
                new List<string>() { "1", "10", "1", "2000000000", "0" },
                new List<string>() { "2", "11", "1", "2000000000", "0" }
            }
        };

        _parserService.ParseMobGroup(input, Substitute.For<IItemManager>()).Should().BeNull();
    }
}