using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using QuantumCore.Game.Extensions;

namespace Game.Tests;

/// <summary>
/// #125 review: <see cref="BattleOptions.MobDamageRate"/> is read on every monster hit, inside the tick. A reload with
/// an invalid value must not throw there: <see cref="BattleSettings"/> keeps the last valid one.
/// </summary>
public class BattleSettingsTests
{
    [Theory]
    [InlineData("Game:Battle:MobDamageRate")]
    [InlineData("Game:Battle:ElementApplyCap")]
    public async Task NegativeAtStart_TheStartFailsAsync(string key)
    {
        var config = new ReloadableConfiguration();
        config.Change(key, "-1");
        await using var services = Services(config, new ListLogger<BattleSettings>());

        var start = async () => await services.GetRequiredService<IAsyncStartupValidator>()
            .ValidateAsync(TestContext.Current.CancellationToken);

        await start.Should().ThrowAsync<OptionsValidationException>().WithMessage("*cannot be negative*");
        services.Invoking(x => x.GetRequiredService<BattleSettings>()).Should().Throw<OptionsValidationException>();
    }

    [Fact]
    public void InvalidReload_KeepsThePreviousRate_AndWarns()
    {
        var config = new ReloadableConfiguration();
        config.Change("Game:Battle:MobDamageRate", "150");
        var logger = new ListLogger<BattleSettings>();
        using var services = Services(config, logger);
        var settings = services.GetRequiredService<BattleSettings>();
        settings.MobDamageRate.Should().Be(150);

        config.Change("Game:Battle:MobDamageRate", "200");
        settings.MobDamageRate.Should().Be(200, "a valid reload applies at once");
        logger.Messages.Should().BeEmpty();

        config.Change("Game:Battle:MobDamageRate", "-5");
        settings.MobDamageRate.Should().Be(200, "the refused reload keeps the value before it");
        logger.Messages.Should().ContainSingle().Which.Should().Contain("stays 200");
        services.Invoking(x => x.GetRequiredService<IOptionsMonitor<GameOptions>>().CurrentValue).Should()
            .Throw<OptionsValidationException>("what a monster hit read before");

        config.Change("Game:Battle:MobDamageRate", "120");
        settings.MobDamageRate.Should().Be(120, "the next valid reload applies again");
    }

    private static ServiceProvider Services(ReloadableConfiguration config, ListLogger<BattleSettings> logger) =>
        new ServiceCollection().AddSingleton<IConfiguration>(config.Root).AddLogging()
            .AddGameOptions().AddSingleton<Microsoft.Extensions.Logging.ILogger<BattleSettings>>(logger)
            .BuildServiceProvider();
}

/// <summary>An in-memory configuration that reloads like a changed appsettings.json</summary>
internal sealed class ReloadableConfiguration : ConfigurationProvider, IConfigurationSource
{
    public ReloadableConfiguration() => Root = new ConfigurationBuilder().Add(this).Build();

    public IConfigurationRoot Root { get; }

    public IConfigurationProvider Build(IConfigurationBuilder builder) => this;

    public void Change(string key, string value)
    {
        Data[key] = value;
        OnReload();
    }
}
