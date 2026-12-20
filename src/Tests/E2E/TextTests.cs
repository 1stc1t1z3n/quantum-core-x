using AwesomeAssertions;
using QuantumCore.API;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Packets;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// The strings travel in the client's Windows-1252: Portuguese text in the chat and the whispers comes back whole
/// (it was "ol?" in ASCII); character names stay ASCII letters and digits, as the original, with one form each.
/// </summary>
public sealed class TextTests(TestServer server) : IClassFixture<TestServer>
{
    private const string TEXT = "Olá, ação: 5 € de pão";

    [Fact]
    public async Task Chat_WithAccents_ComesBackWholeAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("acentos", "Acentos", ct);
        await using var _ = bot;

        await bot.ChatAsync(TEXT, ct);

        // the server's echo to the speaker: the name, then the message as typed
        await bot.WaitForAsync<ChatOutcoming>(m => m.MessageType == ChatMessageType.NORMAL &&
                                                    m.Message == "Acentos: " + TEXT, HeadlessClient.DefaultTimeout, ct);
    }

    /// <summary>A whisper reaches its target written in other case (as the original's FindPC), accents intact</summary>
    [Fact]
    public async Task Whisper_WithAccents_AnyCaseOfTheNameAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (from, _) = await server.EnterGameAsync("sussurro1", "Sussurra", ct);
        await using var _ = from;
        var (to, _) = await server.EnterGameAsync("sussurro2", "Ouvinte", ct);
        await using var __ = to;

        await from.SendAsync(new WhisperIncoming { NameTo = "oUVINTE", Message = TEXT }, ct);

        var whisper = await to.WaitForAsync<WhisperOutcoming>(w => w.Type == WhisperType.CHAT,
            HeadlessClient.DefaultTimeout, ct);
        whisper.NameFrom.Should().Be("Sussurra");
        whisper.Message.Should().Be(TEXT);
    }

    [Theory]
    [InlineData("nome1", "João")] // accents: refused, as the original's check_name_alphabet
    [InlineData("nome2", "Ze Ze")]
    [InlineData("nome3", "Z")] // one letter
    public async Task CreateCharacter_NotAsciiLettersAndDigits_IsRefusedAsync(string username, string name)
    {
        var ct = TestContext.Current.CancellationToken;
        await server.CreateAccountAsync(username);
        await using var bot = await HeadlessClient.ConnectAsync(server.Auth, server.Game, username,
            TestServer.Password, cancellationToken: ct);

        var create = () => bot.CreateOrSelectCharacterAsync(name, EPlayerClassGendered.WARRIOR_MALE, ct);

        await create.Should().ThrowAsync<InvalidOperationException>().WithMessage($"Creating character {name} failed*");
    }

    /// <summary>The database compares names case-insensitively in every provider (SQLite here), as the world</summary>
    [Fact]
    public async Task CreateCharacter_SameNameInOtherCase_IsRefusedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (first, _) = await server.EnterGameAsync("caixa1", "Caixa", ct);
        await first.DisposeAsync();
        await server.CreateAccountAsync("caixa2");
        await using var bot = await HeadlessClient.ConnectAsync(server.Auth, server.Game, "caixa2",
            TestServer.Password, cancellationToken: ct);

        var create = () => bot.CreateOrSelectCharacterAsync("CAIXA", EPlayerClassGendered.WARRIOR_MALE, ct);

        await create.Should().ThrowAsync<InvalidOperationException>().WithMessage("Creating character CAIXA failed*");
    }
}
