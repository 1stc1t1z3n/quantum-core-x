using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.Caching;
using QuantumCore.Networking;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Extensions;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Skills;
using QuantumCore.Auth;
using QuantumCore.Auth.Persistence;
using QuantumCore.Game;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Services;
using QuantumCore.Game.World.Entities;
using QuantumCore.HeadlessClient;
using QuantumCore.Single;
using Xunit;

namespace E2E;

/// <summary>
/// The <c>Single</c> server (auth + game) in this process, with its own SQLite database in a temp folder,
/// in-memory cache and free ports, so test classes run in parallel without Docker.
/// Use it as a class fixture (one server per test class) or create one inside a test.
/// </summary>
/// <remarks>
/// The migration seed already has the account <c>admin</c> with the character <c>Admin</c> as PID 1, which is
/// the only player in the <c>Operator</c> group (<c>PermUser</c>). Characters the bots create start at PID 2.
/// The server runs in <c>Development</c>: outside it the seeded Operator grant of PID 1 is removed at startup.
/// </remarks>
public sealed class TestServer : IAsyncLifetime
{
    public const string Password = "e2e-password";

    /// <summary>Map hosted by the test server; it covers the SHINSOO start position</summary>
    public const string MapName = "metin2_map_a1";

    /// <summary>Where a new SHINSOO character (the default empire of a new account) spawns</summary>
    public const int StartX = 475000, StartY = 966100;

    /// <summary>Monster of the <c>mob_proto</c> seed: Wild Dog, level 1, 126 HP, 15 XP</summary>
    public const uint WildDog = 101;

    /// <summary>Item of the <c>item_proto</c> seed: Sword+0, one per slot</summary>
    public const uint Sword = 10;

    /// <summary>
    /// A weapon metin stone (5 % penetration) that the <c>item_proto</c> seed does not have: <see cref="SeedItems"/>
    /// adds it (F2-17)
    /// </summary>
    public const uint PenetrationStone = 28030;

    /// <summary>A body armour and a body costume (F2-05) that the <c>item_proto</c> seed does not have</summary>
    public const uint Armour = 11010, BodyCostume = 41001, TimedCostume = 41002, Sash = 85004;

    /// <summary>A bow and its arrows, not in the seed either: the archer of the E2E</summary>
    public const uint Bow = 2000, Arrows = 8000;

    /// <summary>An add bonus item (USE_ADD_ATTRIBUTE), not in the seed either (F2-17)</summary>
    public const uint AddBonus = 71085;

    /// <summary>The prism (Vidro da Perspicácia) an item link in the chat uses up, not in the seed</summary>
    public const uint Prism = 71113;

    /// <summary>Leather shoes (ARMOR_FOOTS), not in the seed either: the movement speed tests give them a bonus</summary>
    public const uint Boots = 15000;

    /// <summary>The sash cleaning scroll (USE_DETACHMENT, VALUE0 7), not in the seed either (F2-24)</summary>
    public const uint SashClean = 85009;

    /// <summary>The item that gives one <c>/stat-</c> (USE_SPECIAL), not in the seed either (S2-06)</summary>
    public const uint StatReset = 70014;

    /// <summary>Purple Potion (L), USE_ABILITY_UP: movement speed +40 for 600 s, not in the seed either</summary>
    public const uint SpeedPotion = 27105;

    /// <summary>A red potion (USE_POTION: 300 HP over time) and a quick one (USE_POTION_NODELAY: 100 HP at once)</summary>
    public const uint RedPotion = 27010, QuickPotion = 27011;

    /// <summary>The soul stone (S1-111), not in the seed either</summary>
    public const uint SoulStone = 50513;

    /// <summary>Four levels of one sword (the last has no next one) and the material of their refine set (F2-03)</summary>
    public const uint RefineSword = 5000, RefineMaterial = 9001;

    /// <summary>The refine table of the tests (<c>refine_proto.txt</c>): set 7, 10 000 yang, 60 %, 2 of the material</summary>
    public const string RefineProto = "7 10000 60 9001 2\n";

    /// <summary>The random bonus table of the tests (<c>item_attr.txt</c>): one weapon bonus, critical 1-10 %</summary>
    public const string ItemAttr = "CRITICAL_PCT 10 1 2 3 5 10 5 0 0 0 0 0 0 0\n";

