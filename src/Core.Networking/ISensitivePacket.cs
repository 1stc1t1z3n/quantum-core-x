namespace QuantumCore.Networking;

/// <summary>
/// Marks a packet that carries a password, a session key or encryption keys.
/// Packet debug logs print only its type, never its fields or raw bytes.
/// </summary>
public interface ISensitivePacket;
