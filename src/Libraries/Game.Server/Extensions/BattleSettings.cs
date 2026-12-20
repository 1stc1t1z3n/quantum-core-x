using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace QuantumCore.Game.Extensions;

/// <summary>
/// The battle options of the last valid configuration, read on every monster hit inside the tick. After a reload
/// with an invalid value, <see cref="IOptionsMonitor{TOptions}.CurrentValue"/> throws an
/// <see cref="OptionsValidationException"/> on every read; this keeps the value before it and logs a warning. At
/// start an invalid value still fails (ValidateOnStart, and the first read here).
/// </summary>
public sealed class BattleSettings : IDisposable
{
    private readonly IOptionsFactory<GameOptions> _factory;
    private readonly ILogger<BattleSettings> _logger;
    private readonly IDisposable[] _registrations;
    private volatile int _mobDamageRate;

    public BattleSettings(IOptions<GameOptions> options, IOptionsFactory<GameOptions> factory,
        IEnumerable<IOptionsChangeTokenSource<GameOptions>> sources, ILogger<BattleSettings> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _factory = factory;
        _logger = logger;
        _mobDamageRate = options.Value.Battle.MobDamageRate;
        // the configuration's own change tokens, not the monitor's OnChange: the monitor never calls its listeners
        // with a value that failed validation, so a refused reload would go unseen
        _registrations = [.. sources.Select(x => ChangeToken.OnChange(x.GetChangeToken, Reload))];
    }

    /// <summary>Percent of a monster's hit on a player (<see cref="BattleOptions.MobDamageRate"/>)</summary>
    public int MobDamageRate => _mobDamageRate;

    private void Reload()
    {
        try
        {
            _mobDamageRate = _factory.Create(Options.DefaultName).Battle.MobDamageRate;
        }
        catch (OptionsValidationException e)
        {
            _logger.LogWarning(e, "Configuration reload refused, the mob damage rate stays {Rate}: {Reason}",
                _mobDamageRate, e.Message);
        }
    }

    public void Dispose()
    {
        foreach (var registration in _registrations)
        {
            registration.Dispose();
        }
    }
}
