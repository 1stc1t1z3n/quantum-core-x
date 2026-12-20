using AwesomeAssertions;
using QuantumCore.Game;
using QuantumCore.Networking;
using Xunit;

namespace Game.Tests;

/// <summary>Chat, whisper and guild text: the control bytes go, as they arrive in Windows-1252; the rest stays</summary>
public class PlayerTextTests
{
    private static readonly byte[] Unassigned = [0x81, 0x8D, 0x8F, 0x90, 0x9D];

    public static TheoryData<byte> ControlBytes() =>
        new(Enumerable.Range(0x01, 0x1F).Append(0x7F).Concat(Unassigned.Select(x => (int)x)).Select(x => (byte)x));

    public static TheoryData<byte> PrintableBytes() =>
        new(Enumerable.Range(0x20, 0xE0).Where(x => x != 0x7F && !Unassigned.Contains((byte)x)).Select(x => (byte)x));

    private static string Read(params byte[] bytes) => ((ReadOnlySpan<byte>)bytes).ReadNullTerminatedString();

    [Theory]
    [MemberData(nameof(ControlBytes))]
    public void ControlByte_Goes(byte control)
    {
        PlayerText.Clean(Read((byte)'a', control, (byte)'b', control)).Should().Be("ab");
    }

    [Theory]
    [MemberData(nameof(PrintableBytes))]
    public void PrintableByte_Stays(byte printable)
    {
        var text = Read((byte)'a', printable, (byte)'b');

        PlayerText.Clean(text).Should().BeSameAs(text);
    }

    [Theory]
    [InlineData("Olá, ação: 5 € de pão, «coração» à noite")]
    [InlineData("|cFFFF0000vermelho|r e ||barra")] // colour, restore, an escaped bar
    [InlineData("|cfff1e6c0|Hitem:19:0:0:0:0|h[Espada+0]|h|r")] // an item link as the client writes it
    public void Accents_Colours_AndLinks_StayAsTheyAre_WithoutAllocating(string text)
    {
        PlayerText.Clean(text); // warm up
        var before = GC.GetAllocatedBytesForCurrentThread();

        var clean = PlayerText.Clean(text);

        GC.GetAllocatedBytesForCurrentThread().Should().Be(before);
        clean.Should().BeSameAs(text);
    }

    [Fact]
    public void LineBreaks_AndOnlyControls_Go()
    {
        PlayerText.Clean("olá\r\nmundo\t!").Should().Be("olámundo!");
        PlayerText.Clean("\r\n\u0081").Should().BeEmpty();
    }
}
