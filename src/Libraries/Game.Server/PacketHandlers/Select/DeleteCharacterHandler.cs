using QuantumCore.API.Game.Types;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Packets;
using QuantumCore.API.PluginTypes;

namespace QuantumCore.Game.PacketHandlers.Select;

[PacketPhase(EPhase.SELECT)]
public class DeleteCharacterHandler : IGamePacketHandler<DeleteCharacter>
{
    private readonly ILogger<DeleteCharacterHandler> _logger;
    private readonly IPlayerManager _playerManager;
    private readonly IDeleteCodeChecker _codes;

    public DeleteCharacterHandler(ILogger<DeleteCharacterHandler> logger, IPlayerManager playerManager, IDeleteCodeChecker codes)
    {
        _logger = logger;
        _playerManager = playerManager;
        _codes = codes;
    }

    public async Task ExecuteAsync(GamePacketContext<DeleteCharacter> ctx, CancellationToken token = default)
    {
        _logger.LogDebug("Deleting character in slot {Slot}", ctx.Packet.Slot);

        var accountId = ctx.Connection.AccountId;
        if (accountId is null)
        {
            ctx.Connection.Close();
            _logger.LogWarning("Character remove received before authorization");
            return;
        }

        var player = await _playerManager.GetPlayerAsync(accountId.Value, ctx.Packet.Slot);
        if (player is null)
        {
            ctx.Connection.Close();
            _logger.LogWarning("Invalid or not exist character");
            return;
        }

        // the field is read up to its terminator, so Code is the 7 characters the player typed
        // without the auth server there is no answer, and nothing is deleted
        bool match;
        try
        {
            match = await _codes.MatchesAsync(accountId.Value, ctx.Packet.Code, token);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            _logger.LogWarning("The delete code of account {AccountId} could not be checked: {Reason}", accountId,
                e.GetType().Name);
            ctx.Connection.Send(new DeleteCharacterFail());
            return;
        }

        if (!match)
        {
            _logger.LogInformation(
                "Account {AccountId} tried to delete player {PlayerId} but provided an invalid delete code", accountId,
                player.Id);
            ctx.Connection.Send(new DeleteCharacterFail());
            return;
        }

        if (!await _playerManager.DeletePlayerAsync(player))
        {
            _logger.LogInformation("Account {AccountId} tried to delete player {PlayerId}, which is in play",
                accountId, player.Id);
            ctx.Connection.Send(new DeleteCharacterFail());
            return;
        }

        ctx.Connection.Send(new DeleteCharacterSuccess { Slot = ctx.Packet.Slot });
    }
}