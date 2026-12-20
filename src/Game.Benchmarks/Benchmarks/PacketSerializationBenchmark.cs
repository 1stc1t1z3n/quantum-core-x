using BenchmarkDotNet.Attributes;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Shop;
using QuantumCore.Game.Packets.General;

namespace Game.Benchmarks.Benchmarks;

/// <summary>
/// The generated serializers: the move every nearby player gets (the broadcast's per-packet cost), the biggest
/// fixed packet (ShopOpen, 1888 bytes) and the read of an incoming move from a stream (PacketReader's path)
/// </summary>
[MemoryDiagnoser]
#pragma warning disable CA1063 // BenchmarkDotNet needs an unsealed type, no finalizer here
public class PacketSerializationBenchmark : IDisposable
{
    private readonly byte[] _buffer = new byte[4096];
    private readonly CharacterMoveOut _move = new() { Vid = 1, PositionX = 1000, PositionY = 2000, Time = 3, Duration = 4 };
    private readonly ShopOpen _shop = new() { Vid = 1 };
    private readonly MemoryStream _incomingMove = new();

    [GlobalSetup]
    public void GlobalSetup()
    {
        for (var i = 0; i < _shop.Items.Length; i++)
        {
            _shop.Items[i] = new ShopItem
            {
                ItemId = (uint)i, Price = 100, Count = 1, Position = (byte)i,
                Bonuses = [.. Enumerable.Range(0, 7).Select(_ => new ItemBonus())]
            };
        }

        var move = new CharacterMove { PositionX = 1000, PositionY = 2000, Time = 3 };
        var bytes = new byte[move.GetSize()];
        move.Serialize(bytes);
        _incomingMove.Write(bytes, 1, bytes.Length - 1); // the reader has already read the header
    }

    [Benchmark]
    public void Serialize_CharacterMoveOut() => _move.Serialize(_buffer);

    [Benchmark]
    public void Serialize_ShopOpen() => _shop.Serialize(_buffer);

    [Benchmark]
    public ValueTask<object> Deserialize_CharacterMoveFromStreamAsync()
    {
        _incomingMove.Position = 0;
        return CharacterMove.DeserializeFromStreamAsync(_incomingMove);
    }

#pragma warning disable CA1816 // nothing to finalize
    public void Dispose() => _incomingMove.Dispose();
#pragma warning restore CA1816
}
