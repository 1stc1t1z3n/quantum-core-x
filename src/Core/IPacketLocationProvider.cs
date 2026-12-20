using System.Reflection;
using QuantumCore.Networking;

namespace QuantumCore;

/// <summary>
/// This will be registered as a keyed service.
/// Used to define where to load packet types and handlers from
/// </summary>
public interface IPacketLocationProvider
{
    /// <summary>Assemblies with the packet handlers</summary>
    IReadOnlyCollection<Assembly> GetPacketAssemblies();

    /// <summary>The packets of this server that are read in <paramref name="direction"/> (see
    /// <see cref="ProtocolPackets"/>)</summary>
    IReadOnlyCollection<Type> GetPacketTypes(EDirection direction);
}
