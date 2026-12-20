namespace QuantumCore.Game.Persistence;

/// <summary>One saved affect of a player (<see cref="Entities.PlayerAffect"/>); Duration in seconds left, 0 for none</summary>
public readonly record struct AffectData(uint Type, byte ApplyOn, int Value, uint Flag, int Duration, int SpCost);
