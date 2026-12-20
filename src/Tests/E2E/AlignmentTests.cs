using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.API.Packets;
using QuantumCore.Core.Networking;
using QuantumCore.Game;
using QuantumCore.Game.Persistence;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// The alignment (rank) as the client sees it: a tenth of it in the CharacterUpdate (sAlignment of the original's
/// TPacketGCCharacterUpdate) when that tenth changes, in the CharacterInfo of those who see the player, and saved.
/// </summary>
public sealed class AlignmentTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task KillingAMonster_RaisesANegativeAlignment_TheClientSeesIt_AndItIsSavedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, character) = await server.EnterGameAsync("alinhado", "Alinhado", ct);
        await using var _ = bot;
        var player = server.Player("Alinhado");
        var connection = (Connection)player.Connection;

        // like /set Alinhado align -10005
        await server.OnTheTickAsync(() => player.AddAlignment(-10005 - player.Alignment));
        await bot.WaitForAsync<CharacterUpdate>(u => u.Vid == player.Vid && u.RankPoints == -1000,
            HeadlessClient.DefaultTimeout, ct);

        // a level 1 dog: +7 for a negative alignment, −10005 + 7 = −9998, shown −999
        var dog = server.SpawnMonster(TestServer.WildDog, player.PositionX + 100, player.PositionY);
        await bot.WaitForAsync<SpawnCharacter>(s => s.Vid == dog.Vid, HeadlessClient.DefaultTimeout, ct);
        // hits until the damage adds up to its HP (a hit on the corpse gets no DamageInfo)
        for (int damage = 0, hits = 0; damage < dog.Proto.Hp; hits++)
        {
            hits.Should().BeLessThan(300);
            damage += (await bot.AttackAsync(dog.Vid, ct)).Damage;
        }
        await bot.WaitForAsync<CharacterDead>(d => d.Vid == dog.Vid, HeadlessClient.DefaultTimeout, ct);
        await bot.WaitForAsync<CharacterUpdate>(u => u.Vid == player.Vid && u.RankPoints == -999,
            HeadlessClient.DefaultTimeout, ct);
        player.Alignment.Should().Be(-9998);

        // another player who comes near sees it too
        var (watcher, _) = await server.EnterGameAsync("observador", "Observador", ct);
        await using (watcher)
        {
            await watcher.WaitForAsync<CharacterInfo>(c => c.Name == "Alinhado" && c.RankPoints == -999,
                HeadlessClient.DefaultTimeout, ct);
        }

        await bot.ChatAsync("/logout", ct);
        await connection.Closing.WaitAsync(TestServer.ConditionTimeout, ct);
        await server.Services.GetRequiredService<WriteBehindQueue>().FlushAsync();
        using var scope = server.Services.CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<IPlayerManager>().GetPlayerAsync(character.Id);
        saved!.Alignment.Should().Be(-9998);
    }
}
