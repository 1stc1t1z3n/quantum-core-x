using Core.Persistence.Extensions;
using Game.Caching.Extensions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.Core.Utils;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using QuantumCore.API;
using QuantumCore.API.Extensions;
using QuantumCore.API.Game.Guild;
using QuantumCore.API.Game.Party;
using QuantumCore.API.Game.World;
using QuantumCore.API.PluginTypes;
using QuantumCore.Core.Event;
using QuantumCore.Extensions;
using QuantumCore.Game.Commands;
using QuantumCore.Game.Persistence.Extensions;
using QuantumCore.Game.PlayerUtils;
using QuantumCore.Game.Quest;
using QuantumCore.Game.Services;
using QuantumCore.Game.Shops;
using QuantumCore.Management;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.Extensions;

public static class ServiceExtensions
{
    /// <summary>
    /// The <c>Game</c> section, validated at start, and <see cref="BattleSettings"/>, which keeps its last valid
    /// battle values when a reload is refused
    /// </summary>
    internal static IServiceCollection AddGameOptions(this IServiceCollection services)
    {
        services.AddOptions<GameOptions>().BindConfiguration("Game")
            .Validate(o => o.TickRate is >= GameOptions.MinTickRate and <= GameOptions.MaxTickRate,
                $"Game:TickRate must be between {GameOptions.MinTickRate} and {GameOptions.MaxTickRate}")
            .Validate(o => Languages.Parse(o.DefaultLanguage) is not null, "Game:DefaultLanguage is pt or en")
            .Validate(o => o.Drops.Delta.IsValid,
                $"Game:Drops:Delta:Boss and Game:Drops:Delta:Normal need {DeltaChances.Size} entries each " +
                "(level difference -15 to +15), or none for the original tables")
            .Validate(o => o.Battle.MobDamageRate >= 0 && o.Battle.ElementApplyCap >= 0,
                "Game:Battle:MobDamageRate and Game:Battle:ElementApplyCap cannot be negative")
            .Validate(o => o.Battle.RefusedAttacksToKick > 0, "Game:Battle:RefusedAttacksToKick must be above 0")
            .Validate(o => o.Battle.AttackAbuseMargin >= 0, "Game:Battle:AttackAbuseMargin cannot be negative")
            .Validate(o => o.Battle.FastAttacksToKick >= 0, "Game:Battle:FastAttacksToKick cannot be negative")
            .Validate(o => o.Battle.SpeedHackLimitBonus is > 0 and <= 10_000_000,
                "Game:Battle:SpeedHackLimitBonus must be between 1 and 10000000")
            .Validate(o => o.Chat.FloodLinesPerWindow >= 0 && o.Chat.CommandsPerWindow >= 0 && o.Chat.ShoutCooldownSeconds >= 0 &&
                           o.Chat.ShoutMinLevel >= 0,
                "Game:Chat:FloodLinesPerWindow, CommandsPerWindow, ShoutCooldownSeconds and ShoutMinLevel cannot be negative")
            .Validate(o => Enum.IsDefined(o.Chat.FloodAction), "Game:Chat:FloodAction is Disconnect or Drop")
            .Validate(o => o.Chat.WhispersPerBurst >= 0 && o.Chat.WhisperBurstSeconds > 0 &&
                           Enum.IsDefined(o.Chat.WhisperFloodAction),
                "Game:Chat:WhispersPerBurst cannot be negative, WhisperBurstSeconds must be above 0 and " +
                "WhisperFloodAction is Disconnect or Drop")
            .Validate(o => o.Chat.WindowSeconds > 0 && o.Chat.DroppedMessagesToKick > 0,
                "Game:Chat:WindowSeconds and Game:Chat:DroppedMessagesToKick must be above 0")
            .ValidateOnStart();
        services.AddSingleton<BattleSettings>();
        return services;
    }

