namespace QuantumCore.Networking;

/// <summary>
/// Marks a packet that carries a password, a session key or encryption keys.
/// Packet debug logs print only its type, never its fields or raw bytes. Add it in the same declaration as the packet's
/// attributes (<c>public partial class X : ISensitivePacket</c>): the generator only sees that declaration, and the
/// read buffer of the packet is cleared when it goes back to the pool only then.
/// </summary>
public interface ISensitivePacket;