    /// <summary>
    /// <c>mob_drop_item.txt</c>: the dog's drop group, 3 of an item that is not in the <c>item_proto</c> seed. A kill
    /// skips items without a proto, so no test ever gets it on the ground; the target board (F2-15) lists it.
    /// </summary>
    public const uint WildDogListedItem = 99_999;

    public const byte WildDogListedItemCount = 3;

    // one warrior skill of group A (Three-Way Cut), for the soul stone: the columns ParserService reads
    // 1: a melee hit of a fixed 400 (the tables write the damage negative) at what is aimed at (3 hits, a packet each); 2: a spin around its user, 300 on
    // every victim within 500, 5 at most; 16: a small hit on the one aimed at and all around it, no MaxHit
    private const string SkillTable =
        "1\tThreeWayCut\t1\t1\t40\t0\tNONE\t-400\t0\t0\t0\t0\t-400\t0\tATTACK\t\tNONE\t0\t0\t\t0\t0\tMELEE\t3\t1\t500\t0\n" +
        "2\tSwordSpin\t1\t1\t40\t0\tNONE\t-300\t0\t0\t0\t60\t-300\t0\tATTACK,SELF_ONLY,SPLASH\t\tNONE\t0\t0\t\t0\t0\tMELEE\t5\t1\t0\t500\n" +
        "16\tShockwave\t1\t1\t40\t0\tNONE\t-60\t0\t0\t0\t0\t-60\t0\tATTACK,SPLASH\t\tNONE\t0\t0\t\t0\t0\tMELEE\t0\t1\t500\t500\n" +
        // 5: a charge skill, fast for 3 s and a -300 hit when used again or on a victim
        "5\tDash\t1\t1\t40\t0\tHP\t-300\t0\t0\t0\t0\t-300\t0\tATTACK,USE_MELEE_DAMAGE,SPLASH,CRUSH\t\tMOV_SPEED\t150\t3\t\t0\t0\tMELEE\t4\t1\t0\t200\n" +
        // 78: a toggle that strikes on its own, -1000 magic, 10 SP to start and 1 SP a second for 20 s
        "78\tFlameSpirit\t3\t1\t40\t0\tHP\t-1000\t10\t20\t1\t0\t-1000\t0\tATTACK,COMPUTE_MAGIC_DAMAGE,SPLASH,TOGGLE\t\tNONE\t0\t0\t\t0\t0\tMAGIC\t1\t1\t800\t0\n" +
        // one attack skill for each of the other classes: 32 (ninja), 61 (sura), 93 (shaman), and the chain lightning 108
        "32\tFastAttack\t2\t1\t40\t0\tHP\t-300\t0\t0\t0\t0\t-300\t0\tATTACK\t\tNONE\t0\t0\t\t0\t0\tMELEE\t3\t1\t500\t0\n" +
        "61\tFingerStrike\t3\t1\t40\t0\tHP\t-300\t0\t0\t0\t0\t-300\t0\tATTACK\t\tNONE\t0\t0\t\t0\t0\tMELEE\t3\t1\t500\t0\n" +
        "93\tDragonRoar\t4\t1\t40\t0\tHP\t-300\t0\t0\t0\t0\t-300\t0\tATTACK\t\tNONE\t0\t0\t\t0\t0\tMAGIC\t3\t1\t500\t0\n" +
        "108\tLightningClaw\t4\t1\t40\t0\tHP\t-40*(1-chain*0.13)\t0\t0\t0\t0\t-40*(1-chain*0.13)\t0\tATTACK\t\tNONE\t0\t0\t\t0\t0\tMAGIC\t7\t0.8\t2500\t0\n" +
        // 17: a hit that throws its victim; 109: heals 50 HP and always cures; 110: +20 speed for a minute, on a party member
        "17\tBash\t1\t1\t40\t0\tNONE\t-30\t0\t0\t0\t0\t-30\t0\tATTACK,CRUSH\t\tNONE\t0\t0\t\t0\t0\tMELEE\t1\t1\t500\t0\n" +
        "109\tCure\t1\t1\t40\t0\tHP\t50\t0\t0\t0\t0\t50\t0\tREMOVE_BAD_AFFECT\t\tNONE\t100\t0\t\t0\t0\tNORMAL\t1\t1\t1000\t0\n" +
        "110\tSwiftness\t1\t1\t40\t0\tMOV_SPEED\t20\t0\t60\t0\t0\t20\t0\t\t\tNONE\t0\t0\t\t0\t0\tNORMAL\t1\t1\t1000\t0\n";

