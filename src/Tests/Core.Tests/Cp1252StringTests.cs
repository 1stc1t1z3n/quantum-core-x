using AwesomeAssertions;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Packets;
using QuantumCore.Networking;
using Xunit;

namespace Core.Tests;

/// <summary>
/// The strings of every packet travel in the client's Windows-1252 (all of Portuguese, € at 0x80), one byte per
/// char, ended by a null byte and truncated to the field; a char that cp1252 does not have becomes '?'.
/// </summary>
public class Cp1252StringTests
{
    [Theory]
    [InlineData("olá", new byte[] { 0x6F, 0x6C, 0xE1, 0, 0, 0 })]
    [InlineData("ç", new byte[] { 0xE7, 0, 0, 0, 0, 0 })]
    [InlineData("ã", new byte[] { 0xE3, 0, 0, 0, 0, 0 })]
    [InlineData("€", new byte[] { 0x80, 0, 0, 0, 0, 0 })]
    [InlineData("ÃÉÕÚ", new byte[] { 0xC3, 0xC9, 0xD5, 0xDA, 0, 0 })]
    [InlineData("Ā", new byte[] { 0x3F, 0, 0, 0, 0, 0 })] // U+0100 is not in cp1252: '?'
    // a surrogate pair is two chars and two '?': one byte per char, as the sizes from string.Length expect
    [InlineData("a\U0001F600b", new byte[] { 0x61, 0x3F, 0x3F, 0x62, 0, 0 })]
    [InlineData("olá mundo", new byte[] { 0x6F, 0x6C, 0xE1, 0x20, 0x6D, 0 })] // truncated, the last byte ends it
    [InlineData("   ", new byte[] { 0, 0, 0, 0, 0, 0 })]
    public void WriteString_Cp1252(string text, byte[] expected)
    {
        var bytes = new byte[8];
        Array.Fill(bytes, (byte)0xAA); // a pooled buffer with older bytes: the whole field is written

        bytes.WriteString(text, 1, 6);

        bytes[1..7].Should().Equal(expected);
        bytes[0].Should().Be(0xAA);
        bytes[7].Should().Be(0xAA, "nothing past the field");
    }

    [Theory]
    [InlineData(new byte[] { 0x6F, 0x6C, 0xE1, 0, 0x41 }, "olá")]
    [InlineData(new byte[] { 0xE7, 0xE3, 0x80 }, "çã€")] // no null byte: the whole field
    [InlineData(new byte[] { 0x81, 0 }, "\u0081")] // the 5 holes of cp1252 read as their C1 control, as Windows does
    public async Task ReadString_Cp1252Async(byte[] field, string expected)
    {
        ArgumentNullException.ThrowIfNull(field);
        new ReadOnlySpan<byte>(field).ReadNullTerminatedString().Should().Be(expected);
        (await new MemoryStream(field).ReadStringFromStreamAsync(new byte[16], field.Length)).Should().Be(expected);
    }

    /// <summary>TPacketGCChat (BYTE header; WORD size; BYTE type; DWORD id; BYTE bEmpire) and the message</summary>
    [Fact]
    public void ChatOutcoming_WithAccents_ByteByByte()
    {
        var packet = new ChatOutcoming
        {
            MessageType = ChatMessageType.NORMAL, Vid = 0x01020304, Empire = EEmpire.CHUNJO, Message = "Olá, ção €",
        };
        var bytes = new byte[packet.GetSize()];

        packet.Serialize(bytes);

        bytes.Should().Equal(0x04, 20, 0, (byte)ChatMessageType.NORMAL, 0x04, 0x03, 0x02, 0x01, 2,
            0x4F, 0x6C, 0xE1, 0x2C, 0x20, 0xE7, 0xE3, 0x6F, 0x20, 0x80, 0);
    }

    /// <summary>TPacketCGChat (BYTE header; WORD size; BYTE type) and the message, read both ways</summary>
    [Fact]
    public async Task ChatIncoming_WithAccents_ReadsBackAsync()
    {
        byte[] body = [9, 0, (byte)ChatMessageType.NORMAL, 0x6F, 0x6C, 0xE1, 0x20, 0x80, 0];

        ChatIncoming.Deserialize(body).Message.Should().Be("olá €");
        ((ChatIncoming)await ChatIncoming.DeserializeFromStreamAsync(new MemoryStream(body))).Message
            .Should().Be("olá €");
    }

    /// <summary>Rule 5: writing a string allocates nothing, not even for a char cp1252 does not have</summary>
    [Fact]
    public void WriteString_AllocatesNothing()
    {
        var bytes = new byte[64];
        const string text = "Olá, ação € çã";
        const string unknown = "Ā a\U0001F600b";
        bytes.WriteString(text, 0, 32);
        bytes.WriteString(unknown, 32, 32);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
        {
            bytes.WriteString(text, 0, 32);
            bytes.WriteString(unknown, 32, 32);
        }

        (GC.GetAllocatedBytesForCurrentThread() - before).Should().Be(0);
    }
}