    public static IServiceCollection AddGameServices(this IServiceCollection services)
    {
        services.AddPacketProvider<GamePacketLocationProvider>(HostingOptions.MODE_GAME);
        services.Scan(scan =>
        {
            scan.FromAssemblyOf<GameServer>()
                .AddClasses(classes => classes.AssignableTo<IPacketHandler>())
                .AsImplementedInterfaces()
                .WithScopedLifetime();
        });
        services.AddGameDatabase();
        services.AddSingleton<TickStats>();
        services.AddSingleton(provider => new Management.ManagementTickQueue(
            int.TryParse(provider.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["Management:Commands:MaxPerTick"], out var n) && n > 0 ? n : 4));
        services.AddSingleton<Management.ManagementCommandService>();
        services.AddHostedService(provider => provider.GetRequiredService<Management.ManagementCommandService>());
        services.AddManagement();
        services.AddSingleton<IManagementModule, GameManagementModule>();
        services.AddGameCaching();
        services.AddGameCommands();
        services.AddQuantumCoreDatabase(HostingOptions.MODE_GAME);
        services.AddOptions<AuthOptions>().BindConfiguration("Auth");
        services.AddGameOptions();
        services.AddOptions<HostingOptions>(HostingOptions.MODE_GAME).BindConfiguration("Hosting")
            .ConfigureCipher(HostingOptions.MODE_GAME)
            .Validate(o => o.LoginLimitsAreValid, HostingOptions.LoginLimitsError)
            .Validate(o => o.MaxQueuedSendBytesIsValid, HostingOptions.MaxQueuedSendBytesError).ValidateOnStart();
        // the calls to the auth server: the check of a delete code (Single replaces it with the auth server's own, in process)
        services.AddHttpClient<IDeleteCodeChecker, HttpDeleteCodeChecker>((provider, http) =>
        {
            http.BaseAddress = new Uri(provider.GetRequiredService<IOptions<AuthOptions>>().Value.BaseUrl);
            http.Timeout = TimeSpan.FromSeconds(5);
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false }); // the credential goes nowhere else
        // the sanctions are the auth server's: the same credential, and in one process (Single) the service itself
        services.AddHttpClient<ISanctionService, HttpSanctionService>((provider, http) =>
        {
            http.BaseAddress = new Uri(provider.GetRequiredService<IOptions<AuthOptions>>().Value.BaseUrl);
            http.Timeout = TimeSpan.FromSeconds(5);
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddHttpClient<IAccountLanguageWriter, HttpAccountLanguageWriter>((provider, http) =>
        {
            http.BaseAddress = new Uri(provider.GetRequiredService<IOptions<AuthOptions>>().Value.BaseUrl);
            http.Timeout = TimeSpan.FromSeconds(5);
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddScoped<RankedSanctions>();
        services.AddScoped<IStaffAccounts, GameStaffAccounts>();
        services.AddHostedService<StaffAccountsPublisher>();
        services.AddSingleton<INpcTranslationManager, NpcTranslationManager>();
        services.AddSingleton<IPartyManager, PartyManager>();
        services.AddSingleton<PvpManager>();
        services.AddSingleton<EventSystem>();
        services.AddSingleton<SimulationThread>();
        services.AddSingleton<TickPacketHandlers>();
        // the game's dice (drops, damage, mob AI, spawns): crypto backed, thread safe and allocation free, as the
        // static CoreRandom calls it replaces; tests register a seeded Random before this (S1-81)
        services.TryAddSingleton<Random>(SecureRandom.Instance);
        services.AddLoadable<IAnimationManager, AnimationManager>();
        services.AddLoadable<IChatManager, ChatManager>();
        services.AddLoadable<IItemManager, ItemManager>();
        services.AddLoadable<IMonsterManager, MonsterManager>();
        services.AddLoadable<IExperienceManager, ExperienceManager>();
        services.AddLoadable<ItemAttributeTables, ItemAttributeTables>();
        services.AddLoadable<RefineTables, RefineTables>();
        services.AddLoadable<ComboSpeeds, ComboSpeeds>();
        services.AddLoadable<IQuestManager, QuestManager>();
        services.AddLoadable<IDropProvider, DropProvider>();
        services.AddLoadable<INpcShopProvider, TsvShopProvider>();
        services.AddLoadable<ISkillManager, SkillManager>();
        services.AddLoadable<IWorld, World.World>();
        services.AddSingleton<ILoadable, SessionManager>();
        services.AddSingleton<IGuildExperienceManager, GuildExperienceManager>();
        services.AddSingleton<IParserService, ParserService>();
        services.AddSingleton<ISpawnGroupProvider, SpawnGroupProvider>();
        services.AddSingleton<ISpawnPointProvider, SpawnPointProvider>();
        services.AddSingleton<IMapAttributeProvider, MapAttributeProvider>();
        services.AddSingleton<IJobManager, JobManager>();
        services.AddSingleton<IStructuredFileProvider, StructuredFileProvider>();
        services.AddSingleton<IAtlasProvider, AtlasProvider>();
        services.AddScoped<IGuildManager, GuildManager>();
        services.AddScoped<IPlayerFactory, PlayerFactory>();
        services.AddScoped<IPlayerManager, PlayerManager>();

        return services;
    }
}