    private const string MobDropItems = "Group\tDog\n{\n\tMob\t101\n\tType\tdrop\n\t1\t99999\t3\t0.0001\n}\n";

    /// <summary>Needed XP per level in the <c>exp.csv</c> seed (level 1 needs 300)</summary>
    private const string ExperienceTable = "300\n800\n1500\n2500\n4300\n";

    public static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan ConditionTimeout = TimeSpan.FromSeconds(10);

    private readonly string _dataDir = Directory.CreateTempSubdirectory("qc-e2e-").FullName;
    private readonly CapturingLoggerProvider _logs = new();
    private IHost? _host;
    private bool _stopped;

    public IServiceProvider Services => _host?.Services ?? throw new InvalidOperationException("Not started");
    public IPEndPoint Auth { get; private set; } = null!;
    public IPEndPoint Game { get; private set; } = null!;
    public IWorld World => Services.GetRequiredService<IWorld>();

    /// <summary>Picks the ports of each start attempt; tests replace it to take a port before the server binds it</summary>
    internal Func<(ushort Auth, ushort Game)> FreePorts { get; init; } = GetFreePorts;

    /// <summary>Holds the auth's bind this long into its ExecuteAsync, so it comes after StartAsync returned on every
    /// OS (as the .NET 10 BackgroundService runs it in CI): a test of the start retry</summary>
    internal TimeSpan AuthBindDelay { get; init; }

    /// <summary>Applied to the hosting options of each mode (auth, game), e.g. a short idle timeout</summary>
    internal Action<string, HostingOptions> Hosting { get; init; } = (_, _) => { };

    /// <summary>Starts without <c>refine_proto.txt</c>: item refining is off (F2-03)</summary>
    internal bool WithoutRefineData { get; init; }

    /// <summary>Applied to the game options, e.g. the chat limits back on</summary>
    internal Action<GameOptions> GameSettings { get; init; } = _ => { };

    /// <summary>Extra configuration values, e.g. the management API's address and credentials</summary>
    internal IReadOnlyDictionary<string, string?> Configuration { get; init; } = new Dictionary<string, string?>();

    /// <summary>Applied last to the services, e.g. to put a cache that fails or a save that waits in their place</summary>
    internal Action<IServiceCollection> ReplaceServices { get; init; } = _ => { };

    /// <summary>Time from building the host until the game server accepts logins</summary>
    public TimeSpan StartupTime { get; private set; }

    /// <summary>Everything the server logged at Information or above, as "Level Category: message"</summary>
    public IReadOnlyCollection<string> Logs => _logs.Messages;

    public async ValueTask InitializeAsync()
    {
        var stopwatch = Stopwatch.StartNew();

        // Minimal seed, no client data:
        // - one local map over the SHINSOO start (without atlasinfo.txt the default atlas puts this map elsewhere
        //   and a new player never joins the world);
        // - the one-entry protos that Game.Tests reads (Fixtures/), linked into Seed/ by E2E.csproj;
        // - an experience table, without which kills give no XP;
        // - one drop group for the dog (target info).
        await File.WriteAllTextAsync(Path.Combine(_dataDir, "atlasinfo.txt"), $"{MapName} 409600 896000 4 5\n");
        await File.WriteAllTextAsync(Path.Combine(_dataDir, "exp.csv"), ExperienceTable);
        await File.WriteAllTextAsync(Path.Combine(_dataDir, "mob_drop_item.txt"), MobDropItems);
        await File.WriteAllTextAsync(Path.Combine(_dataDir, "item_attr.txt"), ItemAttr);
        if (!WithoutRefineData) await File.WriteAllTextAsync(Path.Combine(_dataDir, "refine_proto.txt"), RefineProto);
        await File.WriteAllTextAsync(Path.Combine(_dataDir, "skilltable.txt"), SkillTable);
        foreach (var proto in new[] { "item_proto", "mob_proto" })
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Seed", proto), Path.Combine(_dataDir, proto));
        }

