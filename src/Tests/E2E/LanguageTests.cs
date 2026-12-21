using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Packets;
using QuantumCore.Auth.Persistence;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>/language: the texts change right away, the account keeps the choice and the next login reads it</summary>
public sealed class LanguageTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task TheLanguage_StartsAtTheDefault_ChangesInTheGame_AndSurvivesARelogAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("idioma", "Idioma", ct);
        Guid accountId;
        await using (bot)
        {
            var player = server.Player("Idioma");
            accountId = player.Player.AccountId;
            player.Connection.Locale.Should().Be("pt", "Game:DefaultLanguage is pt and the account never chose one");

            await bot.SendAsync(new ChatIncoming { MessageType = ChatMessageType.NORMAL, Message = "/language en" }, ct);
            await bot.WaitForAsync<ChatOutcoming>(m => m.Message == "Language: English.", HeadlessClient.DefaultTimeout, ct);
            player.Connection.Locale.Should().Be("en");
            await TestServer.WaitUntilAsync(async () =>
            {
                using var scope = server.Services.CreateScope();
                var account = await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Accounts.AsNoTracking()
                    .SingleAsync(a => a.Id == accountId, ct);
                return account.Language == "en";
            }, "the account keeps en", ct);
        }

        await TestServer.WaitUntilAsync(async () => server.World.GetPlayer("Idioma") is null &&
                await server.Services.GetRequiredService<ICacheManager>().Shared
                    .ExistsAsync($"account:token:{accountId}") == 0,
            "the session of Idioma ended", ct);

        var (again, _) = await server.EnterGameAsync("idioma", "Idioma", ct);
        await using var _ = again;
        server.Player("Idioma").Connection.Locale.Should().Be("en");

        await again.SendAsync(new ChatIncoming { MessageType = ChatMessageType.NORMAL, Message = "/language" }, ct);
        await again.WaitForAsync<ChatOutcoming>(m => m.Message == "Usage: /language pt|en", HeadlessClient.DefaultTimeout, ct);
    }
}
