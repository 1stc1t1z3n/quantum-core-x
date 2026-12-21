using AwesomeAssertions;
using CommandLine;
using Game.Commands.Tests.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game;
using QuantumCore.API.Game.World;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Commands;
using QuantumCore.Game.Persistence.Entities;
using Xunit;

namespace Game.Commands.Tests;

/// <summary>S2-49: each command of a player with permissions leaves one line, with its result</summary>
public class GmCommandLogTests
{
    private static readonly Guid AccountId = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2031, 2, 3, 4, 5, 6, TimeSpan.Zero);
    private readonly List<GmCommandRecord> _lines = [];
    private readonly ICommandManager _commands;
    private readonly IGameConnection _connection;
    private readonly IPlayerEntity _player = Substitute.For<IPlayerEntity>();

    public GmCommandLogTests()
    {
        var log = Substitute.For<IGmCommandLog>();
        log.When(x => x.Record(Arg.Any<GmCommandRecord>())).Do(x => _lines.Add(x.Arg<GmCommandRecord>()));
        _connection = Substitute.For<IGameConnection>();
        _player.Groups.Returns([PermGroup.OperatorGroup]);
        _player.Player.Returns(new PlayerData { Id = 7 });
        _player.Name.Returns("Mestre");
        _player.Connection.Returns(_connection);
        _connection.Player.Returns(_player);
        _connection.AccountId.Returns(AccountId);
        var services = new ServiceCollection()
            .AddSingleton(log)
            .AddSingleton<TimeProvider>(new FixedClock(Now))
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder().Build())
            .AddGameCommands()
            .AddQuantumCoreTestLogger()
            .BuildServiceProvider();
        _commands = services.GetRequiredService<ICommandManager>();
        _commands.Register(typeof(LogOkCommand).Namespace!, typeof(LogOkCommand).Assembly);
    }

    [Fact]
    public async Task ACommandThatRuns_LeavesOneLine_WithWhoWhatAndTargetAsync()
    {
        await _commands.HandleAsync(_connection, "/logok Fulano --password hunter2");

        var line = _lines.Should().ContainSingle().Subject;
        line.Outcome.Should().Be(GmCommandResult.EXECUTED);
        line.Command.Should().Be("logok");
        line.PlayerName.Should().Be("Mestre");
        line.PlayerId.Should().Be(7u);
        line.AccountId.Should().Be(AccountId);
        line.Target.Should().Be("Fulano");
        line.Arguments.Should().Be("Fulano --password ***", "the secret is not kept");
        line.OccurredAt.Should().Be(Now.UtcDateTime, "the time comes from the clock of the service");
    }

    /// <summary>The line is built before the command runs: one that closes its own connection leaves it all the same</summary>
    [Fact]
    public async Task ACommandThatRemovesThePlayer_StillLeavesItsLineWithWhoAskedAsync()
    {
        LogCloseCommand.OnRun = () => _connection.Player.Returns((IPlayerEntity?)null);

        await _commands.HandleAsync(_connection, "/logclose Fulano");

        var line = _lines.Should().ContainSingle().Subject;
        (line.PlayerName, line.PlayerId, line.AccountId, line.Target, line.Outcome)
            .Should().Be(("Mestre", 7u, AccountId, "Fulano", GmCommandResult.EXECUTED));
    }

    [Fact]
    public async Task APositionalSecret_IsMasked_AlsoInTheRefusedLineAsync()
    {
        await _commands.HandleAsync(_connection, "/logsecret Fulano hunter2");

        _lines.Should().ContainSingle().Which.Arguments.Should().Be("Fulano ***");
        CommandManager.MaskArguments(["Fulano", "hunter2"], typeof(LogSecretOptions)).Should().Be("Fulano ***");
    }

    [Fact]
    public async Task ACommandThatThrows_LeavesOneFailedLineAsync()
    {
        var act = () => _commands.HandleAsync(_connection, "/logfail");
        await act.Should().ThrowAsync<InvalidOperationException>(); // as before: only the options commands catch

        _lines.Should().ContainSingle().Which.Outcome.Should().Be(GmCommandResult.FAILED);
    }

    [Fact]
    public async Task ARefusedCommand_LeavesOneLine_NoPermissionOrBadArgumentsAsync()
    {
        _player.Groups.Returns([]);
        await _commands.HandleAsync(_connection, "/logok Fulano");
        _player.Groups.Returns([PermGroup.OperatorGroup]);
        await _commands.HandleAsync(_connection, "/logok");

        _lines.Select(x => x.Outcome).Should().Equal(GmCommandResult.REFUSED, GmCommandResult.REFUSED);
        _lines.Select(x => x.Detail).Should().Equal("permission", "arguments");
    }

    [Fact]
    public async Task ACommandEveryPlayerMayUse_IsNotRecordedAsync()
    {
        await _commands.HandleAsync(_connection, "/logfree");

        _lines.Should().BeEmpty();
    }

    [Fact]
    public async Task IfTheLogThrows_TheCommandStillRunsAsync()
    {
        var log = Substitute.For<IGmCommandLog>();
        log.When(x => x.Record(Arg.Any<GmCommandRecord>())).Do(_ => throw new InvalidOperationException());
        var services = new ServiceCollection().AddSingleton(log)
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder().Build())
            .AddGameCommands().AddQuantumCoreTestLogger().BuildServiceProvider();
        var commands = services.GetRequiredService<ICommandManager>();
        commands.Register(typeof(LogOkCommand).Namespace!, typeof(LogOkCommand).Assembly);
        LogOkCommand.Ran = 0;

        await commands.HandleAsync(_connection, "/logok Fulano");

        LogOkCommand.Ran.Should().Be(1);
    }

    [Fact]
    public void Arguments_WithSecretOptions_AreMasked()
    {
        CommandManager.MaskArguments(["a", "--token", "x"]).Should().Be("a --token ***");
        CommandManager.MaskArguments(["--secret=abc", "b"]).Should().Be("--secret=*** b");
        CommandManager.MaskArguments(["duas palavras", "--pass", "1"]).Should().Be("\"duas palavras\" --pass ***");
    }
}

[Command("logclose", "test")]
public sealed class LogCloseCommand : ICommandHandler<LogOptions>
{
    public static Action? OnRun { get; set; }

    public Task ExecuteAsync(CommandContext<LogOptions> ctx)
    {
        OnRun?.Invoke();
        return Task.CompletedTask;
    }
}

[Command("logsecret", "test")]
public sealed class LogSecretCommand : ICommandHandler<LogSecretOptions>
{
    public Task ExecuteAsync(CommandContext<LogSecretOptions> ctx) => Task.CompletedTask;
}

public sealed class LogSecretOptions
{
    [Value(0, Required = true)] public string? Target { get; set; }
    [Value(1)] public string? Password { get; set; }
}

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

[Command("logok", "test")]
public sealed class LogOkCommand : ICommandHandler<LogOptions>
{
    public static int Ran { get; set; }

    public Task ExecuteAsync(CommandContext<LogOptions> ctx)
    {
        Ran++;
        return Task.CompletedTask;
    }
}

[Command("logfail", "test")]
public sealed class LogFailCommand : ICommandHandler
{
    public Task ExecuteAsync(CommandContext ctx) => throw new InvalidOperationException("boom");
}

[Command("logfree", "test")]
[CommandNoPermission]
public sealed class LogFreeCommand : ICommandHandler
{
    public Task ExecuteAsync(CommandContext ctx) => Task.CompletedTask;
}

public sealed class LogOptions
{
    [Value(0, Required = true)] public string? Target { get; set; }
    [Option("password")] public string? Password { get; set; }
}
