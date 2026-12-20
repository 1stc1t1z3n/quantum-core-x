using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Packets;
using QuantumCore.Game.World.Entities;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// The visual effects of the affects, as the original (m_afAffectFlag): who is around sees one start and end
/// (CharacterUpdate, UpdatePacket), and who comes later sees it already on (CharacterAdd, EncodeInsertPacket)
/// </summary>
public sealed class AffectFlagTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task AffectFlags_SeenByWhoIsAround_AndByWhoComesLaterAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        // a defence affect with its flag (Hosin's): no speed changes, so only the flag sends the update
        const uint shield = 94;
        const ulong flag = (ulong)EAffectFlags.HOSIN;
        var (bot, _) = await server.EnterGameAsync("pocao", "Pocao", ct);
        await using var _ = bot;
        var (viewer, _) = await server.EnterGameAsync("olheiro", "Olheiro", ct);
        await using var __ = viewer;
        var player = (PlayerEntity)server.Player("Pocao");
        await viewer.WaitForAsync<SpawnCharacter>(s => s.Vid == player.Vid, HeadlessClient.DefaultTimeout, ct);

        await server.OnTheTickAsync(() =>
            player.AddAffect(shield, EApplyType.DEF_GRADE_BONUS, 20, (uint)flag, 600, 0));
        await viewer.WaitForAsync<CharacterUpdate>(u => u.Vid == player.Vid && u.Affects == flag,
            HeadlessClient.DefaultTimeout, ct);

        var (late, _) = await server.EnterGameAsync("atrasado", "Atrasado", ct);
        await using var ___ = late;
        await late.WaitForAsync<SpawnCharacter>(s => s.Vid == player.Vid && s.Affects == flag,
            HeadlessClient.DefaultTimeout, ct);

        await server.OnTheTickAsync(() => player.RemoveAffect(shield, EApplyType.DEF_GRADE_BONUS));
        await viewer.WaitForAsync<CharacterUpdate>(u => u.Vid == player.Vid && u.Affects == 0,
            HeadlessClient.DefaultTimeout, ct);
        await late.WaitForAsync<CharacterUpdate>(u => u.Vid == player.Vid && u.Affects == 0,
            HeadlessClient.DefaultTimeout, ct);
    }
}
