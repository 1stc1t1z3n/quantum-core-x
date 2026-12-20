namespace QuantumCore.API;

public static class PlayerConstants
{
    public const int MAX_PLAYERS_PER_ACCOUNT = 4;
    public const int PLAYER_NAME_MAX_LENGTH = 25;

    public const byte DEFAULT_ATTACK_SPEED = 100;
    public const byte DEFAULT_MOVEMENT_SPEED = 100; // the original's POINT_MOV_SPEED of a PC (ComputePoints)
    public const uint RESPAWN_HEALTH = 50;
    public const uint RESPAWN_MANA = 50;
}
