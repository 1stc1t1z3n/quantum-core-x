using System.Net;
using AwesomeAssertions;
using Game.Commands.Tests.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game;
using QuantumCore.API.Game.World;
using QuantumCore.Game.Commands;

namespace Game.Commands.Tests.Scope;

[Command("scopecheck", "Reads the movement scope it runs in")]
[CommandNoPermission]
public class ScopeCheckCommand : ICommandHandler<ScopeCheckOptions>
{
    public static MoveTag? Seen { get; set; }

    public Task ExecuteAsync(CommandContext<ScopeCheckOptions> context)
    {
        Seen = MoveScope.Current;
        return Task.CompletedTask;
    }
}

public class ScopeCheckOptions;

public class MovementScopeTests
{
    /// <summary>Whatever a GM command gives or takes is a GmCommand movement, without each command saying so</summary>
    [Fact]
    public async Task EveryCommand_RunsInAGmCommandScopeAsync()
    {
        var services = new ServiceCollection()
            .AddSingleton(_ =>
            {
                var conn = Substitute.For<IGameConnection>();
                var player = Substitute.For<IPlayerEntity>();
                player.Connection.Returns(conn);
                conn.Player.Returns(player);
                conn.BoundIpAddress.Returns(IPAddress.Loopback);
                return conn;
            })
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder().Build())
            .AddGameCommands()
            .AddQuantumCoreTestLogger()
            .BuildServiceProvider();
        var commands = services.GetRequiredService<ICommandManager>();
        commands.Register(typeof(ScopeCheckCommand).Namespace!, typeof(ScopeCheckCommand).Assembly);
        ScopeCheckCommand.Seen = null;

        await commands.HandleAsync(services.GetRequiredService<IGameConnection>(), "/scopecheck");

        ScopeCheckCommand.Seen.Should().NotBeNull();
        ScopeCheckCommand.Seen.Reason.Should().Be(MoveReason.GmCommand);
        MoveScope.Current.Should().BeNull("the scope ends with the command");
    }
}
