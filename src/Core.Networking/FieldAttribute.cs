namespace QuantumCore.Networking;

[AttributeUsage(AttributeTargets.Property)]
public sealed class FieldAttribute : Attribute
{
    public FieldAttribute(int position)
    {
        Position = position;
    }

    public int Position { get; }
    public int Length { get; set; } = -1;
    public int ArrayLength { get; set; } = -1;

    /// <summary>
    /// The size field of an array holds the array's element count instead of the packet size
    /// (e.g. TPacketGCChannelStatus: <c>int nSize</c> channels)
    /// </summary>
    public bool IsCount { get; set; }
}