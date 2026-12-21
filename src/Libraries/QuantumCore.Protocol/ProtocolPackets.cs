using System.Reflection;

namespace QuantumCore.Networking;

/// <summary>
/// The packets of each server, from this assembly. The auth and the game server share headers, so each reads only
/// its own: the auth server <c>QuantumCore.Auth.Packets</c>, the game server <c>QuantumCore.API.Packets</c> (and
/// below), both the handshake and the phase (<c>QuantumCore.Core.Packets</c>) and the cipher negotiation of ADR-005
/// (<c>QuantumCore.Networking.Cipher</c>).
/// </summary>
public static class ProtocolPackets
{
    private const string AUTH = "QuantumCore.Auth.Packets";
    private const string GAME = "QuantumCore.API.Packets";
    private const string BOTH = "QuantumCore.Core.Packets";
    private const string CIPHER = "QuantumCore.Networking.Cipher";

    private static readonly Type[] All = typeof(ProtocolPackets).Assembly.GetTypes()
        .Where(x => typeof(IPacketSerializable).IsAssignableFrom(x) && x.GetCustomAttribute<PacketAttribute>() != null)
        .OrderBy(x => x.FullName, StringComparer.Ordinal)
        .ToArray();

    /// <param name="direction">Packets the reader accepts: the server reads <see cref="EDirection.INCOMING"/>, a
    /// client <see cref="EDirection.OUTGOING"/></param>
    public static Type[] Auth(EDirection direction) => Select(direction, AUTH);

    /// <inheritdoc cref="Auth"/>
    public static Type[] Game(EDirection direction) => Select(direction, GAME);

    private static Type[] Select(EDirection direction, string server) =>
        All.Where(x => (x.GetCustomAttribute<PacketAttribute>()!.Direction & direction) == direction &&
                       (In(x, server) || In(x, BOTH) || In(x, CIPHER)))
            .ToArray();

    private static bool In(Type type, string ns) =>
        type.Namespace == ns || type.Namespace?.StartsWith(ns + ".", StringComparison.Ordinal) == true;
}
