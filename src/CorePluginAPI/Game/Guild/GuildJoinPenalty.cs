namespace QuantumCore.API.Game.Guild;

/// <summary>
/// Active guild penalties of a player in days, 0 when not active. Like the original guild_withdraw_delay and
/// guild_disband_delay: after leaving (or being removed from) a guild the player cannot join or create one for
/// <see cref="WithdrawDays"/>, after disbanding a guild for <see cref="DisbandDays"/>.
/// </summary>
public readonly record struct GuildJoinPenalty(int WithdrawDays, int DisbandDays);
