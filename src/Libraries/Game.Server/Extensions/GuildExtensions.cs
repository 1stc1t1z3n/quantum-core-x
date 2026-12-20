using QuantumCore.API.Game.Guild;
using QuantumCore.API.Game.Types.Guild;
using QuantumCore.API.Game.World;

namespace QuantumCore.Game.Extensions;

public static class GuildExtensions
{
    public static EGuildJoinStatusCode CanJoinGuild(this GuildData guild, IPlayerEntity invitee)
    {
        ArgumentNullException.ThrowIfNull(guild);
        ArgumentNullException.ThrowIfNull(invitee);
        if (invitee.Player.GuildId is not null)
        {
            return EGuildJoinStatusCode.ALREADY_IN_ANY_GUILD;
        }

        if (guild.Members.Length >= guild.MaxMemberCount)
        {
            return EGuildJoinStatusCode.GUILD_FULL;
        }

        return EGuildJoinStatusCode.SUCCESS;
    }

    /// <summary>
    /// The original's VerifyGuildJoinableCondition, in its order, with its message (the same to the inviter and, on
    /// accepting, to the invitee); <c>null</c> when the player may join.
    /// </summary>
    public const string GuildFullMessage = "[Guild] A guild já tem o número máximo de membros.";

    // ponytail: no guild war yet, so no "at war" refusal (GERR_GUILD_IS_IN_WAR); add it here with the wars
    public static string? GetJoinRefusal(this GuildData guild, IPlayerEntity invitee, GuildJoinPenalty penalty)
    {
        if (penalty.WithdrawDays > 0)
            return $"[Guild] Quem saiu de uma guild há menos de {penalty.WithdrawDays} dia(s) não pode ser convidado.";
        if (penalty.DisbandDays > 0)
            return $"[Guild] Quem dissolveu uma guild há menos de {penalty.DisbandDays} dia(s) não pode ser convidado.";
        return guild.CanJoinGuild(invitee) switch
        {
            EGuildJoinStatusCode.ALREADY_IN_ANY_GUILD => "[Guild] O outro jogador já pertence a outra guild.",
            EGuildJoinStatusCode.GUILD_FULL => GuildFullMessage,
            _ => null,
        };
    }

    // TODO cache
    public static IEnumerable<IPlayerEntity> GetGuildMembers(this IWorld world, uint guildId)
    {
        ArgumentNullException.ThrowIfNull(world);
        var allPlayers = world.GetPlayers();
        return allPlayers
            .Where(p => p.Player.GuildId == guildId);
    }
}