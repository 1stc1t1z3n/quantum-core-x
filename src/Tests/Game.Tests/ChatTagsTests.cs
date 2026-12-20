using AwesomeAssertions;
using QuantumCore.Game;
using Xunit;

namespace Game.Tests;

/// <summary>The original's GetTextTag: |c colour, |H link start, |h link end, || an escaped bar</summary>
public class ChatTagsTests
{
    [Theory]
    [InlineData("", 0, false)]
    [InlineData("olá, ação", 0, false)]
    [InlineData("a | b", 0, false)]
    [InlineData("|", 0, false)]
    [InlineData("||c", 0, false)] // an escaped bar, then a plain c
    [InlineData("|||c", 0, true)] // an escaped bar, then colour
    [InlineData("|cFFFF0000vermelho|r", 0, true)]
    [InlineData("|Hitem:10:0:0:0:0|h[Espada]|h", 1, false)]
    [InlineData("|cfff1e6c0|Hitem:10:0:0:0:0|h[Espada]|h|r", 1, true)]
    [InlineData("|Hitem:10|h[a]|h e |Hitem:11|h[b]|h", 2, false)]
    [InlineData("||Hitem", 0, false)] // escaped: not a link
    [InlineData("fim|H", 1, false)]
    public void Scan_CountsLinksAndColour(string text, int links, bool colored)
    {
        ChatTags.Scan(text).Should().Be((links, colored));
    }

    [Fact]
    public void Scan_WithoutTags_DoesNotAllocate()
    {
        const string text = "uma mensagem sem tags nenhumas, com acentos: ação";
        ChatTags.Scan(text);
        var before = GC.GetAllocatedBytesForCurrentThread();

        ChatTags.Scan(text);

        GC.GetAllocatedBytesForCurrentThread().Should().Be(before);
    }
}