        using var cts = new CancellationTokenSource(StartTimeout);
        for (var attempt = 1; ; attempt++)
        {
            var (authPort, gamePort) = FreePorts();
            Auth = new IPEndPoint(IPAddress.Loopback, authPort);
            Game = new IPEndPoint(IPAddress.Loopback, gamePort);
            _host = BuildHost(authPort, gamePort);
            await SingleHost.MigrateAsync(_host.Services, cts.Token);
            try
            {
                // both servers bind their port in ExecuteAsync, which can run after StartAsync returned (the auth's in
                // CI on Linux, the game's always: after the world is loaded): a taken port shows up while waiting
                await _host.StartAsync(cts.Token);
                await WaitForListeningAsync(auth: true, cts.Token);
                await WaitForListeningAsync(auth: false, cts.Token);
                break;
            }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.AddressAlreadyInUse && attempt < 3)
            {
                // a free port was taken before the server bound it (by another server or a bot connection
                // of another test class): try again with other ports
                await DiscardFailedHostAsync(cts.Token);
            }
        }

        StartupTime = stopwatch.Elapsed;
    }

    /// <summary>
    /// Stops and drops the host of a failed start attempt. Host.StopAsync rethrows the bind error of the failed
    /// BackgroundService, which here is expected and already handled; without the catch the
    /// retry threw that instead of trying other ports. _host goes back to null so DisposeAsync doesn't stop a disposed
    /// host (its servers' CancellationTokenSource is disposed: ObjectDisposedException).
    /// </summary>
    private async Task DiscardFailedHostAsync(CancellationToken cancellationToken)
    {
        var host = _host!;
        _host = null;
        try
        {
            await host.StopAsync(cancellationToken);
        }
        catch (Exception e) when (e is SocketException ||
                                  e is AggregateException { InnerExceptions: var inner } &&
                                  inner.All(x => x is SocketException))
        {
            // the bind error the caller is retrying (alone, or in an AggregateException with other failures)
        }
        finally
        {
            host.Dispose();
        }
    }

    /// <summary>Until the auth (or the game) server listens (IServerBase.Listening); if its ExecuteAsync fails first,
    /// rethrows why. The auth's failed bind went unseen before (CI of #176): its tests then logged into another test
    /// class's server, which had taken the port, and got WRONGPWD</summary>
    private async Task WaitForListeningAsync(bool auth, CancellationToken cancellationToken)
    {
        var server = auth
            ? _host!.Services.GetServices<IHostedService>().OfType<AuthServer>().Single()
            : (BackgroundService)_host!.Services.GetRequiredService<IGameServer>();
        var listening = ((IServerBase)server).Listening.WaitAsync(cancellationToken);
        var first = await Task.WhenAny(listening, server.ExecuteTask ?? listening);
        if (first != listening)
        {
#pragma warning disable VSTHRD003 // the task belongs to the host started above
            await first;
#pragma warning restore VSTHRD003
            // the auth's ExecuteAsync ends once it listens; the game's runs until stopped
            if (!auth) throw new InvalidOperationException("The game server stopped before listening");
        }

        await listening;
    }

    /// <summary>
    /// S2-35: limits no test reaches (some send bursts a player never sends, 30 jumps back to back), so the limiter
    /// still runs in every E2E; PacketLimitTests uses the defaults
    /// </summary>
    private static PacketLimitOptions Unlimited() => new()
    {
        PerSecond = 100_000, CloseAtPerSecond = 1_000_000, PerHeaderPerSecond = 100_000, Headers = []
    };

    private IHost BuildHost(ushort authPort, ushort gamePort)
    {
        // console/file logs only from Error up (the player load logs hundreds of warnings); Logs keeps Information
        var builder = SingleHost.CreateBuilder(["--environment=Development", "--Serilog:MinimumLevel:Default=Error"]);
        // database.db and the game data are read through the content root
        builder.Environment.ContentRootPath = _dataDir;
        // The appsettings.json of Single (copied to bin) also lists b1 and c1; only the maps in atlasinfo.txt
        // are created, so this server hosts a1 alone. Set here so it does not depend on that file.
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["maps:0"] = MapName });
        builder.Configuration.AddInMemoryCollection(Configuration);
        builder.Services.Configure<HostingOptions>(HostingOptions.MODE_GAME, opts =>
        {
            opts.Port = gamePort;
            opts.MaxConnectionsPerIp = 0; // every bot is on 127.0.0.1; a test that wants the limit sets it in Hosting
            // and the refused TokenLogins of some tests count on it: a limit no test reaches, so the count still runs
            opts.MaxLoginFailuresPerIp = 10_000;
            opts.PacketLimits = Unlimited();
            Hosting(HostingOptions.MODE_GAME, opts);
        });
        builder.Services.Configure<HostingOptions>(HostingOptions.MODE_AUTH, opts =>
        {
            opts.Port = authPort;
            opts.MaxConnectionsPerIp = 0;
            opts.MaxLoginFailuresPerIp = 10_000;
            opts.PacketLimits = Unlimited();
            Hosting(HostingOptions.MODE_AUTH, opts);
        });
        builder.Services.Configure<GameOptions>(opts =>
        {
            // SyncAsync's lines come faster than anyone types: a limit no test reaches, so the check still runs
            opts.Chat.FloodLinesPerWindow = 10_000;
            opts.Chat.WhispersPerBurst = 10_000;
            opts.Chat.CommandsPerWindow = 10_000;
            GameSettings(opts);
        });
        builder.Logging.AddProvider(_logs);
        if (AuthBindDelay > TimeSpan.Zero)
        {
            builder.Services.Remove(builder.Services.Single(x =>
                x.ServiceType == typeof(IHostedService) && x.ImplementationType == typeof(AuthServer)));
            var delay = AuthBindDelay;
            builder.Services.AddHostedService(provider => ActivatorUtilities.CreateInstance<LateAuthServer>(provider, delay));
        }

        var items = builder.Services.Single(x => x.ServiceType == typeof(IItemManager) && !x.IsKeyedService);
        builder.Services.Remove(items);
        builder.Services.AddSingleton<IItemManager>(provider =>
            new SeedItems((IItemManager)ActivatorUtilities.CreateInstance(provider, items.ImplementationType!)));
        ReplaceServices(builder.Services);
        return builder.Build();
    }

    /// <summary>The server's item protos plus the ones the tests need beyond the seed (still loaded as ILoadable)</summary>
    private sealed class SeedItems(IItemManager items) : IItemManager, ILoadable
    {
        private static readonly ItemData Stone = new()
        {
            Id = PenetrationStone, Name = "Stone of Penetration+0", Size = 1, Type = (byte)EItemType.METIN,
            WearFlags = (uint)EWearFlags.WEAPON, Values = [0, 0, 0, 0, 0, 3],
            Applies = [new ItemApplyData { Type = (byte)EApplyType.PENETRATE_PCT, Value = 5 }],
        };

        private static readonly ItemData Add = new()
        {
            Id = AddBonus, Name = "Reinforce Item", Size = 1, Type = (byte)EItemType.USE, Subtype = 19,
        };

        private static readonly ItemData ArmourProto = new()
        {
            Id = Armour, Name = "Plate Armour+0", Size = 2, Type = (byte)EItemType.ARMOR,
            WearFlags = (uint)EWearFlags.BODY, Values = [0, 10, 0, 0, 0, 0],
        };

        private static readonly ItemData BodyCostumeProto = new()
        {
            Id = BodyCostume, Name = "Costume", Size = 2, Type = (byte)EItemType.COSTUME, Values = [0, 0, 0, 40031, 0, 0],
        };

        // REAL_TIME, a day: socket 0 gets its end when the tick first sees it (F2-05)
        private static readonly ItemData TimedCostumeProto = new()
        {
            Id = TimedCostume, Name = "Timed Costume", Size = 2, Type = (byte)EItemType.COSTUME,
            Values = [0, 0, 0, 40031, 0, 0],
            Limits = [new ItemLimitData { Type = (byte)ELimitType.REAL_TIME, Value = 86400 }],
        };

        private static readonly ItemData SashCleanProto = new()
        {
            Id = SashClean, Name = "Certificate of Reversal+", Size = 1, Type = (byte)EItemType.USE, Subtype = 14,
            Values = [7, 0, 0, 0, 0, 0],
        };

        private static readonly ItemData SashProto = new()
        {
            Id = Sash, Name = "Sash", Size = 1, Type = (byte)EItemType.COSTUME,
            Subtype = (byte)EItemSubtype.COSTUME_SASH, Values = [4, 0, 0, 0, 0, 0],
        };

        private static readonly ItemData StatResetProto = new()
        {
            Id = StatReset, Name = "Stat Reset", Size = 1, Type = (byte)EItemType.USE, Subtype = 10,
        };

        private static readonly ItemData BootsProto = new()
        {
            Id = Boots, Name = "Leather Shoes", Size = 2, Type = (byte)EItemType.ARMOR, Subtype = 4,
            WearFlags = (uint)EWearFlags.SHOES, Values = [0, 0, 0, 0, 0, 0],
        };

        private static readonly ItemData BowProto = new()
        {
            Id = Bow, Name = "Bow+0", Size = 2, Type = (byte)EItemType.WEAPON, Subtype = (byte)EWeaponType.BOW,
            WearFlags = (uint)EWearFlags.WEAPON, Values = [0, 0, 0, 15, 19, 0],
        };

        private static readonly ItemData ArrowsProto = new()
        {
            Id = Arrows, Name = "Arrow", Size = 1, Type = (byte)EItemType.WEAPON, Subtype = (byte)EWeaponType.ARROW,
            WearFlags = (uint)EWearFlags.ARROW, Values = [0, 0, 0, 3, 0, 0],
        };

        private static readonly ItemData SpeedPotionProto = new()
        {
            Id = SpeedPotion, Name = "Purple Potion(L)", Size = 1, Type = (byte)EItemType.USE, Subtype = 7,
            Values = [(int)EApplyType.MOV_SPEED, 600, 40, 0, 0, 0],
        };

        private static readonly ItemData RedPotionProto = new()
        {
            Id = RedPotion, Name = "Red Potion", Size = 1, Type = (byte)EItemType.USE, Subtype = 0,
            Values = [300, 0, 0, 0, 0, 0],
        };

        private static readonly ItemData QuickPotionProto = new()
        {
            Id = QuickPotion, Name = "Quick Potion", Size = 1, Type = (byte)EItemType.USE, Subtype = 11,
            Values = [100, 0, 0, 0, 0, 0],
        };

        private static readonly ItemData PrismProto = new()
        {
            Id = Prism, Name = "Glass of Insight", TranslatedName = "Vidro da Perspicácia", Size = 1,
        };

        private static readonly ItemData SoulStoneProto = new()
        {
            Id = SoulStone, Name = "Soul Stone", Size = 1, Type = (byte)EItemType.USE,
        };

        private static ItemData RefineProtoOf(uint id) => new()
        {
            Id = id, Name = $"Sword+{id - RefineSword}", Size = 1, Type = (byte)EItemType.WEAPON,
            WearFlags = (uint)EWearFlags.WEAPON, UpgradeId = id < RefineSword + 3 ? id + 1 : 0, UpgradeSet = 7,
        };

        private static readonly ItemData[] RefineSwords = [.. Enumerable.Range(0, 4).Select(i => RefineProtoOf(RefineSword + (uint)i))];

        private static readonly ItemData RefineMaterialProto = new()
        {
            Id = RefineMaterial, Name = "Refine Material", Size = 1, Type = (byte)EItemType.USE,
        };

        public ItemData? GetItem(uint id) => id == RefineMaterial ? RefineMaterialProto : id is >= RefineSword and <= RefineSword + 3 ? RefineSwords[id - RefineSword] : id switch
        {
            Prism => PrismProto, Boots => BootsProto, SoulStone => SoulStoneProto,
            Bow => BowProto, Arrows => ArrowsProto,
            PenetrationStone => Stone, AddBonus => Add, Armour => ArmourProto, BodyCostume => BodyCostumeProto,
            TimedCostume => TimedCostumeProto,
            Sash => SashProto, SashClean => SashCleanProto, StatReset => StatResetProto,
            SpeedPotion => SpeedPotionProto, RedPotion => RedPotionProto, QuickPotion => QuickPotionProto,
            _ => items.GetItem(id),
        };

        public bool TryGetItem(uint id, [NotNullWhen(true)] out ItemData? itemData)
        {
            itemData = GetItem(id);
            return itemData is not null;
        }

        public ItemData? GetItemByName(ReadOnlySpan<char> name) => items.GetItemByName(name);
        public Task LoadAsync(CancellationToken token = default) => items.LoadAsync(token);
        public ItemInstance CreateItem(ItemData proto, byte count = 1) => items.CreateItem(proto, count);
    }

    /// <summary>Creates an auth account with <see cref="Password"/></summary>
    public async Task CreateAccountAsync(string username)
    {
        using var scope = Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IAccountManager>()
            .CreateAsync(username, Password, $"{username}@e2e.test", "1234567");
    }

    /// <summary>
    /// Logs in (creating the account the first time), creates or selects the character and enters the game.
    /// Returns once the player is in the world: the server sends <see cref="SkillLevels"/> after
    /// <c>IWorld.SpawnEntity</c> (<c>EnterGameHandler</c>), whereas <c>GcPhase(GAME)</c> comes before it.
    /// </summary>
    public async Task<(HeadlessClient Bot, Character Character)> EnterGameAsync(string username,
        string characterName, CancellationToken cancellationToken,
        EPlayerClassGendered job = EPlayerClassGendered.SURA_MALE)
    {
        using (var scope = Services.CreateScope())
        {
            if (await scope.ServiceProvider.GetRequiredService<IAccountManager>().FindByNameAsync(username) is null)
            {
                await CreateAccountAsync(username);
            }
        }

        var bot = await HeadlessClient.ConnectAsync(Auth, Game, username, Password,
            cancellationToken: cancellationToken);
        try
        {
            var character = await bot.CreateOrSelectCharacterAsync(characterName, job,
                cancellationToken);
            await bot.EnterGameAsync(cancellationToken);
            await bot.WaitForAsync<SkillLevels>(null, HeadlessClient.DefaultTimeout, cancellationToken);
            return (bot, character);
        }
        catch
        {
            await bot.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// The kill of the E2E: hits <paramref name="monster"/> (at the bot's <see cref="HeadlessClient.AttackInterval"/>,
    /// timed from the server's reply) until the damage adds up to its HP, then waits for its death. A hit the server
    /// refuses gets no DamageInfo: the timeout then says where both were, to tell a hit out of reach (300) from the
    /// rest.
    /// </summary>
    public static async Task KillAsync(HeadlessClient bot, IPlayerEntity player, MonsterEntity monster,
        CancellationToken ct, int damageSoFar = 0)
    {
        ArgumentNullException.ThrowIfNull(bot);
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(monster);
        for (var hits = 0; damageSoFar < monster.Proto.Hp; hits++)
        {
            if (hits >= 300) throw new InvalidOperationException($"{hits} hits did not kill {monster.Vid}");
            try
            {
                damageSoFar += (await bot.AttackAsync(monster.Vid, ct)).Damage;
            }
            catch (TimeoutException e)
            {
                throw new TimeoutException(
                    $"Hit {hits} on {monster.Vid} got no DamageInfo: the monster (dead {monster.Dead}, HP " +
                    $"{monster.Health}) at {monster.PositionX},{monster.PositionY}, the player (dead {player.Dead}) " +
                    $"at {player.PositionX},{player.PositionY}", e);
            }
        }

        await bot.WaitForAsync<CharacterDead>(d => d.Vid == monster.Vid, HeadlessClient.DefaultTimeout, ct);
    }

    /// <summary>The online player called <paramref name="name"/></summary>
    public IPlayerEntity Player(string name) =>
        World.GetPlayer(name) ?? throw new InvalidOperationException($"{name} is not online");

    /// <summary>
    /// Changes the world on the tick, as the server does (S1-60): an entity in the world changed from the test's
    /// thread fails the debug check (SimulationThread.AssertTick), and races with the tick in Release
    /// </summary>
    public Task OnTheTickAsync(Action change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return OnTheTickAsync(() =>
        {
            change();
            return Task.CompletedTask;
        });
    }

    /// <inheritdoc cref="OnTheTickAsync(Action)"/>
    public Task OnTheTickAsync(Func<Task> change) => Services.GetRequiredService<SimulationThread>().RunAsync(change);

    /// <summary>Puts an item in the player's inventory, like the GM command <c>/item</c> (ItemCommand), on the tick</summary>
    public async Task<ItemInstance> GiveItemAsync(IPlayerEntity player, uint itemId,
        Action<ItemInstance>? setup = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        var instance = new ItemInstance { ItemId = itemId, Count = 1, PlayerId = player.Player.Id };
        setup?.Invoke(instance);
        await OnTheTickAsync(async () =>
        {
            using var move = MoveScope.Begin(MoveReason.GmCommand); // as if a GM gave it
            if (!await player.Inventory.PlaceItemAsync(instance))
            {
                throw new InvalidOperationException("No place in inventory");
            }

            using (var scope = Services.CreateScope())
            {
                await instance.PersistAsync(scope.ServiceProvider.GetRequiredService<IItemRepository>());
            }

            player.SendItem(instance);
        });
        return instance;
    }

    /// <summary>
    /// Spawns a monster like the GM command <c>/mob</c> (SpawnCommand), at an exact position. It joins the map
    /// on the next tick; nearby players then get its <see cref="SpawnCharacter"/>. Handed to the tick (S1-60), as
    /// the command does now: off it, the spawn fails the debug check.
    /// </summary>
    public MonsterEntity SpawnMonster(uint monsterId, int x, int y)
    {
        var map = World.GetMapAt((uint)x, (uint)y) ?? throw new InvalidOperationException("No map there");
        var monster = new MonsterEntity(Services.GetRequiredService<IMonsterManager>(),
            Services.GetRequiredService<IDropProvider>(), Services.GetRequiredService<IAnimationManager>(),
            Services, map, Services.GetRequiredService<ILogger<TestServer>>(), monsterId, x, y);
        _ = Services.GetRequiredService<SimulationThread>().RunAsync(() =>
        {
            World.SpawnEntity(monster);
            return Task.CompletedTask;
        });
        return monster;
    }

    /// <summary>
    /// Waits for a server-side condition that no packet announces (a logout being saved, a tick being applied),
    /// checking it every 20 ms.
    /// </summary>
    public static async Task WaitUntilAsync(Func<Task<bool>> condition, string what,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(condition);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(ConditionTimeout);
        try
        {
            while (!await condition())
            {
                await Task.Delay(20, cts.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Not true within {ConditionTimeout.TotalSeconds:0} s: {what}");
        }
    }

    /// <summary>Stops the host as a server shutdown does; its services stay readable until DisposeAsync</summary>
    public async Task StopHostAsync()
    {
        using var cts = new CancellationTokenSource(StopTimeout);
        _stopped = true;
        await _host!.StopAsync(cts.Token);
    }

    public async ValueTask DisposeAsync()
    {
        var simulation = _host?.Services.GetService<SimulationThread>();
        try
        {
            if (_host is not null)
            {
                using var cts = new CancellationTokenSource(StopTimeout);
                try
                {
                    if (!_stopped) await _host.StopAsync(cts.Token);
                }
                finally
                {
                    _host.Dispose();
                }
            }
        }
        finally
        {
            _logs.Dispose();

            // pooled SQLite connections keep database.db open on Windows
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(_dataDir, true);
            }
            catch (IOException)
            {
                // best effort: a leftover temp folder is not worth failing the run
            }
        }

        // S1-60: a debug check that failed in a handler is only logged there (and not always); here it fails the test
        if (simulation is not null && simulation.FailedChecks.TryPeek(out var offTheTick))
        {
            throw new InvalidOperationException($"The world was changed off the tick: {offTheTick}");
        }
    }

    // ponytail: the port can be taken between releasing it here and the server binding it (InitializeAsync
    // retries); Port = 0 needs ServerBase to expose the bound endpoint.
    internal static (ushort Auth, ushort Game) GetFreePorts()
    {
        using var auth = new TcpListener(IPAddress.Loopback, 0);
        using var game = new TcpListener(IPAddress.Loopback, 0);
        auth.Start();
        game.Start();
        return ((ushort)((IPEndPoint)auth.LocalEndpoint).Port, (ushort)((IPEndPoint)game.LocalEndpoint).Port);
    }

    /// <summary>The auth server, its ExecuteAsync (the bind) <paramref name="delay"/> late (<see cref="AuthBindDelay"/>)</summary>
    private sealed class LateAuthServer(
        TimeSpan delay,
        [FromKeyedServices(HostingOptions.MODE_AUTH)] IPacketManager packetManager,
        ILogger<AuthServer> logger,
        IServiceProvider serviceProvider,
        ServerClock clock,
        ICacheManager cacheManager) : AuthServer(packetManager, logger, serviceProvider, clock, cacheManager)
    {
        protected override async Task ExecuteAsync(CancellationToken token)
        {
            await Task.Delay(delay, token);
            await base.ExecuteAsync(token);
        }
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _messages = new();
        public IReadOnlyCollection<string> Messages => _messages;

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(CapturingLoggerProvider provider, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel)) return;
                var message = formatter(state, exception);
                provider._messages.Enqueue($"{logLevel} {category}: {message}");
            }
        }
    }
}
